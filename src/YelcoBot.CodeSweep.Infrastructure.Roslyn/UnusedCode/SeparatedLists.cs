using Microsoft.CodeAnalysis;
using CS = Microsoft.CodeAnalysis.CSharp;
using CSSyntax = Microsoft.CodeAnalysis.CSharp.Syntax;
using VB = Microsoft.CodeAnalysis.VisualBasic;
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode
{
    /// <summary>
    /// Takes variables out of "int a, b, c;" / "Private a, b As Integer" / "Private d As Integer, e As String".
    /// RemoveNodes glues the neighbours ("bAs Integer") or doubles the spaces; here the list is rebuilt with the
    /// separators that follow the kept elements, the leading trivia of the original first element and the trailing
    /// trivia of the original last one (VB keeps the end of line there).
    /// </summary>
    internal static class SeparatedLists
    {
        /// <summary>The node is an element of a variable list: its owner and position.</summary>
        public static bool TryGetIndex(SyntaxNode node, out SyntaxNode? owner, out int index)
        {
            owner = node.Parent;
            index = owner switch
            {
                CSSyntax.VariableDeclarationSyntax declaration when node is CSSyntax.VariableDeclaratorSyntax variable && declaration.Variables.Count > 1 => declaration.Variables.IndexOf(variable),
                VBSyntax.VariableDeclaratorSyntax declarator when node is VBSyntax.ModifiedIdentifierSyntax name && declarator.Names.Count > 1 => declarator.Names.IndexOf(name),
                VBSyntax.FieldDeclarationSyntax field when node is VBSyntax.VariableDeclaratorSyntax declarator && field.Declarators.Count > 1 => field.Declarators.IndexOf(declarator),
                _ => -1
            };

            return index >= 0;
        }

        /// <summary>The owner without the elements at <paramref name="drops"/> (indexes of the original list).</summary>
        public static SyntaxNode Drop(SyntaxNode owner, ISet<int> drops)
        {
            return owner switch
            {
                CSSyntax.VariableDeclarationSyntax declaration => declaration.WithVariables(CS.SyntaxFactory.SeparatedList<CSSyntax.VariableDeclaratorSyntax>(Keep(declaration.Variables, drops))),
                VBSyntax.VariableDeclaratorSyntax declarator => declarator.WithNames(VB.SyntaxFactory.SeparatedList<VBSyntax.ModifiedIdentifierSyntax>(Keep(declarator.Names, drops))),
                VBSyntax.FieldDeclarationSyntax field => field.WithDeclarators(VB.SyntaxFactory.SeparatedList<VBSyntax.VariableDeclaratorSyntax>(Keep(field.Declarators, drops))),
                _ => owner
            };
        }

        private static List<SyntaxNodeOrToken> Keep<T>(SeparatedSyntaxList<T> list, ISet<int> drops)
            where T : SyntaxNode
        {
            List<int> kept = Enumerable.Range(0, list.Count).Where(i => !drops.Contains(i)).ToList();
            if (kept.Count == 0 || kept.Count == list.Count)
                return list.GetWithSeparators().ToList();

            List<SyntaxNodeOrToken> result = new List<SyntaxNodeOrToken>();
            for (int j = 0; j < kept.Count; j++)
            {
                T element = list[kept[j]];
                if (j == 0 && kept[j] != 0)
                {
                    element = element.WithLeadingTrivia(list[0].GetLeadingTrivia());
                }

                if (j == kept.Count - 1 && kept[j] != list.Count - 1)
                {
                    element = element.WithTrailingTrivia(list[list.Count - 1].GetTrailingTrivia());
                }

                result.Add(element);
                if (j < kept.Count - 1)
                {
                    result.Add(list.GetSeparator(kept[j]));
                }
            }

            return result;
        }
    }
}
