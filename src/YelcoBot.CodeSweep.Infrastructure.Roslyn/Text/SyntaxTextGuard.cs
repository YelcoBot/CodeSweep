using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using YelcoBot.CodeSweep.Domain.Services.Whitespace;
using CSharpKind = Microsoft.CodeAnalysis.CSharp.SyntaxKind;
using VBKind = Microsoft.CodeAnalysis.VisualBasic.SyntaxKind;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.Text
{
    /// <summary>
    /// Uses the Roslyn tree to know whether whitespace is "between tokens" or part of a multi-line string,
    /// a VB XML literal or disabled code (#if false / #If False).
    /// </summary>
    internal sealed class SyntaxTextGuard : ITextGuard
    {
        private readonly SyntaxNode _root;

        public SyntaxTextGuard(SyntaxNode root, IReadOnlyList<TextLineInfo> lines)
        {
            _root = root;
            Lines = lines;
        }

        public IReadOnlyList<TextLineInfo> Lines { get; }

        public static List<TextLineInfo> GetLines(SourceText text)
        {
            return text.Lines
                .Select(l => new TextLineInfo(l.Start, text.ToString(l.Span), text.ToString(TextSpan.FromBounds(l.End, l.EndIncludingLineBreak))))
                .ToList();
        }

        /// <summary>Blank line that is whitespace / line-break trivia only (not inside a token, comment or disabled code).</summary>
        public bool CanRemoveLine(int lineIndex)
        {
            TextLineInfo line = Lines[lineIndex];
            foreach (int position in new[] { line.Start, line.Start + line.LengthIncludingLineBreak - 1 })
            {
                if (position < line.Start || position >= _root.FullSpan.End)
                    continue;

                if (IsInsideToken(position))
                    return false;

                SyntaxTrivia trivia = _root.FindTrivia(position, findInsideTrivia: true);
                if (trivia.RawKind == 0 || !string.IsNullOrWhiteSpace(trivia.ToString()))
                    return false;
            }

            return true;
        }

        /// <summary>The trailing spaces are not part of a token (multi-line string) or of disabled code.</summary>
        public bool CanTrimLineEnd(int lineIndex)
        {
            TextLineInfo line = Lines[lineIndex];
            int position = line.Start + line.Text.TrimEnd().Length;

            if (position >= _root.FullSpan.End)
                return true;

            if (IsInsideToken(position))
                return false;

            SyntaxTrivia trivia = _root.FindTrivia(position, findInsideTrivia: true);
            return !IsDisabledText(trivia);
        }

        /// <summary>The start of the line is between tokens: a line break can be inserted there.</summary>
        public bool CanInsertLineBefore(int lineIndex)
        {
            int position = Lines[lineIndex].Start;
            if (position >= _root.FullSpan.End)
                return false;

            return !IsInsideToken(position) && !IsDisabledText(_root.FindTrivia(position, findInsideTrivia: true));
        }

        private bool IsInsideToken(int position)
        {
            SyntaxToken token = _root.FindToken(position, findInsideTrivia: true);
            return token.Span.Contains(position);
        }

        private bool IsDisabledText(SyntaxTrivia trivia)
        {
            return _root.Language == LanguageNames.CSharp
                ? trivia.RawKind == (int)CSharpKind.DisabledTextTrivia
                : trivia.RawKind == (int)VBKind.DisabledTextTrivia;
        }
    }
}
