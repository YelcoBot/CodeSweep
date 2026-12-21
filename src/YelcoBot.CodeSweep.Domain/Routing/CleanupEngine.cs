namespace YelcoBot.CodeSweep.Domain.Routing
{
    public enum CleanupEngine
    {
        Skip,
        Roslyn,
        Editor,

        /// <summary>T-SQL: formatted with ScriptDOM in the background, without opening editors.</summary>
        Sql
    }
}
