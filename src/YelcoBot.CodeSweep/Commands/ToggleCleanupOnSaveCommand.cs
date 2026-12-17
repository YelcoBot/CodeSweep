using Community.VisualStudio.Toolkit;
using Microsoft.VisualStudio.Shell;
using YelcoBot.CodeSweep.Application.Abstractions;
using YelcoBot.CodeSweep.Application.Localization;
using YelcoBot.CodeSweep.Application.UseCases;
using Task = System.Threading.Tasks.Task;

namespace YelcoBot.CodeSweep.Commands
{
    [Command(PackageGuids.guidCodeSweepPackageCmdSetString, PackageIds.ToggleCleanupOnSaveCommandId)]
    internal sealed class ToggleCleanupOnSaveCommand : BaseCommand<ToggleCleanupOnSaveCommand>
    {
        protected override async Task ExecuteAsync(OleMenuCmdEventArgs e)
        {
            ToggleCleanupOnSaveUseCase? useCase = CodeSweepPackage.Services?.CreateToggleCleanupOnSave();
            if (useCase != null)
            {
                bool newState = await useCase.ExecuteAsync();
                Command.Checked = newState;
            }
        }

        protected override void BeforeQueryStatus(EventArgs e)
        {
            Command.Text = Strings.CommandCleanupOnSave;

            ISettingsStore? settingsStore = CodeSweepPackage.Services?.SettingsStore;
            if (settingsStore != null)
            {
                YelcoBot.CodeSweep.Domain.Options.SweepOptions options = ThreadHelper.JoinableTaskFactory.Run(async () => await settingsStore.GetOptionsAsync());
                Command.Checked = options.CleanupOnSave;
            }
        }
    }
}
