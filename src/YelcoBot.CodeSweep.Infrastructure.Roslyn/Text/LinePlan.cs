using Microsoft.CodeAnalysis.Text;
using YelcoBot.CodeSweep.Domain.Services.Whitespace;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.Text
{
    /// <summary>
    /// Collects per-line changes (remove blank lines, ensure a blank line, remove or replace a line)
    /// and turns them into a single set of TextChange. Never touches what the <see cref="SyntaxTextGuard"/> protects.
    /// </summary>
    internal sealed class LinePlan
    {
        private readonly SyntaxTextGuard _guard;
        private readonly HashSet<int> _removeBlankLinesAfter = new HashSet<int>();
        private readonly HashSet<int> _removeBlankLinesBefore = new HashSet<int>();
        private readonly HashSet<int> _ensureBlankLineBefore = new HashSet<int>();
        private readonly HashSet<int> _removeLines = new HashSet<int>();
        private readonly Dictionary<int, string> _replaceLines = new Dictionary<int, string>();

        public LinePlan(SyntaxTextGuard guard)
        {
            _guard = guard;
        }

        private IReadOnlyList<TextLineInfo> Lines => _guard.Lines;

        public bool IsBlank(int line) => line >= 0 && line < Lines.Count && Lines[line].IsBlank;

        public string GetText(int line) => Lines[line].Text;

        /// <summary>Removes the blank lines right after the line.</summary>
        public void RemoveBlankLinesAfter(int line) => _removeBlankLinesAfter.Add(line);

        /// <summary>Removes the blank lines right before the line.</summary>
        public void RemoveBlankLinesBefore(int line) => _removeBlankLinesBefore.Add(line);

        /// <summary>If the previous line is not blank, adds one.</summary>
        public void EnsureBlankLineBefore(int line) => _ensureBlankLineBefore.Add(line);

        /// <summary>If the next line is not blank, adds one.</summary>
        public void EnsureBlankLineAfter(int line)
        {
            if (line + 1 < Lines.Count && !Lines[line + 1].IsBlank)
            {
                _ensureBlankLineBefore.Add(line + 1);
            }
        }

        public void RemoveLine(int line) => _removeLines.Add(line);

        /// <summary>Replaces the text of the line (without its line break).</summary>
        public void ReplaceLine(int line, string text) => _replaceLines[line] = text;

        /// <summary>Builds the changes sorted by position; insertions (length 0) go before a replacement that starts at the same position.</summary>
        public IReadOnlyList<TextChange> Build()
        {
            HashSet<int> removed = new HashSet<int>(_removeLines);

            foreach (int anchor in _removeBlankLinesAfter)
            {
                for (int j = anchor + 1; j < Lines.Count && Lines[j].IsBlank && _guard.CanRemoveLine(j); j++)
                {
                    removed.Add(j);
                }
            }

            foreach (int anchor in _removeBlankLinesBefore)
            {
                for (int j = anchor - 1; j >= 0 && Lines[j].IsBlank && _guard.CanRemoveLine(j); j--)
                {
                    removed.Add(j);
                }
            }

            List<TextChange> changes = new List<TextChange>();
            string lineBreak = Lines.FirstOrDefault(l => l.LineBreak.Length > 0)?.LineBreak ?? "\r\n";

            foreach (int line in _ensureBlankLineBefore.OrderBy(l => l))
            {
                if (line <= 0 || line >= Lines.Count || removed.Contains(line) || !_guard.CanInsertLineBefore(line))
                    continue;

                int previous = line - 1;
                while (previous >= 0 && removed.Contains(previous))
                {
                    previous--;
                }

                if (previous >= 0 && !Lines[previous].IsBlank)
                {
                    changes.Add(new TextChange(new TextSpan(Lines[line].Start, 0), lineBreak));
                }
            }

            foreach (int line in removed)
            {
                changes.Add(new TextChange(new TextSpan(Lines[line].Start, Lines[line].LengthIncludingLineBreak), string.Empty));
            }

            foreach (KeyValuePair<int, string> replacement in _replaceLines.Where(r => !removed.Contains(r.Key)))
            {
                TextLineInfo line = Lines[replacement.Key];
                if (line.Text != replacement.Value)
                {
                    changes.Add(new TextChange(new TextSpan(line.Start, line.Text.Length), replacement.Value));
                }
            }

            return changes.OrderBy(c => c.Span.Start).ThenBy(c => c.Span.Length).ToList();
        }
    }
}
