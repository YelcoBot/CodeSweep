namespace YelcoBot.CodeSweep.Application.Abstractions
{
    /// <summary>Formats T-SQL (.sql files) without opening editors.</summary>
    public interface ISqlFormatter
    {
        /// <summary>
        /// Returns false (and the reason) when formatting is not safe: syntax errors, SQLCMD (:setvar, $(var))
        /// or the result would lose comments. In that case the file is not touched.
        /// </summary>
        /// <param name="settings">
        /// ScriptDOM property → value ("KeywordCasing" → "Uppercase"), already resolved: the product options (VS / SSMS)
        /// and, for those the product does not have, the CodeSweep ones. The file's .editorconfig wins over these.
        /// </param>
        bool TryFormat(string text, string filePath, IReadOnlyDictionary<string, string> settings, out string formatted, out string? reason);
    }
}
