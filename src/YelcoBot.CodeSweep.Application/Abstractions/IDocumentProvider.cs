using YelcoBot.CodeSweep.Domain.Selection;

namespace YelcoBot.CodeSweep.Application.Abstractions
{
    public interface IDocumentProvider
    {
        Task<IReadOnlyList<string>> GetFilePathsAsync(DocumentSelection selection, CancellationToken cancellationToken = default);

        /// <summary>Describes the current Solution Explorer selection (loose files vs. containers).</summary>
        Task<SolutionExplorerSelectionInfo> DescribeSolutionExplorerSelectionAsync(CancellationToken cancellationToken = default);
    }
}
