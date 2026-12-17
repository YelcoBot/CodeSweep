using System.Globalization;
using System.Runtime.InteropServices;
using Community.VisualStudio.Toolkit;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using YelcoBot.CodeSweep.Application.Localization;
using YelcoBot.CodeSweep.Infrastructure.VisualStudio;
using YelcoBot.CodeSweep.Infrastructure.VisualStudio.Settings;

namespace YelcoBot.CodeSweep
{
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [ProvideBindingPath] // VS busca las DLLs de la extensión (Application, Roslyn, Sql…) en su carpeta de instalación.
    // Help → About. Versión fija, igual que la del manifiesto (el pipeline publica con la real).
    [InstalledProductRegistration("CodeSweep", "Fast code cleanup for C#, VB, markup and T-SQL (Visual Studio and SSMS)", "1.0.0")]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    // Tools → Options clásico (VS 2022). En VS 2026 lo reemplaza la página moderna (legacyOptionPageId en el registration.json).
    [ProvideOptionPage(typeof(Options.ClassicOptionsPage), "CodeSweep", "General", 0, 0, true)]
    // Cargar al abrir una solución: textos del menú en el idioma de VS y "cleanup on save" activo sin usar antes un comando.
    [ProvideAutoLoad(VSConstants.UICONTEXT.SolutionExistsAndFullyLoaded_string, PackageAutoLoadFlags.BackgroundLoad)]
    // Y al iniciar: en SSMS casi nunca hay solución abierta (ventanas de consulta sueltas), y el UIContext de SSMS
    // debe estar activo antes de abrir Tools → Options para ocultar las opciones de los demás lenguajes.
    [ProvideAutoLoad(VSConstants.UICONTEXT.ShellInitialized_string, PackageAutoLoadFlags.BackgroundLoad)]
    [Guid(PackageGuids.guidCodeSweepPackageString)]
    public sealed class CodeSweepPackage : ToolkitPackage
    {
        /// <summary>Los servicios de CodeSweep; null hasta que el paquete termina de cargar.</summary>
        internal static CodeSweepServices? Services { get; private set; }

        protected override async System.Threading.Tasks.Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            await base.InitializeAsync(cancellationToken, progress);
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            // Idioma de la interfaz de VS (en el hilo principal): inglés o español.
            Strings.Culture = CultureInfo.CurrentUICulture;

            // SSMS: solo SQL. Tools → Options oculta lo demás (visibleWhen en CodeSweep.registration.json).
            if (VsHost.IsSsms)
            {
                UIContext.FromUIContextGuid(VsHost.SsmsUIContext).IsActive = true;
            }

            // Formateador T-SQL: CodeSweep solo muestra las opciones que el producto (VS / SSMS) no tiene.
            await SqlFormatterVisibility.ApplyAsync();

            Services = new CodeSweepServices();

            await this.RegisterCommandsAsync();
            await Services.SaveEventListener.RegisterAsync();
        }
    }
}
