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
    /// Arma los servicios de CodeSweep a mano (sin Microsoft.Extensions.DependencyInjection).
    /// VS y SSMS traen su propia copia de esa librería y redirigen todas las versiones a la suya: con una versión
    /// distinta a la del producto, el paquete no cargaba (MissingMethodException en SetSite).
    /// Singletons: una instancia, creada al primer uso. Casos de uso, orquestador y limpiador Roslyn: uno nuevo por uso.
    /// </summary>
    internal sealed class CodeSweepServices
    {
        // Domain / Application
        private readonly Lazy<GeneratedCodeDetector> _generatedCodeDetector;
        private readonly Lazy<DocumentRouter> _documentRouter;
        private readonly Lazy<SweepActivity> _sweepActivity;

        // Roslyn
        private readonly Lazy<DocumentSweeper> _documentSweeper;

        // SQL
        private readonly Lazy<ISqlFormatter> _sqlFormatter;

        // Visual Studio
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

            _documentSweeper = new Lazy<DocumentSweeper>(CreateDocumentSweeper);

            _sqlFormatter = new Lazy<ISqlFormatter>(() => new IsolatedSqlFormatter());

            _workspaceAccessor = new Lazy<IWorkspaceAccessor>(() => new VsWorkspaceAccessor());
            _looseFileStore = new Lazy<ILooseFileStore>(() => new VsLooseFileStore());
            _editorContext = new Lazy<IEditorContext>(() => new VsEditorContext());
            _documentProvider = new Lazy<IDocumentProvider>(() => new VsDocumentProvider(_editorContext.Value));
            _editorFormatter = new Lazy<IEditorFormatter>(CreateEditorFormatter);
            _webFormsDesignerGenerator = new Lazy<IWebFormsDesignerGenerator>(() => new VsWebFormsDesignerGenerator());
            _sqlCleaner = new Lazy<ISqlCleaner>(() => new VsSqlCleaner(_sqlFormatter.Value));
            _userInteraction = new Lazy<IUserInteraction>(() => new VsUserInteraction());
            _sweepLog = new Lazy<ISweepLog>(() => new VsOutputLog());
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
            return new RoslynCodeCleaner(_workspaceAccessor.Value, _documentSweeper.Value, _generatedCodeDetector.Value, _looseFileStore.Value);
        }

        private static DocumentSweeper CreateDocumentSweeper()
        {
            // El orden de ejecución lo da ISweepRule.Order (DocumentSweeper ordena).
            ISweepRule[] rules =
            {
                new RemoveUnusedMethodsRule(new MarkupIdentifierIndex(), new SolutionNameIndex()),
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

        private IEditorFormatter CreateEditorFormatter()
        {
            // El orden lo da IEditorFormatStrategy.Order (VsEditorFormatter ordena). La de ventana es la misma instancia
            // en la lista y como parámetro aparte (el formateador la usa sola cuando el usuario lo acepta).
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
