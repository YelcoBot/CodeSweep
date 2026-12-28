using Microsoft.CodeAnalysis;
using YelcoBot.CodeSweep.Domain.Options;
using CS = Microsoft.CodeAnalysis.CSharp;
using CSSyntax = Microsoft.CodeAnalysis.CSharp.Syntax;
using VB = Microsoft.CodeAnalysis.VisualBasic;
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode
{
    /// <summary>
    /// Namespace declarations with nothing inside: left empty by an earlier cycle of this run or already empty.
    /// A declaration that only holds empty namespaces goes whole (the innermost ones go with it). It is kept when it
    /// holds #if code, any other directive, a comment or a C# extern alias, and when it is the last declaration of a
    /// namespace (no type anywhere in the compilation) that a using / Imports or the VB project imports.
    /// </summary>
    internal sealed class EmptyNamespaceFinder : IUnusedCodeFinder
    {
        public bool IsEnabled(SweepOptions options) => options.EnableUnusedCode && options.EnableRemoveEmptyNamespaces;

        public Task<IReadOnlyList<Removal>> FindAsync(Document document, SemanticModel model, SyntaxNode root, CycleContext context, CancellationToken cancellationToken)
        {
            List<Removal> removals = new List<Removal>();
            Dictionary<string, int> ordinals = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (SyntaxNode node in EmptyNamespaces.Declarations(root))
            {
                string name = EmptyNamespaces.NameOf(node);
                ordinals[name] = ordinals.TryGetValue(name, out int ordinal) ? ordinal + 1 : 0;

                if (!EmptyNamespaces.IsEmpty(node) || node.Ancestors().Any(a => EmptyNamespaces.IsDeclaration(a) && IsRemovable(a, model, context, cancellationToken)))
                    continue;

                if (!IsRemovable(node, model, context, cancellationToken))
                    continue;

                string key = "Namespace|" + node.SyntaxTree.FilePath.ToUpperInvariant() + "|" + name + "|" + ordinals[name];
                if (context.BlockedKeys.Contains(key))
                    continue;

                int count = node.DescendantNodesAndSelf().Count(EmptyNamespaces.IsDeclaration);
                removals.Add(new Removal(key, RemovalKind.Namespace, node, name.Split('.')) { NamespaceCount = count });
            }

            return Task.FromResult<IReadOnlyList<Removal>>(removals);
        }

        /// <summary>Empty, and neither it nor a namespace nested in it is the last declaration of an imported namespace.</summary>
        private static bool IsRemovable(SyntaxNode node, SemanticModel model, CycleContext context, CancellationToken cancellationToken)
        {
            if (!EmptyNamespaces.IsEmpty(node))
                return false;

            foreach (SyntaxNode declaration in node.DescendantNodesAndSelf().Where(EmptyNamespaces.IsDeclaration))
            {
                if (GetSymbol(declaration, model, cancellationToken) is not INamespaceSymbol symbol)
                    return false;

                INamespaceSymbol current = symbol;
                for (int level = EmptyNamespaces.NameOf(declaration).Split('.').Length; level > 0 && current != null && !current.IsGlobalNamespace; level--)
                {
                    if (IsKeptByImports(current, model.Compilation, context.Names.Names))
                        return false;

                    current = current.ContainingNamespace;
                }
            }

            return true;
        }

        private static ISymbol? GetSymbol(SyntaxNode declaration, SemanticModel model, CancellationToken cancellationToken)
        {
            return declaration switch
            {
                VBSyntax.NamespaceBlockSyntax block => VB.VisualBasicExtensions.GetDeclaredSymbol(model, block.NamespaceStatement, cancellationToken),
                CSSyntax.BaseNamespaceDeclarationSyntax cs => CS.CSharpExtensions.GetDeclaredSymbol(model, cs, cancellationToken),
                _ => null
            };
        }

        /// <summary>No type of the namespace is left anywhere in the compilation and some file or the VB project imports it.</summary>
        private static bool IsKeptByImports(INamespaceSymbol symbol, Compilation compilation, SolutionNames names)
        {
            INamespaceSymbol merged = compilation.GetCompilationNamespace(symbol) ?? symbol;
            if (HasTypes(merged))
                return false;

            string fullName = symbol.ToDisplayString();
            return names.ImportedNamespaces.Any(imported =>
                string.Equals(imported, fullName, StringComparison.OrdinalIgnoreCase)
                || fullName.EndsWith("." + imported, StringComparison.OrdinalIgnoreCase));
        }

        private static bool HasTypes(INamespaceSymbol symbol)
        {
            return symbol.GetTypeMembers().Length > 0 || symbol.GetNamespaceMembers().Any(HasTypes);
        }
    }

    /// <summary>What an empty namespace declaration is, for <see cref="EmptyNamespaceFinder"/> and <see cref="EmptyFiles"/>.</summary>
    internal static class EmptyNamespaces
    {
        public static bool IsDeclaration(SyntaxNode node) => node is CSSyntax.BaseNamespaceDeclarationSyntax or VBSyntax.NamespaceBlockSyntax;

        /// <summary>Every namespace declaration of the file, outer ones first.</summary>
        public static IEnumerable<SyntaxNode> Declarations(SyntaxNode root)
        {
            return root.DescendantNodes(n => n == root || IsDeclaration(n)).Where(IsDeclaration);
        }

        public static string NameOf(SyntaxNode declaration)
        {
            return declaration switch
            {
                CSSyntax.BaseNamespaceDeclarationSyntax cs => cs.Name.ToString().Replace(" ", string.Empty),
                VBSyntax.NamespaceBlockSyntax vb => vb.NamespaceStatement.Name.ToString().Replace(" ", string.Empty),
                _ => string.Empty
            };
        }

        /// <summary>
        /// Only empty namespaces inside (or nothing), no extern alias, and nothing but spaces and line breaks between its
        /// first and last token: a comment, a directive or an inactive #if block keeps it. A file-scoped C# namespace
        /// also owns what comes after it up to the end of the file.
        /// </summary>
        public static bool IsEmpty(SyntaxNode node)
        {
            switch (node)
            {
                case CSSyntax.BaseNamespaceDeclarationSyntax cs:
                    if (cs.Externs.Count > 0 || !cs.Members.All(m => IsDeclaration(m) && IsEmpty(m)))
                        return false;
                    if (cs is CSSyntax.FileScopedNamespaceDeclarationSyntax && !cs.SyntaxTree.GetRoot().GetLastToken(includeZeroWidth: true).LeadingTrivia.All(IsBlank))
                        return false;
                    break;

                case VBSyntax.NamespaceBlockSyntax vb:
                    if (!vb.Members.All(m => IsDeclaration(m) && IsEmpty(m)))
                        return false;
                    break;

                default:
                    return false;
            }

            return node.DescendantTrivia()
                .Where(t => t.SpanStart >= node.SpanStart && t.Span.End <= node.Span.End)
                .All(IsBlank);
        }

        public static bool IsBlank(SyntaxTrivia trivia)
        {
            return trivia.IsKind(CS.SyntaxKind.WhitespaceTrivia) || trivia.IsKind(CS.SyntaxKind.EndOfLineTrivia)
                || trivia.IsKind(VB.SyntaxKind.WhitespaceTrivia) || trivia.IsKind(VB.SyntaxKind.EndOfLineTrivia)
                || trivia.IsKind(VB.SyntaxKind.LineContinuationTrivia);
        }

        public static bool IsComment(SyntaxTrivia trivia)
        {
            return trivia.IsKind(CS.SyntaxKind.SingleLineCommentTrivia) || trivia.IsKind(CS.SyntaxKind.MultiLineCommentTrivia)
                || trivia.IsKind(VB.SyntaxKind.CommentTrivia);
        }
    }
}
