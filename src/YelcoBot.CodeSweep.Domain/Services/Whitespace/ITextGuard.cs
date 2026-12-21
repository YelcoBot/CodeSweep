namespace YelcoBot.CodeSweep.Domain.Services.Whitespace
{
    /// <summary>
    /// Protects content where spaces and line breaks are text: multi-line strings, template strings,
    /// disabled code, &lt;pre&gt;, &lt;textarea&gt;, &lt;script&gt;, CDATA…
    /// </summary>
    public interface ITextGuard
    {
        /// <summary>The (blank) line can be removed entirely.</summary>
        bool CanRemoveLine(int lineIndex);

        /// <summary>Trailing spaces of the line can be removed.</summary>
        bool CanTrimLineEnd(int lineIndex);
    }
}
