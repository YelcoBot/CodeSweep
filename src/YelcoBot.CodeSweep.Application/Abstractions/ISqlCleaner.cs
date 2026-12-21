using YelcoBot.CodeSweep.Domain.Options;
using YelcoBot.CodeSweep.Domain.Results;

namespace YelcoBot.CodeSweep.Application.Abstractions
{
    /// <summary>
    /// Cleans .sql files in the background: formatting with <see cref="ISqlFormatter"/> plus the universal rules.
    /// If the file is open its buffer is changed (the user saves); otherwise the file on disk.
    /// </summary>
    public interface ISqlCleaner
    {
        Task<SweepSummary> CleanAsync(
            IReadOnlyList<string> filePaths,
            SweepOptions options,
            IProgress<SweepProgress>? progress = null,
            CancellationToken cancellationToken = default);
    }
}
