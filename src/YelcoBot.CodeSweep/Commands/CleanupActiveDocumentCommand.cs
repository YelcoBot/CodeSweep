using Community.VisualStudio.Toolkit;
using Microsoft.VisualStudio.Shell;
using YelcoBot.CodeSweep.Application.Localization;
using YelcoBot.CodeSweep.Application.UseCases;
using Task = System.Threading.Tasks.Task;

namespace YelcoBot.CodeSweep.Commands
{
    [Command(PackageGuids.guidCodeSweepPackageCmdSetString, PackageIds.CleanupActiveDocumentCommandId)]
    internal sealed class CleanupActiveDocumentCommand : BaseCommand<CleanupActiveDocumentCommand>
    {
        protected override async Task ExecuteAsync(OleMenuCmdEventArgs e)
        {
            CleanupActiveDocumentUseCase? useCase = CodeSweepPackage.Services?.CreateCleanupActiveDocument();
            if (useCase != null)
            {
                await useCase.ExecuteAsync();
            }
        }

        protected override void BeforeQueryStatus(EventArgs e)
        {
            Command.Text = Strings.CommandCleanupActiveDocument;
        }
    }
}
