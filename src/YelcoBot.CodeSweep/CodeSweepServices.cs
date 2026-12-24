using YelcoBot.CodeSweep.Application.Abstractions;
using YelcoBot.CodeSweep.Application.Services;
using YelcoBot.CodeSweep.Application.UseCases;
using YelcoBot.CodeSweep.Domain.Routing;
using YelcoBot.CodeSweep.Domain.Services;
using YelcoBot.CodeSweep.Infrastructure.Roslyn.Abstractions;
using YelcoBot.CodeSweep.Infrastructure.Roslyn.Engine;
using YelcoBot.CodeSweep.Infrastructure.Roslyn.Rules;
using YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedMethods;
using YelcoBot.CodeSweep.Infrastructure.Sql;
using YelcoBot.CodeSweep.Infrastructure.VisualStudio.Editor;
using YelcoBot.CodeSweep.Infrastructure.VisualStudio.Events;
using YelcoBot.CodeSweep.Infrastructure.VisualStudio.Interaction;
using YelcoBot.CodeSweep.Infrastructure.VisualStudio.Settings;
using YelcoBot.CodeSweep.Infrastructure.VisualStudio.Sql;
using YelcoBot.CodeSweep.Infrastructure.VisualStudio.Workspace;

namespace YelcoBot.CodeSweep
{
    /// <summary>
    /// Builds the CodeSweep services by hand (without Microsoft.Extensions.DependencyInjection).
    /// VS and SSMS ship their own copy of that library and redirect every version to theirs: with a version
    /// different from the product's, the package did not load (MissingMethodException in SetSite).
    /// Singletons: one instance, created on first use. Use cases, orchestrator and Roslyn cleaner: a new one per use.
    /// </summary>
    internal sealed class CodeSweepServices
    {
        private readonly Lazy<GeneratedCodeDetector> _generatedCodeDetector;
        private readonly Lazy<DocumentRouter> _documentRouter;
        private readonly Lazy<SweepActivity> _sweepActivity;

        private readonly Lazy<UnusedMethodsRemover> _unusedMethodsRemover;
        private readonly Lazy<DocumentSweeper> _documentSweeper;

        private readonly Lazy<ISqlFormatter> _sqlFormatter;

        private readonly Lazy<IWorkspaceAccessor> _workspaceAccessor;
        private readonly Lazy<ILooseFileStore> _looseFileStore;
        private readonly Lazy<IEditorContext> _editorContext;
        private readonly Lazy<IDocumentProvider> _documentProvider;
        private readonly Lazy<IEditorFormatter> _editorFormatter;
        private readonly Lazy<IWebFormsDesignerGenerator> _webFormsDesignerGenerator;
        private readonly Lazy<ISqlCleaner> _sqlCleaner;
        private readonly Lazy<IUserInteraction> _userInteraction;
        private readonly Lazy<ISweepLog> _sweepLog;
        private readonly Lazy<ISettingsStore> _settingsStore;
        private readonly Lazy<SaveEventListener> _saveEventListener;

        public CodeSweepServices()
        {
            _generatedCodeDetector = new Lazy<GeneratedCodeDetector>(() => new GeneratedCodeDetector());
            _documentRouter = new Lazy<DocumentRouter>(() => new DocumentRouter(_generatedCodeDetector.Value));
            _sweepActivity = new Lazy<SweepActivity>(() => new SweepActivity());

            _unusedMethodsRemover = new Lazy<UnusedMethodsRemover>(() => new UnusedMethodsRemover(new MarkupIdentifierIndex(), new SolutionNameIndex()));
            _documentSweeper = new Lazy<DocumentSweeper>(CreateDocumentSweeper);

            _sqlFormatter = new Lazy<ISqlFormatter>(() => new IsolatedSqlFormatter());

            _workspaceAccessor = new Lazy<IWorkspaceAccessor>(() => new VsWorkspaceAccessor());
            _looseFileStore = new Lazy<ILooseFileStore>(() => new VsLooseFileStore());
            _editorContext = new Lazy<IEditorContext>(() => new VsEditorContext());
            _documentProvider = new Lazy<IDocumentProvider>(() => new VsDocumentProvider(_editorContext.Value));
            _editorFormatter = new Lazy<IEditorFormatter>(CreateEditorFormatter);
            _sweepLog = new Lazy<ISweepLog>(() => new VsOutputLog());
            _webFormsDesignerGenerator = new Lazy<IWebFormsDesignerGenerator>(() => new VsWebFormsDesignerGenerator(_sweepLog.Value));
            _sqlCleaner = new Lazy<ISqlCleaner>(() => new VsSqlCleaner(_sqlFormatter.Value));
            _userInteraction = new Lazy<IUserInteraction>(() => new VsUserInteraction());
            _settingsStore = new Lazy<ISettingsStore>(() => new VsSettingsStore());
            _saveEventListener = new Lazy<SaveEventListener>(() => new SaveEventListener(CreateCleanupOnSave()));
        }

        public ISettingsStore SettingsStore => _settingsStore.Value;

        public SaveEventListener SaveEventListener => _saveEventListener.Value;

        public CleanupActiveDocumentUseCase CreateCleanupActiveDocument()
        {
            return new CleanupActiveDocumentUseCase(CreateOrchestrator(), _editorContext.Value, _settingsStore.Value, _userInteraction.Value);
        }

        public CleanupOpenDocumentsUseCase CreateCleanupOpenDocuments()
        {
            return new CleanupOpenDocumentsUseCase(CreateOrchestrator(), _settingsStore.Value, _userInteraction.Value);
        }

        public CleanupSolutionUseCase CreateCleanupSolution()
        {
            return new CleanupSolutionUseCase(CreateOrchestrator(), _settingsStore.Value, _userInteraction.Value);
        }

        public CleanupSelectedItemsUseCase CreateCleanupSelectedItems()
        {
            return new CleanupSelectedItemsUseCase(CreateOrchestrator(), _documentProvider.Value, _documentRouter.Value, _settingsStore.Value, _userInteraction.Value);
        }

        public ToggleCleanupOnSaveUseCase CreateToggleCleanupOnSave()
        {
            return new ToggleCleanupOnSaveUseCase(_settingsStore.Value);
        }

        private CleanupOnSaveUseCase CreateCleanupOnSave()
        {
            return new CleanupOnSaveUseCase(CreateOrchestrator(), _settingsStore.Value, _sweepActivity.Value, _sweepLog.Value);
        }

        private CleanupOrchestrator CreateOrchestrator()
        {
            return new CleanupOrchestrator(
                _documentProvider.Value,
                _documentRouter.Value,
                CreateCodeCleaner(),
                _sqlCleaner.Value,
                _editorFormatter.Value,
                _webFormsDesignerGenerator.Value,
                _sweepActivity.Value);
        }

        private ICodeCleaner CreateCodeCleaner()
        {
            return new RoslynCodeCleaner(_workspaceAccessor.Value, _unusedMethodsRemover.Value, _documentSweeper.Value, _generatedCodeDetector.Value, _looseFileStore.Value);
        }

        /// <summary>
        /// The execution order comes from ISweepRule.Order (DocumentSweeper sorts them). Unused methods are not a rule:
        /// they are a global phase that runs before these (UnusedMethodsRemover, see RoslynCodeCleaner).
        /// </summary>
        private static DocumentSweeper CreateDocumentSweeper()
        {
            ISweepRule[] rules =
            {
                new RemoveUnusedLocalVariablesRule(),
                new RemoveUnusedUsingsRule(),
                new SortUsingsRule(),
                new ReorganizeMembersRule(),
                new UniformAccessorsRule(),
                new RegionsRule(),
                new BlankLineLayoutRule(),
                new CommentsRule(),
                new WhitespaceRule(),
                new FormatDocumentRule()
            };

            return new DocumentSweeper(rules);
        }

        /// <summary>
        /// The order comes from IEditorFormatStrategy.Order (VsEditorFormatter sorts them). The window strategy is the same
        /// instance in the list and as a separate parameter (the formatter uses it alone when the user accepts it).
        /// </summary>
        private IEditorFormatter CreateEditorFormatter()
        {
            WindowFormatStrategy windowStrategy = new WindowFormatStrategy();
            IEditorFormatStrategy[] strategies =
            {
                new OpenDocumentFormatStrategy(),
                new InvisibleEditorFormatStrategy(),
                windowStrategy
            };

            return new VsEditorFormatter(strategies, windowStrategy, _settingsStore.Value, _userInteraction.Value);
        }
    }
}
