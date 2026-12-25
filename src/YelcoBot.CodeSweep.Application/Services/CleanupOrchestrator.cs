using YelcoBot.CodeSweep.Application.Abstractions;
using YelcoBot.CodeSweep.Application.Localization;
using YelcoBot.CodeSweep.Domain.Options;
using YelcoBot.CodeSweep.Domain.Results;
using YelcoBot.CodeSweep.Domain.Routing;
using YelcoBot.CodeSweep.Domain.Selection;

namespace YelcoBot.CodeSweep.Application.Services
{
    /// <summary>
    /// Runs a cleanup in phases: Roslyn (background, in parallel), T-SQL with ScriptDOM (background),
    /// the VS editor (sequential, on the UI thread) and, optionally, a single final regeneration of the
    /// .designer.cs files of the Web Forms that changed.
    /// The empty files the Roslyn phase finds are filtered here (unsaved before the cleanup, outside a project,
    /// read-only, dependent): the summary only lists those that may be deleted, and Output → CodeSweep says how many
    /// were found and why the others were left out. Deleting them is up to the caller.
    /// </summary>
    public class CleanupOrchestrator
    {
        private readonly IDocumentProvider _documentProvider;
        private readonly DocumentRouter _documentRouter;
        private readonly ICodeCleaner _codeCleaner;
        private readonly ISqlCleaner _sqlCleaner;
        private readonly IEditorFormatter _editorFormatter;
        private readonly IWebFormsDesignerGenerator _webFormsDesignerGenerator;
        private readonly IProjectFileDeleter _fileDeleter;
        private readonly ISweepLog _log;
        private readonly SweepActivity _activity;

        public CleanupOrchestrator(
            IDocumentProvider documentProvider,
            DocumentRouter documentRouter,
            ICodeCleaner codeCleaner,
            ISqlCleaner sqlCleaner,
            IEditorFormatter editorFormatter,
            IWebFormsDesignerGenerator webFormsDesignerGenerator,
            IProjectFileDeleter fileDeleter,
            ISweepLog log,
            SweepActivity activity)
        {
            _documentProvider = documentProvider;
            _documentRouter = documentRouter;
            _codeCleaner = codeCleaner;
            _sqlCleaner = sqlCleaner;
            _editorFormatter = editorFormatter;
            _webFormsDesignerGenerator = webFormsDesignerGenerator;
            _fileDeleter = fileDeleter;
            _log = log;
            _activity = activity;
        }

        public async Task<SweepSummary> ExecuteAsync(
            DocumentSelection selection,
            SweepOptions options,
            IProgress<SweepProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            using (_activity.Begin())
            {
                return await ExecuteCoreAsync(selection, options, progress, cancellationToken);
            }
        }

        private async Task<SweepSummary> ExecuteCoreAsync(
            DocumentSelection selection,
            SweepOptions options,
            IProgress<SweepProgress>? progress,
            CancellationToken cancellationToken)
        {
            IReadOnlyList<string> filePaths = await _documentProvider.GetFilePathsAsync(selection, cancellationToken);

            List<string> distinctPaths = filePaths
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            List<string> roslynFiles = distinctPaths.Where(p => _documentRouter.Route(p, options) == CleanupEngine.Roslyn).ToList();
            List<string> editorFiles = distinctPaths.Where(p => _documentRouter.Route(p, options) == CleanupEngine.Editor).ToList();
            List<string> sqlFiles = distinctPaths.Where(p => _documentRouter.Route(p, options) == CleanupEngine.Sql).ToList();

            SweepSummary summary = new SweepSummary();

            if (roslynFiles.Count > 0)
            {
                IReadOnlyCollection<string> unsaved = options.IsEmptyFileDeletionEnabled ? await _fileDeleter.GetUnsavedFilesAsync() : Array.Empty<string>();

                SweepSummary roslynSummary = await _codeCleaner.CleanAsync(DocumentSelection.Files(roslynFiles), options, progress, cancellationToken);
                summary.Merge(roslynSummary);

                await FilterEmptyFilesAsync(summary, unsaved);
            }

            if (summary.IsCancelled || cancellationToken.IsCancellationRequested)
            {
                summary.IsCancelled = true;
                return summary;
            }

            if (sqlFiles.Count > 0)
            {
                SweepSummary sqlSummary = await _sqlCleaner.CleanAsync(sqlFiles, options, progress, cancellationToken);
                summary.Merge(sqlSummary);
            }

            if (summary.IsCancelled || cancellationToken.IsCancellationRequested)
            {
                summary.IsCancelled = true;
                return summary;
            }

            if (editorFiles.Count > 0)
            {
                SweepSummary editorSummary = await _editorFormatter.FormatAsync(editorFiles, progress, cancellationToken);
                summary.Merge(editorSummary);
            }

            if (options.RegenerateWebFormsDesigner && !summary.IsCancelled && !cancellationToken.IsCancellationRequested)
            {
                List<string> changedWebForms = summary.ChangedFilePaths
                    .Where(p => FileTypeGroups.WebFormsWithDesigner.Contains(Path.GetExtension(p)))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (changedWebForms.Count > 0)
                {
                    summary.Failures.AddRange(await _webFormsDesignerGenerator.RegenerateAsync(changedWebForms, cancellationToken));
                }
            }

            return summary;
        }

        private async Task FilterEmptyFilesAsync(SweepSummary summary, IReadOnlyCollection<string> unsaved)
        {
            if (summary.EmptyFiles.Count == 0)
                return;

            HashSet<string> unsavedPaths = new HashSet<string>(unsaved, StringComparer.OrdinalIgnoreCase);
            List<string> candidates = summary.EmptyFiles.Where(p => !unsavedPaths.Contains(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            IReadOnlyList<string> deletable = candidates.Count == 0 ? Array.Empty<string>() : await _fileDeleter.FilterDeletableAsync(candidates);

            await _log.WriteLineAsync(Strings.Format(Strings.LogEmptyFiles, summary.EmptyFiles.Count, summary.EmptyFiles.Count - candidates.Count, candidates.Count - deletable.Count, deletable.Count));

            summary.EmptyFiles.Clear();
            summary.EmptyFiles.AddRange(deletable);
        }
    }
}
