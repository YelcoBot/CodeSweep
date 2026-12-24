using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using CS = Microsoft.CodeAnalysis.CSharp;
using CSSyntax = Microsoft.CodeAnalysis.CSharp.Syntax;
using VB = Microsoft.CodeAnalysis.VisualBasic;
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode
{
    /// <summary>
    /// Names that the C# / VB code of the solution mentions where Roslyn finds no reference:
    /// inside string literals (reflection, Invoke("Name"), SelectMethod = "GetItems"), inside inactive #if blocks and
    /// inside cref attributes of documentation comments. Also the namespaces imported by using / Imports and the names
    /// used as generic arguments or in typeof / GetType (DbSet&lt;T&gt;, Deserialize&lt;T&gt;).
    /// Built once per solution snapshot and shared by every document cleaned in parallel.
    /// </summary>
    public sealed class SolutionNameIndex
    {
        private static readonly Regex CrefPattern = new Regex(@"cref\s*=\s*(""[^""]*""|'[^']*')", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private readonly ConditionalWeakTable<Solution, Lazy<Task<SolutionNames>>> _cache = new ConditionalWeakTable<Solution, Lazy<Task<SolutionNames>>>();

        public Task<SolutionNames> GetNamesAsync(Solution solution)
        {
            return _cache.GetValue(solution, s => new Lazy<Task<SolutionNames>>(() => Task.Run(() => BuildAsync(s)))).Value;
        }

        private static async Task<SolutionNames> BuildAsync(Solution solution)
        {
            SolutionNames names = new SolutionNames();

            foreach (Project project in solution.Projects.Where(p => p.Language is LanguageNames.CSharp or LanguageNames.VisualBasic))
            {
                if (project.CompilationOptions is VB.VisualBasicCompilationOptions vbOptions)
                {
                    foreach (VB.GlobalImport import in vbOptions.GlobalImports)
                    {
                        if (import.Clause is VBSyntax.SimpleImportsClauseSyntax simple)
                        {
                            names.ImportedNamespaces.Add(Normalize(simple.Name.ToString()));
                        }
                    }
                }

                foreach (Document document in project.Documents)
                {
                    SyntaxNode? root = await document.GetSyntaxRootAsync().ConfigureAwait(false);
                    if (root == null)
                        continue;

                    foreach (SyntaxNode node in root.DescendantNodes())
                    {
                        if (IsStringText(node))
                        {
                            names.StringNames.UnionWith(MarkupIdentifierIndex.Tokenize(node.ToString()));
                        }
                        else if (GetImportedName(node) is string imported)
                        {
                            names.ImportedNamespaces.Add(Normalize(imported));
                        }
                        else if (IsTypeArgumentOrTypeOf(node))
                        {
                            names.TypeArgumentNames.UnionWith(MarkupIdentifierIndex.Tokenize(node.ToString()));
                        }
                    }

                    foreach (SyntaxTrivia trivia in root.DescendantTrivia())
                    {
                        if (trivia.IsKind(CS.SyntaxKind.DisabledTextTrivia) || trivia.IsKind(VB.SyntaxKind.DisabledTextTrivia))
                        {
                            names.DisabledCodeNames.UnionWith(MarkupIdentifierIndex.Tokenize(trivia.ToString()));
                        }
                        else if (IsCommentTrivia(trivia))
                        {
                            AddCrefNames(trivia.ToFullString(), names.CrefNames);
                        }
                    }
                }
            }

            return names;
        }

        private static void AddCrefNames(string comment, ISet<string> crefNames)
        {
            if (comment.IndexOf("cref", StringComparison.OrdinalIgnoreCase) < 0)
                return;

            foreach (Match match in CrefPattern.Matches(comment))
            {
                crefNames.UnionWith(MarkupIdentifierIndex.Tokenize(match.Groups[1].Value));
            }
        }

        private static bool IsCommentTrivia(SyntaxTrivia trivia)
        {
            return trivia.IsKind(CS.SyntaxKind.SingleLineDocumentationCommentTrivia)
                || trivia.IsKind(CS.SyntaxKind.MultiLineDocumentationCommentTrivia)
                || trivia.IsKind(CS.SyntaxKind.SingleLineCommentTrivia)
                || trivia.IsKind(CS.SyntaxKind.MultiLineCommentTrivia)
                || trivia.IsKind(VB.SyntaxKind.DocumentationCommentTrivia)
                || trivia.IsKind(VB.SyntaxKind.CommentTrivia);
        }

        private static string? GetImportedName(SyntaxNode node)
        {
            return node switch
            {
                CSSyntax.UsingDirectiveSyntax usingDirective => usingDirective.Name?.ToString(),
                VBSyntax.SimpleImportsClauseSyntax importsClause => importsClause.Name.ToString(),
                _ => null
            };
        }

        private static bool IsTypeArgumentOrTypeOf(SyntaxNode node)
        {
            return node is CSSyntax.TypeArgumentListSyntax
                or CSSyntax.TypeOfExpressionSyntax
                or VBSyntax.TypeArgumentListSyntax
                or VBSyntax.GetTypeExpressionSyntax;
        }

        private static string Normalize(string name)
        {
            string trimmed = name.Replace(" ", string.Empty);
            return trimmed.StartsWith("global::", StringComparison.Ordinal) ? trimmed.Substring("global::".Length)
                : trimmed.StartsWith("Global.", StringComparison.OrdinalIgnoreCase) ? trimmed.Substring("Global.".Length)
                : trimmed;
        }

        private static bool IsStringText(SyntaxNode node)
        {
            return node switch
            {
                CSSyntax.LiteralExpressionSyntax literal => literal.IsKind(CS.SyntaxKind.StringLiteralExpression) || literal.IsKind(CS.SyntaxKind.Utf8StringLiteralExpression),
                CSSyntax.InterpolatedStringTextSyntax => true,
                VBSyntax.LiteralExpressionSyntax literal => literal.IsKind(VB.SyntaxKind.StringLiteralExpression),
                VBSyntax.InterpolatedStringTextSyntax => true,
                _ => false
            };
        }
    }

    public sealed class SolutionNames
    {
        public ISet<string> StringNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public ISet<string> DisabledCodeNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Identifiers inside cref="…" of documentation comments (parsed or not).</summary>
        public ISet<string> CrefNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Namespaces of using / Imports directives and VB project imports, without global:: / Global.</summary>
        public ISet<string> ImportedNamespaces { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Identifiers used as generic arguments or inside typeof / GetType.</summary>
        public ISet<string> TypeArgumentNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }
}
