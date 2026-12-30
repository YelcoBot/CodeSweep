using Microsoft.CodeAnalysis;
using YelcoBot.CodeSweep.Domain.Options;
using CSSyntax = Microsoft.CodeAnalysis.CSharp.Syntax;
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode
{
    /// <summary>
    /// Types that nothing outside them references (see <see cref="UnusedTypePolicy"/>), decided hierarchy by hierarchy
    /// (<see cref="TypeGroups"/>). References from inside the type itself (all its parts, nested types included) do not
    /// count, and a reference counts only for the type it binds to. Every member is checked too: extension methods,
    /// "using static" and VB modules are used without naming the type, so a member used from outside keeps the type.
    /// A partial type is evaluated once, from the file of its first part, and goes only when all its parts are in the
    /// selected files, none has compile errors and all of them are in the same projects.
    /// </summary>
    internal sealed class UnusedTypeFinder : IUnusedCodeFinder
    {
        public bool IsEnabled(SweepOptions options) => options.EnableUnusedCode && options.EnableRemoveUnusedTypes;

        public async Task<IReadOnlyList<Removal>> FindAsync(Document document, SemanticModel model, SyntaxNode root, CycleContext context, CancellationToken cancellationToken)
        {
            List<Removal> removals = new List<Removal>();

            foreach (SyntaxNode node in root.DescendantNodes())
            {
                SyntaxNode? symbolNode = node switch
                {
                    CSSyntax.BaseTypeDeclarationSyntax or CSSyntax.DelegateDeclarationSyntax or VBSyntax.DelegateStatementSyntax => node,
                    VBSyntax.TypeBlockSyntax block => block.BlockStatement,
                    VBSyntax.EnumBlockSyntax block => block.EnumStatement,
                    _ => null
                };

                if (symbolNode == null || model.GetDeclaredSymbol(symbolNode, cancellationToken) is not INamedTypeSymbol type || !UnusedTypePolicy.IsRemovableKind(type))
                    continue;

                List<SyntaxNode> parts = GetPartNodes(type, cancellationToken);
                if (parts.Count == 0 || parts[0].SyntaxTree != node.SyntaxTree || parts[0].Span != node.Span)
                    continue;

                string? groupKey = await context.TypeGroups.FindRemovalKeyAsync(type, cancellationToken).ConfigureAwait(false);
                if (groupKey == null)
                    continue;

                string key = ReferenceSearch.KeyOf(RemovalKind.Type, type, node);
                List<string> names = UnusedTypePolicy.AllTypes(type)
                    .SelectMany(t => t.GetMembers().Where(m => !m.IsImplicitlyDeclared).Select(m => m.Name).Prepend(t.Name))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                (string? ns, int namespaceMembers) = GetNamespace(type, model.Compilation);
                foreach (SyntaxNode part in parts)
                {
                    removals.Add(new Removal(groupKey, RemovalKind.Type, part, names) { ElementKey = key, Namespace = ns, NamespaceMemberCount = namespaceMembers });
                }
            }

            return removals;
        }

        /// <summary>The declaration node of every part, ordered by file and position (the first one owns the decision).</summary>
        public static List<SyntaxNode> GetPartNodes(INamedTypeSymbol type, CancellationToken cancellationToken)
        {
            return type.DeclaringSyntaxReferences
                .Select(r => r.GetSyntax(cancellationToken))
                .Select(node => node switch
                {
                    VBSyntax.TypeStatementSyntax statement => statement.Parent,
                    VBSyntax.EnumStatementSyntax statement => statement.Parent,
                    _ => node
                })
                .OfType<SyntaxNode>()
                .OrderBy(n => n.SyntaxTree.FilePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(n => n.SpanStart)
                .ToList();
        }

        /// <summary>Every part is in the selected files, without compile errors and in the same projects as the first one.</summary>
        public static async Task<bool> ArePartsRemovableAsync(List<SyntaxNode> parts, Document home, CycleContext context, CancellationToken cancellationToken)
        {
            HashSet<ProjectId> homeProjects = GetProjects(home);

            foreach (SyntaxNode part in parts)
            {
                if (!context.TargetPaths.Contains(part.SyntaxTree.FilePath))
                    return false;

                Document? partDocument = context.Solution.GetDocument(part.SyntaxTree);
                if (partDocument == null)
                    return false;

                if (partDocument.Id == home.Id)
                    continue;

                if (!homeProjects.SetEquals(GetProjects(partDocument)))
                    return false;

                if (await context.HasErrorsAsync(partDocument, cancellationToken).ConfigureAwait(false))
                    return false;
            }

            return true;
        }

        private static HashSet<ProjectId> GetProjects(Document document)
        {
            HashSet<ProjectId> projects = new HashSet<ProjectId>(document.GetLinkedDocumentIds().Select(id => id.ProjectId));
            projects.Add(document.Project.Id);
            return projects;
        }

        private static (string? Namespace, int Members) GetNamespace(INamedTypeSymbol type, Compilation compilation)
        {
            if (type.ContainingType != null || type.ContainingNamespace == null || type.ContainingNamespace.IsGlobalNamespace)
                return (null, 0);

            INamespaceSymbol? merged = compilation.GetCompilationNamespace(type.ContainingNamespace);
            return (type.ContainingNamespace.ToDisplayString(), merged?.GetMembers().Count() ?? int.MaxValue);
        }
    }
}
