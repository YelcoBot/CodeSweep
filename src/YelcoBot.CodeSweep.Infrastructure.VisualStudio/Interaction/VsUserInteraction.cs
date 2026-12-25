using System.IO;
using System.Text;
using Community.VisualStudio.Toolkit;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using YelcoBot.CodeSweep.Application.Abstractions;
using YelcoBot.CodeSweep.Application.Localization;
using YelcoBot.CodeSweep.Domain.Results;

namespace YelcoBot.CodeSweep.Infrastructure.VisualStudio.Interaction
{
    public class VsUserInteraction : IUserInteraction
    {
        private static readonly TimeSpan WaitDialogDelay = TimeSpan.FromSeconds(1);

        public async Task<bool> ConfirmAsync(string title, string message)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            return await VS.MessageBox.ShowConfirmAsync(title, message);
        }

        public async Task<UserChoice> AskYesNoCancelAsync(string title, string message, UserChoice defaultChoice = UserChoice.Cancel)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            VSConstants.MessageBoxResult result = await VS.MessageBox.ShowAsync(
                title,
                message,
                OLEMSGICON.OLEMSGICON_QUERY,
                OLEMSGBUTTON.OLEMSGBUTTON_YESNOCANCEL,
                defaultChoice == UserChoice.Yes ? OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST
                    : defaultChoice == UserChoice.No ? OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_SECOND
                    : OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_THIRD);

            switch (result)
            {
                case VSConstants.MessageBoxResult.IDYES: return UserChoice.Yes;
                case VSConstants.MessageBoxResult.IDNO: return UserChoice.No;
                default: return UserChoice.Cancel;
            }
        }

        public async Task ShowSummaryAsync(SweepSummary summary)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (summary.IsCancelled)
            {
                await VS.StatusBar.ShowMessageAsync(Strings.SummaryCancelled);
                return;
            }

            StringBuilder sb = new StringBuilder();
            sb.AppendLine(Strings.Format(Strings.SummaryProcessed, summary.ProcessedFilesCount));
            sb.AppendLine(Strings.Format(Strings.SummaryChanged, summary.ChangedFilesCount));
            sb.AppendLine(Strings.Format(Strings.SummaryDuration, summary.Duration.TotalSeconds));

            if (summary.RemovedNamespacesCount > 0)
            {
                sb.AppendLine(Strings.Format(Strings.SummaryRemovedNamespaces, summary.RemovedNamespacesCount));
            }

            if (summary.DeletedFiles.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine(Strings.Format(Strings.SummaryDeletedFiles, summary.DeletedFiles.Count));
                foreach (string path in summary.DeletedFiles)
                {
                    sb.AppendLine($" - {path}");
                }
            }

            HashSet<string> deleted = new HashSet<string>(summary.DeletedFiles, StringComparer.OrdinalIgnoreCase);
            List<string> withoutTypes = summary.FilesWithoutTypes.Where(p => !deleted.Contains(p)).ToList();
            if (withoutTypes.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine(Strings.Format(Strings.SummaryFilesWithoutTypes, withoutTypes.Count));
                foreach (string path in withoutTypes)
                {
                    sb.AppendLine($" - {path}");
                }
            }

            if (summary.Failures.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine(Strings.Format(Strings.SummaryFailures, summary.Failures.Count));
                foreach (SweepFailure fail in summary.Failures)
                {
                    sb.AppendLine($" - {fail.FilePath}: {fail.ErrorMessage}");
                }
            }

            await VS.MessageBox.ShowAsync(Strings.SummaryTitle, sb.ToString());
            await VS.StatusBar.ShowMessageAsync(Strings.Format(Strings.SummaryStatusBar, summary.ChangedFilesCount));
        }

        /// <summary>
        /// Runs the action behind the Visual Studio wait dialog, which shows the progress
        /// and lets the user cancel. The dialog only appears when the action takes longer than a moment.
        /// </summary>
        public async Task RunWithProgressAsync(string title, Func<IProgress<SweepProgress>, CancellationToken, Task> action)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            IVsThreadedWaitDialogFactory factory = await VS.GetRequiredServiceAsync<SVsThreadedWaitDialogFactory, IVsThreadedWaitDialogFactory>();
            ThreadedWaitDialogProgressData initialProgress = new ThreadedWaitDialogProgressData(title, isCancelable: true);

            bool finished = false;

            using (ThreadedWaitDialogHelper.Session session = factory.StartWaitDialog(title, initialProgress, WaitDialogDelay))
            {
                Progress<SweepProgress> progress = new Progress<SweepProgress>(p =>
                {
                    if (!finished)
                    {
                        session.Progress.Report(new ThreadedWaitDialogProgressData(title, Path.GetFileName(p.CurrentFilePath), null, isCancelable: true, p.Current, p.Total));
                    }
                });

                try
                {
                    await action(progress, session.UserCancellationToken);
                }
                finally
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    finished = true;
                }
            }
        }
    }
}
