using YelcoBot.CodeSweep.Domain.Results;

namespace YelcoBot.CodeSweep.Application.Abstractions
{
    /// <summary>Answer of a Yes / No / Cancel dialog.</summary>
    public enum UserChoice
    {
        Yes,
        No,
        Cancel
    }

    public interface IUserInteraction
    {
        Task<bool> ConfirmAsync(string title, string message);

        /// <summary>Yes / No / Cancel dialog with <paramref name="defaultChoice"/> as the default button. Closing the dialog counts as Cancel.</summary>
        Task<UserChoice> AskYesNoCancelAsync(string title, string message, UserChoice defaultChoice = UserChoice.Cancel);

        Task ShowSummaryAsync(SweepSummary summary);

        Task RunWithProgressAsync(string title, Func<IProgress<SweepProgress>, CancellationToken, Task> action);
    }
}
