using System.Text.RegularExpressions;
using YelcoBot.CodeSweep.Domain.Options;
using YelcoBot.CodeSweep.Domain.Routing;

namespace YelcoBot.CodeSweep.Domain.Services.Whitespace
{
    /// <summary>
    /// Markup rules (Web Forms, Razor, HTML, XML / Config, XAML), after Format Document:
    /// 1.8 remove blank lines right inside a tag and 7.2 remove empty comments &lt;!-- --&gt;.
    /// What the <see cref="ITextGuard"/> protects (&lt;pre&gt;, &lt;textarea&gt;, &lt;script&gt;, CDATA) is not touched.
    /// </summary>
    public static class MarkupCleaner
    {
        /// <summary>The line ends with an opening tag (not self-closing and not a closing tag): &lt;div class="x"&gt;.</summary>
        private static readonly Regex EndsWithOpeningTag = new Regex(@"<(?<name>[A-Za-z][\w:.\-]*)(\s[^<>]*)?(?<!/)>\s*$", RegexOptions.Compiled);

        /// <summary>The line starts with a closing tag: &lt;/div&gt;.</summary>
        private static readonly Regex StartsWithClosingTag = new Regex(@"^\s*</[A-Za-z]", RegexOptions.Compiled);

        private static readonly Regex EmptyComment = new Regex(@"<!--\s*-->", RegexOptions.Compiled);

        /// <summary>HTML void elements (&lt;br&gt;, &lt;input …&gt;): they do not open a block.</summary>
        private static readonly HashSet<string> VoidElements = new(StringComparer.OrdinalIgnoreCase)
        {
            "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr"
        };

        public static bool Supports(string extension) => FileTypeGroups.Markup.Contains(extension ?? string.Empty);

        public static bool IsAnyEnabled(SweepOptions options) => options.EnableRemoveBlankLinesInsideTags || options.EnableRemoveEmptyComments;

        /// <summary>Edits to apply, non-overlapping and sorted by position.</summary>
        public static IReadOnlyList<TextEdit> FindEdits(IReadOnlyList<TextLineInfo> lines, ITextGuard guard, SweepOptions options)
        {
            HashSet<int> removed = new HashSet<int>();
            List<TextEdit> edits = new List<TextEdit>();

            if (options.EnableRemoveEmptyComments)
            {
                FindEmptyComments(lines, guard, removed, edits);
            }

            if (options.EnableRemoveBlankLinesInsideTags)
            {
                FindBlankLinesInsideTags(lines, guard, removed);
            }

            edits.AddRange(removed.Select(i => new TextEdit(lines[i].Start, lines[i].LengthIncludingLineBreak, string.Empty)));
            return edits.OrderBy(e => e.Start).ToList();
        }

        /// <summary>If the comment is alone on its line the line is removed; otherwise only the comment.</summary>
        private static void FindEmptyComments(IReadOnlyList<TextLineInfo> lines, ITextGuard guard, HashSet<int> removed, List<TextEdit> edits)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                if (!guard.CanTrimLineEnd(i))
                    continue;

                MatchCollection matches = EmptyComment.Matches(lines[i].Text);
                if (matches.Count == 0)
                    continue;

                if (string.IsNullOrWhiteSpace(EmptyComment.Replace(lines[i].Text, string.Empty)))
                {
                    removed.Add(i);
                    continue;
                }

                foreach (Match match in matches)
                {
                    edits.Add(new TextEdit(lines[i].Start + match.Index, match.Length, string.Empty));
                }
            }
        }

        private static void FindBlankLinesInsideTags(IReadOnlyList<TextLineInfo> lines, ITextGuard guard, HashSet<int> removed)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                if (removed.Contains(i) || lines[i].IsBlank)
                    continue;

                if (OpensTag(lines[i].Text))
                {
                    for (int j = i + 1; j < lines.Count && (removed.Contains(j) || lines[j].IsBlank); j++)
                    {
                        if (lines[j].IsBlank && guard.CanRemoveLine(j))
                        {
                            removed.Add(j);
                        }
                    }
                }

                if (StartsWithClosingTag.IsMatch(lines[i].Text))
                {
                    for (int j = i - 1; j >= 0 && (removed.Contains(j) || lines[j].IsBlank); j--)
                    {
                        if (lines[j].IsBlank && guard.CanRemoveLine(j))
                        {
                            removed.Add(j);
                        }
                    }
                }
            }
        }

        private static bool OpensTag(string line)
        {
            Match match = EndsWithOpeningTag.Match(line);
            return match.Success && !VoidElements.Contains(match.Groups["name"].Value);
        }
    }
}
