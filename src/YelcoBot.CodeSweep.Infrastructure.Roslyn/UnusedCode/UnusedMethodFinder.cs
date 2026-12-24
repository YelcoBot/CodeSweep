using Microsoft.CodeAnalysis;
using YelcoBot.CodeSweep.Domain.Options;
using CSSyntax = Microsoft.CodeAnalysis.CSharp.Syntax;
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode
{
    /// <summary>Methods that nothing references outside their own body (see <see cref="UnusedMethodPolicy"/>).</summary>
    internal sealed class UnusedMethodFinder : IUnusedCodeFinder
    {
        public bool IsEnabled(SweepOptions options) => options.EnableUnusedCode && options.EnableRemoveUnusedMethods;

        public async Task<IReadOnlyList<Removal>> FindAsync(Document document, SemanticModel model, SyntaxNode root, CycleContext context, CancellationToken cancellationToken)
        {
            bool hasExternalFriends = UnusedCodePolicy.HasExternalFriends(model.Compilation.Assembly, context.Solution);
            List<Removal> removals = new List<Removal>();

            foreach (SyntaxNode declaration in root.DescendantNodes().Where(n => n is CSSyntax.MethodDeclarationSyntax or VBSyntax.MethodBlockSyntax))
            {
                SyntaxNode symbolNode = declaration is VBSyntax.MethodBlockSyntax block ? block.SubOrFunctionStatement : declaration;
                if (model.GetDeclaredSymbol(symbolNode, cancellationToken) is not IMethodSymbol method)
                    continue;

                if (!UnusedMethodPolicy.IsRemovableKind(method))
                    continue;

                Accessibility accessibility = UnusedCodePolicy.GetEffectiveAccessibility(method);
                if (!UnusedCodePolicy.IsAccessibilityIncluded(accessibility, context.Options, hasExternalFriends))
                    continue;

                if (UnusedMethodPolicy.IsProtected(method, context.Options, context.Names, context.MarkupNames))
                    continue;

                string key = ReferenceSearch.KeyOf(RemovalKind.Method, method, declaration);
                if (context.BlockedKeys.Contains(key))
                    continue;

                if (!await ReferenceSearch.IsReferencedOutsideAsync(method, new[] { declaration }, context.Solution, cancellationToken).ConfigureAwait(false))
                {
                    removals.Add(new Removal(key, RemovalKind.Method, declaration, new[] { method.Name }));
                }
            }

            return removals;
        }
    }
}
