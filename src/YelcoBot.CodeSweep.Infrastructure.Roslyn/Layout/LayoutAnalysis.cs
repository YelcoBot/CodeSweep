using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using YelcoBot.CodeSweep.Domain.Options;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.Layout
{
    /// <summary>Relevant lines of the file (0-based indexes), computed by the language.</summary>
    internal sealed class LayoutAnalysis
    {
        /// <summary>Line that opens a block: ends with "{" (C#) or is a block header (VB: Sub, If, For…).</summary>
        public List<int> OpenerLines { get; } = new List<int>();

        /// <summary>Line that closes a block: starts with "}" (C#) or with End/Next/Loop/Else/Catch/Finally (VB).</summary>
        public List<int> CloserLines { get; } = new List<int>();

        /// <summary>Line where an attribute list ends and the member follows on another line.</summary>
        public List<int> AttributeEndLines { get; } = new List<int>();

        /// <summary>Line that starts with ".Method()" of a chained call.</summary>
        public List<int> ChainedCallLines { get; } = new List<int>();

        /// <summary>First line (including the comments above) of a member that must be separated from the previous one.</summary>
        public List<int> MemberStartLines { get; } = new List<int>();

        /// <summary>#region / #endregion lines.</summary>
        public List<int> RegionLines { get; } = new List<int>();

        /// <summary>First line of each case (except the first one) of a switch / Select Case.</summary>
        public List<int> CaseStartLines { get; } = new List<int>();

        /// <summary>Lines with a single-line comment above a statement or a member.</summary>
        public List<int> CommentLines { get; } = new List<int>();

        /// <summary>Line of the last using / Imports of each usings block.</summary>
        public List<int> LastUsingLines { get; } = new List<int>();
    }

    internal interface ILayoutSyntax
    {
        LayoutAnalysis Analyze(SyntaxNode root, SourceText text, MemberKind blankLineKinds);
    }

    internal static class LayoutSyntax
    {
        private static readonly ILayoutSyntax CSharp = new CSharpLayoutSyntax();
        private static readonly ILayoutSyntax VisualBasic = new VisualBasicLayoutSyntax();

        public static ILayoutSyntax? For(string language) => language switch
        {
            LanguageNames.CSharp => CSharp,
            LanguageNames.VisualBasic => VisualBasic,
            _ => null
        };

        public static int LineOf(SourceText text, int position) => text.Lines.GetLineFromPosition(position).LineNumber;

        /// <summary>The token is the last thing on its line (what follows is on another line).</summary>
        public static bool IsLastOnLine(SourceText text, SyntaxToken token)
        {
            SyntaxToken next = token.GetNextToken();
            return next.RawKind == 0 || LineOf(text, next.SpanStart) > LineOf(text, token.Span.End);
        }

        /// <summary>The token is the first thing on its line (only spaces before it).</summary>
        public static bool IsFirstOnLine(SourceText text, SyntaxToken token)
        {
            TextLine line = text.Lines.GetLineFromPosition(token.SpanStart);
            return string.IsNullOrWhiteSpace(text.ToString(TextSpan.FromBounds(line.Start, token.SpanStart)));
        }

        /// <summary>
        /// First line of a node counting the comments above it. Null if there are directives above it (#if, #region):
        /// nothing is added there so code is not moved between directives.
        /// </summary>
        public static int? StartLineWithComments(SourceText text, SyntaxNode node)
        {
            int position = node.SpanStart;
            foreach (SyntaxTrivia trivia in node.GetLeadingTrivia())
            {
                if (trivia.IsDirective)
                    return null;

                if (!string.IsNullOrWhiteSpace(trivia.ToFullString()))
                {
                    position = trivia.SpanStart;
                    break;
                }
            }

            return LineOf(text, position);
        }

        /// <summary>Adds the start line of each member (except the first one) that must be separated from the previous one.</summary>
        public static void AddMemberStartLines<TMember>(
            LayoutAnalysis analysis,
            SourceText text,
            IReadOnlyList<TMember> members,
            System.Func<TMember, MemberKind> getKind,
            MemberKind blankLineKinds) where TMember : SyntaxNode
        {
            for (int i = 1; i < members.Count; i++)
            {
                if ((getKind(members[i]) & blankLineKinds) == 0 && (getKind(members[i - 1]) & blankLineKinds) == 0)
                    continue;

                int? start = StartLineWithComments(text, members[i]);
                if (start.HasValue && start.Value > LineOf(text, members[i - 1].Span.End))
                {
                    analysis.MemberStartLines.Add(start.Value);
                }
            }
        }
    }
}
