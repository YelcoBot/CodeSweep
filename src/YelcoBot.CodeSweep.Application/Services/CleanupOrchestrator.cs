using YelcoBot.CodeSweep.Application.Abstractions;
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
    /// </summary>
    public class CleanupOrchestrator
    {
        private readonly IDocumentProvider _documentProvider;
        private readonly DocumentRouter _documentRouter;
        private readonly ICodeCleaner _codeCleaner;
        private readonly ISqlCleaner _sqlCleaner;
        private readonly IEditorFormatter _editorFormatter;
        private readonly IWebFormsDesignerGenerator _webFormsDesignerGenerator;
        private readonly SweepActivity _activity;

        public CleanupOrchestrator(
            IDocumentProvider documentProvider,
            DocumentRouter documentRouter,
            ICodeCleaner codeCleaner,
            ISqlCleaner sqlCleaner,
            IEditorFormatter editorFormatter,
            IWebFormsDesignerGenerator webFormsDesignerGenerator,
            SweepActivity activity)
        {
            _documentProvider = documentProvider;
            _documentRouter = documentRouter;
            _codeCleaner = codeCleaner;
            _sqlCleaner = sqlCleaner;
            _editorFormatter = editorFormatter;
            _webFormsDesignerGenerator = webFormsDesignerGenerator;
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
                SweepSummary roslynSummary = await _codeCleaner.CleanAsync(DocumentSelection.Files(roslynFiles), options, progress, cancellationToken);
                summary.Merge(roslynSummary);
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
    }
}
