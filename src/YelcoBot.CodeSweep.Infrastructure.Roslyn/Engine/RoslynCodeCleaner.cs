using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using YelcoBot.CodeSweep.Application.Abstractions;
using YelcoBot.CodeSweep.Application.Localization;
using YelcoBot.CodeSweep.Domain.Options;
using YelcoBot.CodeSweep.Domain.Results;
using YelcoBot.CodeSweep.Domain.Selection;
using YelcoBot.CodeSweep.Domain.Services;
using YelcoBot.CodeSweep.Infrastructure.Roslyn.Abstractions;
using YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.Engine
{
    /// <summary>
    /// Cleans C#/VB documents in the background on an immutable snapshot of the solution, in two phases:
    /// 1. Unused code (<see cref="UnusedCodeRemover"/>): dead code, methods, members and types; global, repeated in cycles
    ///    until nothing is left to remove, and checked against the compile errors of the solution after each cycle.
    /// 2. The other rules, once per document and in parallel, on the solution phase 1 left.
    /// A document counts as changed when its final text differs from its original text, so a file changed only in
    /// phase 1 is saved too. All the changes are applied in a single TryApplyChanges; if the run is cancelled, nothing is applied.
    /// The empty files phase 1 finds go to the summary (generated ones left out) only when the changes were applied;
    /// this class never deletes them.
    /// </summary>
    public class RoslynCodeCleaner : ICodeCleaner
    {
        private const int GeneratedHeaderSampleLength = 1024;

        private readonly IWorkspaceAccessor _workspaceAccessor;
        private readonly UnusedCodeRemover _unusedCodeRemover;
        private readonly DocumentSweeper _documentSweeper;
        private readonly GeneratedCodeDetector _generatedCodeDetector;
        private readonly ILooseFileStore _looseFileStore;

        public RoslynCodeCleaner(
            IWorkspaceAccessor workspaceAccessor,
            UnusedCodeRemover unusedCodeRemover,
            DocumentSweeper documentSweeper,
            GeneratedCodeDetector generatedCodeDetector,
            ILooseFileStore looseFileStore)
        {
            _workspaceAccessor = workspaceAccessor;
            _unusedCodeRemover = unusedCodeRemover;
            _documentSweeper = documentSweeper;
            _generatedCodeDetector = generatedCodeDetector;
            _looseFileStore = looseFileStore;
        }

        public async Task<SweepSummary> CleanAsync(
            DocumentSelection selection,
            SweepOptions options,
            IProgress<SweepProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            SweepSummary summary = new SweepSummary();

            Solution? solution = _workspaceAccessor.CurrentSolution;
            List<DocumentId> targetDocumentIds = solution == null ? new List<DocumentId>() : GetTargetDocumentIds(solution, selection);

            List<string> looseFilePaths = GetLooseFilePaths(solution, selection);

            if (solution == null || targetDocumentIds.Count == 0)
            {
                await CleanLooseFilesAsync(looseFilePaths, options, summary, progress, cancellationToken).ConfigureAwait(false);
                summary.Duration = stopwatch.Elapsed;
                return summary;
            }

            ConcurrentBag<SweepFailure> failures = new();
            Dictionary<DocumentId, SourceText> originalTexts;
            Solution workingSolution;
            IReadOnlyList<string> filesWithoutTypes;
            UnusedCodeResult unusedCode;

            try
            {
                originalTexts = await ReadOriginalTextsAsync(solution, targetDocumentIds, options, failures, cancellationToken).ConfigureAwait(false);

                unusedCode = await _unusedCodeRemover.RemoveAsync(solution, originalTexts.Keys.ToList(), options, progress, cancellationToken).ConfigureAwait(false);
                workingSolution = unusedCode.Solution;
                filesWithoutTypes = unusedCode.FilesWithoutTypes;
                foreach (SweepFailure failure in unusedCode.Failures)
                {
                    failures.Add(failure);
                }
            }
            catch (OperationCanceledException)
            {
                summary.IsCancelled = true;
                summary.Failures.AddRange(failures);
                summary.Duration = stopwatch.Elapsed;
                return summary;
            }

            ConcurrentBag<(DocumentId Id, SourceText Text)> changedDocuments = new();
            List<DocumentId> documentIds = originalTexts.Keys.ToList();
            int total = documentIds.Count;
            int started = 0;
            int processed = 0;

            using (SemaphoreSlim throttler = new SemaphoreSlim(Environment.ProcessorCount))
            {
                IEnumerable<Task> tasks = documentIds.Select(documentId => Task.Run(async () =>
                {
                    await throttler.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        Document document = workingSolution.GetDocument(documentId)!;
                        string filePath = document.FilePath!;

                        progress?.Report(new SweepProgress(Interlocked.Increment(ref started), total, filePath));

                        try
                        {
                            SourceText originalText = originalTexts[documentId];
                            Interlocked.Increment(ref processed);

                            Document cleanedDocument = await _documentSweeper.SweepAsync(document, options, cancellationToken).ConfigureAwait(false);
                            SourceText cleanedText = await cleanedDocument.GetTextAsync(cancellationToken).ConfigureAwait(false);

                            if (!originalText.ContentEquals(cleanedText))
                            {
                                changedDocuments.Add((documentId, cleanedText));
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            failures.Add(new SweepFailure(filePath, ex.Message));
                        }
                    }
                    finally
                    {
                        throttler.Release();
                    }
                }, cancellationToken));

                try
                {
                    await Task.WhenAll(tasks).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }

            summary.ProcessedFilesCount = processed;
            summary.Failures.AddRange(failures);

            if (cancellationToken.IsCancellationRequested)
            {
                summary.IsCancelled = true;
                summary.Duration = stopwatch.Elapsed;
                return summary;
            }

            if (!changedDocuments.IsEmpty)
            {
                Solution newSolution = solution;
                foreach ((DocumentId id, SourceText text) in changedDocuments)
                {
                    newSolution = newSolution.WithDocumentText(id, text);
                }

                if (await _workspaceAccessor.TryApplyChangesAsync(newSolution, cancellationToken))
                {
                    summary.ChangedFilesCount = changedDocuments.Count;
                    summary.FilesWithoutTypes.AddRange(filesWithoutTypes);
                    summary.RemovedNamespacesCount = unusedCode.RemovedNamespaces;
                    AddEmptyFiles(summary, unusedCode, originalTexts, solution);
                }
                else
                {
                    summary.Failures.Add(new SweepFailure(
                        "(workspace)",
                        Strings.FailureWorkspaceChanged));
                }
            }
            else
            {
                AddEmptyFiles(summary, unusedCode, originalTexts, solution);
            }

            await CleanLooseFilesAsync(looseFilePaths, options, summary, progress, cancellationToken).ConfigureAwait(false);

            summary.Duration = stopwatch.Elapsed;
            return summary;
        }

        /// <summary>Empty files found by phase 1, except generated ones (even when generated code is not ignored).</summary>
        private void AddEmptyFiles(SweepSummary summary, UnusedCodeResult unusedCode, Dictionary<DocumentId, SourceText> originalTexts, Solution solution)
        {
            Dictionary<string, SourceText> textsByPath = new Dictionary<string, SourceText>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<DocumentId, SourceText> original in originalTexts)
            {
                string? path = solution.GetDocument(original.Key)?.FilePath;
                if (path != null)
                {
                    textsByPath[path] = original.Value;
                }
            }

            summary.EmptyFiles.AddRange(unusedCode.EmptyFiles.Where(path => textsByPath.TryGetValue(path, out SourceText? text) && !IsGenerated(path, text)));
        }

        /// <summary>
        /// The original text of each document to clean, read before any phase. Generated files (when they are ignored)
        /// and documents without a path are left out, so neither phase touches them.
        /// </summary>
        private async Task<Dictionary<DocumentId, SourceText>> ReadOriginalTextsAsync(
            Solution solution,
            List<DocumentId> documentIds,
            SweepOptions options,
            ConcurrentBag<SweepFailure> failures,
            CancellationToken cancellationToken)
        {
            Dictionary<DocumentId, SourceText> texts = new Dictionary<DocumentId, SourceText>();

            foreach (DocumentId documentId in documentIds)
            {
                cancellationToken.ThrowIfCancellationRequested();

                Document? document = solution.GetDocument(documentId);
                if (document?.FilePath == null)
                    continue;

                try
                {
                    SourceText text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
                    if (options.IgnoreGeneratedCode && IsGenerated(document.FilePath, text))
                        continue;

                    texts[documentId] = text;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failures.Add(new SweepFailure(document.FilePath, ex.Message));
                }
            }

            return texts;
        }

        /// <summary>
        /// Returns the C#/VB files requested by path that belong to no loaded project
        /// (a folder opened without a solution).
        /// </summary>
        private static List<string> GetLooseFilePaths(Solution? solution, DocumentSelection selection)
        {
            if (selection.Type != DocumentSelectionType.Files && selection.Type != DocumentSelectionType.ActiveDocument)
                return new List<string>();

            return selection.FilePaths
                .Where(p => GetLanguage(p) != null)
                .Where(p => solution == null || solution.GetDocumentIdsWithFilePath(p).IsEmpty)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static string? GetLanguage(string filePath)
        {
            string extension = Path.GetExtension(filePath);

            if (extension.Equals(".cs", StringComparison.OrdinalIgnoreCase))
                return LanguageNames.CSharp;

            if (extension.Equals(".vb", StringComparison.OrdinalIgnoreCase))
                return LanguageNames.VisualBasic;

            return null;
        }

        /// <summary>
        /// Cleans files that belong to no project. Without a project there are no references or compilation,
        /// so only the syntax and formatting rules run.
        /// </summary>
        private async Task CleanLooseFilesAsync(
            List<string> filePaths,
            SweepOptions options,
            SweepSummary summary,
            IProgress<SweepProgress>? progress,
            CancellationToken cancellationToken)
        {
            if (filePaths.Count == 0)
                return;

            SweepOptions syntaxOnlyOptions = options.WithoutSemanticRules();

            using (AdhocWorkspace workspace = new AdhocWorkspace())
            {
                for (int i = 0; i < filePaths.Count && !summary.IsCancelled; i++)
                {
                    string filePath = filePaths[i];
                    progress?.Report(new SweepProgress(i + 1, filePaths.Count, filePath));

                    try
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        await CleanLooseFileAsync(workspace, filePath, syntaxOnlyOptions, summary, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        summary.IsCancelled = true;
                    }
                    catch (Exception ex)
                    {
                        summary.Failures.Add(new SweepFailure(filePath, ex.Message));
                    }
                }
            }
        }

        private async Task CleanLooseFileAsync(
            AdhocWorkspace workspace,
            string filePath,
            SweepOptions options,
            SweepSummary summary,
            CancellationToken cancellationToken)
        {
            ILooseFile? file = await _looseFileStore.OpenAsync(filePath, cancellationToken).ConfigureAwait(false);
            if (file == null)
                return;

            SourceText originalText = SourceText.From(file.Text);
            if (options.IgnoreGeneratedCode && IsGenerated(filePath, originalText))
                return;

            summary.ProcessedFilesCount++;

            Document document = GetLooseProject(workspace, GetLanguage(filePath)!).AddDocument(Path.GetFileName(filePath), originalText, filePath: filePath);
            Document cleanedDocument = await _documentSweeper.SweepAsync(document, options, cancellationToken).ConfigureAwait(false);
            string cleanedText = (await cleanedDocument.GetTextAsync(cancellationToken).ConfigureAwait(false)).ToString();

            if (cleanedText != file.Text && await file.ApplyAsync(cleanedText, cancellationToken).ConfigureAwait(false))
            {
                summary.ChangedFilesCount++;
                summary.ChangedFilePaths.Add(filePath);
            }
        }

        private static Project GetLooseProject(AdhocWorkspace workspace, string language)
        {
            return workspace.CurrentSolution.Projects.FirstOrDefault(p => p.Language == language)
                ?? workspace.AddProject("CodeSweep.LooseFiles." + language, language);
        }

        private bool IsGenerated(string filePath, SourceText text)
        {
            string header = text.ToString(new TextSpan(0, Math.Min(GeneratedHeaderSampleLength, text.Length)));
            return _generatedCodeDetector.IsGeneratedCode(filePath, header);
        }

        /// <summary>
        /// A linked file (multi-target, shared project) has several DocumentIds: one is enough.
        /// The same file in several projects is processed only once.
        /// </summary>
        private List<DocumentId> GetTargetDocumentIds(Solution solution, DocumentSelection selection)
        {
            List<DocumentId> result = new List<DocumentId>();

            switch (selection.Type)
            {
                case DocumentSelectionType.Solution:
                    foreach (Project project in solution.Projects)
                    {
                        result.AddRange(project.Documents.Select(d => d.Id));
                    }
                    break;

                case DocumentSelectionType.OpenDocuments:
                    result.AddRange(_workspaceAccessor.GetOpenDocumentIds());
                    break;

                case DocumentSelectionType.ActiveDocument:
                case DocumentSelectionType.Files:
                    foreach (string filePath in selection.FilePaths)
                    {
                        DocumentId? documentId = solution.GetDocumentIdsWithFilePath(filePath).FirstOrDefault();
                        if (documentId != null)
                        {
                            result.Add(documentId);
                        }
                    }
                    break;
            }

            return result
                .GroupBy(id => solution.GetDocument(id)?.FilePath ?? id.Id.ToString(), StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
        }
    }
}
