using System.Text;
using YelcoBot.CodeSweep.Application.Abstractions;
using YelcoBot.CodeSweep.Application.Localization;
using YelcoBot.CodeSweep.Domain.Results;

namespace YelcoBot.CodeSweep.Application.Services
{
    /// <summary>
    /// After a cleanup started by the user (never on save): one dialog lists the empty files of the summary and asks
    /// whether to delete them, with No as the default. No or Cancel keeps every file; the rest of the cleanup is
    /// already applied either way. Yes deletes them through the project; a failure is reported and the rest go on.
    /// </summary>
    public class EmptyFileDeletion
    {
        private const int MaxFilesInMessage = 20;

        private readonly IProjectFileDeleter _fileDeleter;
        private readonly IUserInteraction _userInteraction;

        public EmptyFileDeletion(IProjectFileDeleter fileDeleter, IUserInteraction userInteraction)
        {
            _fileDeleter = fileDeleter;
            _userInteraction = userInteraction;
        }

        public async Task OfferAsync(SweepSummary summary)
        {
            if (summary.IsCancelled || summary.EmptyFiles.Count == 0)
                return;

            List<string> files = summary.EmptyFiles.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            UserChoice choice = await _userInteraction.AskYesNoCancelAsync(Strings.EmptyFilesTitle, BuildMessage(files), UserChoice.No);
            if (choice != UserChoice.Yes)
                return;

            IReadOnlyList<SweepFailure> failures = await _fileDeleter.DeleteAsync(files);
            HashSet<string> failed = new HashSet<string>(failures.Select(f => f.FilePath), StringComparer.OrdinalIgnoreCase);

            summary.DeletedFiles.AddRange(files.Where(f => !failed.Contains(f)));
            summary.Failures.AddRange(failures);
        }

        private static string BuildMessage(List<string> files)
        {
            StringBuilder message = new StringBuilder();
            message.AppendLine(Strings.Format(Strings.EmptyFilesHeader, files.Count));
            message.AppendLine();

            foreach (string file in files.Take(MaxFilesInMessage))
            {
                message.AppendLine(" - " + file);
            }

            if (files.Count > MaxFilesInMessage)
            {
                message.AppendLine(Strings.Format(Strings.SelectedItemsMore, files.Count - MaxFilesInMessage));
            }

            message.AppendLine();
            message.AppendLine(Strings.EmptyFilesQuestion);
            message.Append(Strings.EmptyFilesKeepNote);
            return message.ToString();
        }
    }
}
