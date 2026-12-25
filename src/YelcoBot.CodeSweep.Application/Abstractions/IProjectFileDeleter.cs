using YelcoBot.CodeSweep.Domain.Results;

namespace YelcoBot.CodeSweep.Application.Abstractions
{
    /// <summary>
    /// Deletes files through the project system of the host, so the project file loses their entry
    /// (&lt;Compile Include&gt; of classic .csproj / .vbproj). Never File.Delete on its own.
    /// </summary>
    public interface IProjectFileDeleter
    {
        /// <summary>Open files with changes not saved yet. Read before the cleanup: those are never deleted.</summary>
        Task<IReadOnlyCollection<string>> GetUnsavedFilesAsync();

        /// <summary>
        /// The files that may be deleted: in a project, not read-only, not dependent on another file (DependentUpon)
        /// and without dependent files.
        /// </summary>
        Task<IReadOnlyList<string>> FilterDeletableAsync(IReadOnlyList<string> filePaths);

        /// <summary>Deletes each file from its project, to the Recycle Bin when possible. A failure does not stop the rest.</summary>
        Task<IReadOnlyList<SweepFailure>> DeleteAsync(IReadOnlyList<string> filePaths);
    }
}
