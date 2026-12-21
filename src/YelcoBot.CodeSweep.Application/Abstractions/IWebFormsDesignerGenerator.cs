using YelcoBot.CodeSweep.Domain.Results;

namespace YelcoBot.CodeSweep.Application.Abstractions
{
    /// <summary>Regenerates the .designer.cs files of Web Forms files (.aspx, .ascx, .master).</summary>
    public interface IWebFormsDesignerGenerator
    {
        Task<IReadOnlyList<SweepFailure>> RegenerateAsync(IReadOnlyList<string> filePaths, CancellationToken cancellationToken = default);
    }
}
