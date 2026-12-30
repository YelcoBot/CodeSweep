using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using CSSyntax = Microsoft.CodeAnalysis.CSharp.Syntax;
using VB = Microsoft.CodeAnalysis.VisualBasic;
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode
{
    /// <summary>
    /// The using / Imports directives that would stop keeping a namespace whose last types go in this cycle. A directive
    /// lets go when it is a plain "using N;" / "Imports N" (no alias, no global using, one clause), in a selected file
    /// without compile errors and outside #if, and nothing left in that file (outside what this cycle removes) uses a
    /// type, a namespace or an extension method of N. Any other directive, and a VB project import, keeps the namespace.
    /// </summary>
    internal static class ImportReleases
    {
        /// <summary>The directives to remove with the types; null when something still keeps the namespace.</summary>
        public static async Task<List<SyntaxNode>?> FindAsync(string ns, CycleContext context, IReadOnlyList<Removal> removals, CancellationToken cancellationToken)
        {
            Solution solution = context.Solution;
            foreach (Project project in solution.Projects)
            {
                if (project.CompilationOptions is VB.VisualBasicCompilationOptions vbOptions
                    && vbOptions.GlobalImports.Any(i => i.Clause is VBSyntax.SimpleImportsClauseSyntax simple && string.Equals(SolutionNameIndex.Normalize(simple.Name.ToString()), ns, StringComparison.OrdinalIgnoreCase)))
                    return null;
            }

            Dictionary<string, SyntaxNode> released = new Dictionary<string, SyntaxNode>(StringComparer.OrdinalIgnoreCase);
            foreach (Document document in solution.Projects.Where(p => p.Language is LanguageNames.CSharp or LanguageNames.VisualBasic).SelectMany(p => p.Documents))
            {
                SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
                if (root == null)
                    continue;

                List<SyntaxNode> directives = root.DescendantNodes(n => n is not (CSSyntax.MemberDeclarationSyntax and not CSSyntax.BaseNamespaceDeclarationSyntax) and not VBSyntax.TypeBlockSyntax)
                    .Where(n => ImportedName(n) is string name && string.Equals(SolutionNameIndex.Normalize(name), ns, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (directives.Count == 0)
                    continue;

                if (document.FilePath == null || !context.TargetPaths.Contains(document.FilePath))
                    return null;

                if (await context.HasErrorsAsync(document, cancellationToken).ConfigureAwait(false))
                    return null;

                SemanticModel? model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
                if (model == null)
                    return null;

                List<TextSpan> removed = removals.Where(r => string.Equals(r.FilePath, document.FilePath, StringComparison.OrdinalIgnoreCase)).Select(r => r.Span).ToList();
                List<TextSpan> conditional = UnusedCodeRemover.ConditionalBlocks(root);
                foreach (SyntaxNode directive in directives)
                {
                    SyntaxNode? removable = RemovableDirective(directive);
                    if (removable == null || conditional.Any(block => block.OverlapsWith(removable.Span)))
                        return null;

                    released[document.FilePath + "|" + removable.SpanStart] = removable;
                }

                if (UsesNamespace(root, model, ns, removed, cancellationToken))
                    return null;
            }

            return released.Values.ToList();
        }

        /// <summary>The namespace a using / Imports clause names (an alias or a using static too: they are rejected later).</summary>
        private static string? ImportedName(SyntaxNode node)
        {
            return node switch
            {
                CSSyntax.UsingDirectiveSyntax usingDirective => usingDirective.Name?.ToString(),
                VBSyntax.SimpleImportsClauseSyntax clause => clause.Name.ToString(),
                _ => null
            };
        }

        /// <summary>The whole directive when it is a plain one; null for an alias, a global using, a using static or a VB statement with several clauses.</summary>
        private static SyntaxNode? RemovableDirective(SyntaxNode node)
        {
            return node switch
            {
                CSSyntax.UsingDirectiveSyntax { Alias: null } usingDirective when usingDirective.GlobalKeyword.RawKind == 0 && usingDirective.StaticKeyword.RawKind == 0 => usingDirective,
                VBSyntax.SimpleImportsClauseSyntax { Alias: null, Parent: VBSyntax.ImportsStatementSyntax { ImportsClauses.Count: 1 } statement } => statement,
                _ => null
            };
        }

        /// <summary>A name outside the directives and the removed spans binds to a type, a namespace or an extension method of the namespace.</summary>
        private static bool UsesNamespace(SyntaxNode root, SemanticModel model, string ns, List<TextSpan> removed, CancellationToken cancellationToken)
        {
            foreach (SyntaxNode node in root.DescendantNodes(n => n is not (CSSyntax.UsingDirectiveSyntax or VBSyntax.ImportsStatementSyntax)))
            {
                if (node is not (CSSyntax.SimpleNameSyntax or VBSyntax.SimpleNameSyntax))
                    continue;

                if (removed.Any(span => span.Contains(node.Span)))
                    continue;

                SymbolInfo info = model.GetSymbolInfo(node, cancellationToken);
                foreach (ISymbol symbol in info.Symbol != null ? new[] { info.Symbol } : info.CandidateSymbols.ToArray())
                {
                    if (BelongsToNamespace(symbol, ns))
                        return true;
                }
            }

            return false;
        }

        private static bool BelongsToNamespace(ISymbol symbol, string ns)
        {
            if (symbol is IMethodSymbol { ReducedFrom: not null } reduced)
            {
                symbol = reduced.ReducedFrom!;
            }

            INamespaceSymbol? container = symbol switch
            {
                INamespaceSymbol namespaceSymbol => namespaceSymbol.ContainingNamespace,
                INamedTypeSymbol type => Outermost(type).ContainingNamespace,
                IMethodSymbol { IsExtensionMethod: true } method => Outermost(method.ContainingType).ContainingNamespace,
                _ => null
            };

            return container != null && !container.IsGlobalNamespace && string.Equals(container.ToDisplayString(), ns, StringComparison.OrdinalIgnoreCase);
        }

        private static INamedTypeSymbol Outermost(INamedTypeSymbol type)
        {
            while (type.ContainingType != null)
            {
                type = type.ContainingType;
            }

            return type;
        }
    }
}
