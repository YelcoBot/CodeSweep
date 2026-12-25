namespace YelcoBot.CodeSweep.Domain.Results
{
    public sealed class SweepSummary
    {
        public int ProcessedFilesCount { get; set; }

        public int ChangedFilesCount { get; set; }

        public TimeSpan Duration { get; set; }

        public bool IsCancelled { get; set; }

        public List<SweepFailure> Failures { get; } = new();

        public List<string> ChangedFilePaths { get; } = new();

        /// <summary>Files left without any type after removing unused types. They are not deleted.</summary>
        public List<string> FilesWithoutTypes { get; } = new();

        /// <summary>Empty namespace declarations removed.</summary>
        public int RemovedNamespacesCount { get; set; }

        /// <summary>Selected files with nothing useful left, offered for deletion after the cleanup (never on save).</summary>
        public List<string> EmptyFiles { get; } = new();

        /// <summary>Empty files the user agreed to delete and that were deleted.</summary>
        public List<string> DeletedFiles { get; } = new();

        public static SweepSummary Cancelled() => new() { IsCancelled = true };

        public void Merge(SweepSummary other)
        {
            ProcessedFilesCount += other.ProcessedFilesCount;
            ChangedFilesCount += other.ChangedFilesCount;
            Duration += other.Duration;
            IsCancelled |= other.IsCancelled;
            Failures.AddRange(other.Failures);
            ChangedFilePaths.AddRange(other.ChangedFilePaths);
            FilesWithoutTypes.AddRange(other.FilesWithoutTypes);
            RemovedNamespacesCount += other.RemovedNamespacesCount;
            EmptyFiles.AddRange(other.EmptyFiles);
            DeletedFiles.AddRange(other.DeletedFiles);
        }
    }
}
