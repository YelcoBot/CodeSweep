namespace YelcoBot.CodeSweep.Application.Abstractions
{
    /// <summary>CodeSweep activity log (in VS: Output window → CodeSweep).</summary>
    public interface ISweepLog
    {
        Task WriteLineAsync(string message);
    }
}
