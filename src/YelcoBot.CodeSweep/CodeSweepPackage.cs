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
    /// <summary>
    /// CodeSweep package. VS looks for the extension DLLs (Application, Roslyn, Sql…) in its install folder.
    /// Help → About shows a fixed version, the same as the manifest (the pipeline publishes with the real one).
    /// The classic Tools → Options page is for VS 2022; in VS 2026 the modern page replaces it (legacyOptionPageId in the registration.json).
    /// It loads when a solution opens, so the menu texts are in the VS language and "cleanup on save" works without running a command first.
    /// It also loads at startup: in SSMS there is almost never a solution open (loose query windows), and the SSMS UIContext
    /// must be active before Tools → Options opens to hide the options of the other languages.
    /// On load it takes the VS UI language (English or Spanish), restricts SSMS to SQL and shows only the T-SQL formatter
    /// options the product (VS / SSMS) does not have.
    /// </summary>
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [ProvideBindingPath]
    [InstalledProductRegistration("CodeSweep", "Fast code cleanup for C#, VB, markup and T-SQL (Visual Studio and SSMS)", "1.0.0")]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    [ProvideOptionPage(typeof(Options.ClassicOptionsPage), "CodeSweep", "General", 0, 0, true)]
    [ProvideAutoLoad(VSConstants.UICONTEXT.SolutionExistsAndFullyLoaded_string, PackageAutoLoadFlags.BackgroundLoad)]
    [ProvideAutoLoad(VSConstants.UICONTEXT.ShellInitialized_string, PackageAutoLoadFlags.BackgroundLoad)]
    [Guid(PackageGuids.guidCodeSweepPackageString)]
    public sealed class CodeSweepPackage : ToolkitPackage
    {
        /// <summary>The CodeSweep services; null until the package finishes loading.</summary>
        internal static CodeSweepServices? Services { get; private set; }

        protected override async System.Threading.Tasks.Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            await base.InitializeAsync(cancellationToken, progress);
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            Strings.Culture = CultureInfo.CurrentUICulture;

            if (VsHost.IsSsms)
            {
                UIContext.FromUIContextGuid(VsHost.SsmsUIContext).IsActive = true;
            }

            await SqlFormatterVisibility.ApplyAsync();

            Services = new CodeSweepServices();

            await this.RegisterCommandsAsync();
            await Services.SaveEventListener.RegisterAsync();
        }
    }
}
