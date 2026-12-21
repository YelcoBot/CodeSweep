using System.Text.RegularExpressions;

namespace YelcoBot.CodeSweep.Domain.Services.Whitespace
{
    /// <summary>
    /// Per-line protection for the files formatted by the VS editor (aspx, html, xml, css, js…):
    /// - JS/TS: lines inside template strings (`…`) or strings with line continuation.
    /// - SQL: lines inside multi-line strings and "…" or […] identifiers.
    /// - Others: blocks where line breaks are content: &lt;pre&gt;, &lt;textarea&gt;, &lt;script&gt; and CDATA.
    /// </summary>
    public sealed class EditorTextGuard : ITextGuard
    {
        private static readonly HashSet<string> ScriptExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".js", ".ts", ".jsx", ".tsx", ".mjs", ".cjs"
        };

        private static readonly (Regex Open, Regex Close)[] ProtectedBlocks =
        {
            (new Regex(@"<pre\b", RegexOptions.IgnoreCase), new Regex(@"</pre\s*>", RegexOptions.IgnoreCase)),
            (new Regex(@"<textarea\b", RegexOptions.IgnoreCase), new Regex(@"</textarea\s*>", RegexOptions.IgnoreCase)),
            (new Regex(@"<script\b", RegexOptions.IgnoreCase), new Regex(@"</script\s*>", RegexOptions.IgnoreCase)),
            (new Regex(@"<!\[CDATA\[", RegexOptions.IgnoreCase), new Regex(@"\]\]>", RegexOptions.IgnoreCase))
        };

        private readonly bool[] _protectedLines;

        private EditorTextGuard(bool[] protectedLines)
        {
            _protectedLines = protectedLines;
        }

        public static EditorTextGuard Create(string extension, IReadOnlyList<string> lines)
        {
            if (ScriptExtensions.Contains(extension ?? string.Empty))
                return new EditorTextGuard(ScriptScanner.FindProtectedLines(lines));

            if (string.Equals(extension, ".sql", StringComparison.OrdinalIgnoreCase))
                return new EditorTextGuard(SqlScanner.FindProtectedLines(lines));

            return new EditorTextGuard(FindProtectedBlockLines(lines));
        }

        public bool CanRemoveLine(int lineIndex) => !_protectedLines[lineIndex];

        public bool CanTrimLineEnd(int lineIndex) => !_protectedLines[lineIndex];

        /// <summary>From the line that opens the block to the line that closes it, both included.</summary>
        private static bool[] FindProtectedBlockLines(IReadOnlyList<string> lines)
        {
            bool[] result = new bool[lines.Count];
            int protectedBlock = -1;

            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i];

                if (protectedBlock >= 0)
                {
                    result[i] = true;
                    if (ProtectedBlocks[protectedBlock].Close.IsMatch(line))
                    {
                        protectedBlock = -1;
                    }

                    continue;
                }

                protectedBlock = FindOpenedBlock(line);
                result[i] = protectedBlock >= 0;
            }

            return result;
        }

        /// <summary>Protected block opened on this line and not closed on it (-1 if none).</summary>
        private static int FindOpenedBlock(string line)
        {
            for (int b = 0; b < ProtectedBlocks.Length; b++)
            {
                Match open = ProtectedBlocks[b].Open.Match(line);
                if (open.Success && !ProtectedBlocks[b].Close.IsMatch(line.Substring(open.Index)))
                {
                    return b;
                }
            }

            return -1;
        }
    }
}
