using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Text;
using YelcoBot.CodeSweep.Domain.Options;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode
{
    internal enum RemovalKind
    {
        Method,
        Member,
        Type,
        DeadCode,
        Namespace
    }

    internal enum RemovalAction
    {
        /// <summary>Remove the node (and its leading comments; unbalanced #region / #if directives are kept).</summary>
        Remove,

        /// <summary>C# only: replace "label: statement" with the statement.</summary>
        UnwrapLabel
    }

    /// <summary>
    /// One node to take out of one file, found on the snapshot of the current cycle. <see cref="Key"/> identifies the
    /// element across cycles (spans move), so an element blocked by the compile check is not proposed again.
    /// A partial type gives one removal per part, all with the same key.
    /// </summary>
    internal sealed class Removal
    {
        public Removal(string key, RemovalKind kind, SyntaxNode node, IReadOnlyCollection<string> names, RemovalAction action = RemovalAction.Remove)
        {
            Key = key;
            Kind = kind;
            Action = action;
            FilePath = node.SyntaxTree.FilePath;
            Span = node.Span;
            RawKind = node.RawKind;
            Names = names;
        }

        public string Key { get; }

        public RemovalKind Kind { get; }

        public RemovalAction Action { get; }

        public string FilePath { get; }

        public TextSpan Span { get; }

        public int RawKind { get; }

        /// <summary>Names a compile error would mention if this removal broke something.</summary>
        public IReadOnlyCollection<string> Names { get; }

        /// <summary>Types only: full name of the containing namespace (null for the global namespace or a nested type).</summary>
        public string? Namespace { get; set; }

        /// <summary>Types only: types and namespaces the containing namespace has in the compilation.</summary>
        public int NamespaceMemberCount { get; set; }

        /// <summary>Namespaces only: the declarations that go with this one (itself and the empty ones nested in it).</summary>
        public int NamespaceCount { get; set; } = 1;

        public (string Path, TextSpan Span, RemovalAction Action) Location => (FilePath.ToUpperInvariant(), Span, Action);
    }

    /// <summary>What the finders need during one cycle: the snapshot, the options and the indexes, all read-only.</summary>
    internal sealed class CycleContext
    {
        private readonly ConcurrentDictionary<DocumentId, Lazy<Task<bool>>> _hasErrors = new ConcurrentDictionary<DocumentId, Lazy<Task<bool>>>();

        public CycleContext(
            Solution solution,
            SweepOptions options,
            SolutionNames names,
            ISet<string> markupNames,
            ISet<string> typeMarkupNames,
            ISet<string> targetPaths,
            ISet<string> blockedKeys)
        {
            Solution = solution;
            Options = options;
            Names = names;
            MarkupNames = markupNames;
            TypeMarkupNames = typeMarkupNames;
            TargetPaths = targetPaths;
            BlockedKeys = blockedKeys;
        }

        public Solution Solution { get; }

        public SweepOptions Options { get; }

        public SolutionNames Names { get; }

        /// <summary>Names in the markup files, when the markup protection is on (methods and members).</summary>
        public ISet<string> MarkupNames { get; }

        /// <summary>Names in markup and configuration files, always scanned for types and data types.</summary>
        public ISet<string> TypeMarkupNames { get; }

        /// <summary>Paths of the selected files (generated ones excluded): only these change.</summary>
        public ISet<string> TargetPaths { get; }

        /// <summary>Elements whose removal broke the build in an earlier cycle of this run.</summary>
        public ISet<string> BlockedKeys { get; }

        public Task<bool> HasErrorsAsync(Document document, CancellationToken cancellationToken)
        {
            return _hasErrors.GetOrAdd(document.Id, _ => new Lazy<Task<bool>>(async () =>
            {
                SemanticModel? model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
                return model == null || model.GetDiagnostics(cancellationToken: cancellationToken).Any(d => d.Severity == DiagnosticSeverity.Error);
            })).Value;
        }
    }

    /// <summary>Looks for one kind of unused code in a document without compile errors.</summary>
    internal interface IUnusedCodeFinder
    {
        bool IsEnabled(SweepOptions options);

        Task<IReadOnlyList<Removal>> FindAsync(Document document, SemanticModel model, SyntaxNode root, CycleContext context, CancellationToken cancellationToken);
    }

    internal static class ReferenceSearch
    {
        /// <summary>
        /// True when the symbol has a reference outside <paramref name="ownNodes"/> (its own declaration: a recursive
        /// call or a reference from inside the type itself does not count). A private symbol is searched only in the
        /// files of its outermost type.
        /// </summary>
        public static async Task<bool> IsReferencedOutsideAsync(ISymbol symbol, IReadOnlyCollection<SyntaxNode> ownNodes, Solution solution, CancellationToken cancellationToken)
        {
            IImmutableSet<Document>? scope = UnusedCodePolicy.GetEffectiveAccessibility(symbol) == Accessibility.Private ? GetOutermostTypeDocuments(symbol, solution) : null;
            IEnumerable<ReferencedSymbol> references = await SymbolFinder.FindReferencesAsync(symbol, solution, scope, cancellationToken).ConfigureAwait(false);

            return references
                .SelectMany(r => r.Locations)
                .Any(location => !ownNodes.Any(node => IsInside(location.Location, node)));
        }

        public static string KeyOf(RemovalKind kind, ISymbol symbol, SyntaxNode node)
        {
            return kind + "|" + node.SyntaxTree.FilePath.ToUpperInvariant() + "|" + symbol.Kind + "|" + symbol.ToDisplayString();
        }

        private static bool IsInside(Location location, SyntaxNode node)
        {
            return location.SourceTree == node.SyntaxTree && node.Span.Contains(location.SourceSpan);
        }

        /// <summary>A private member is visible to its own type and every type nested in the outermost one, across partial files.</summary>
        private static IImmutableSet<Document>? GetOutermostTypeDocuments(ISymbol symbol, Solution solution)
        {
            INamedTypeSymbol? type = symbol as INamedTypeSymbol ?? symbol.ContainingType;
            if (type == null)
                return null;

            while (type.ContainingType != null)
            {
                type = type.ContainingType;
            }

            ImmutableHashSet<Document>.Builder documents = ImmutableHashSet.CreateBuilder<Document>();
            foreach (SyntaxReference reference in type.DeclaringSyntaxReferences)
            {
                Document? document = solution.GetDocument(reference.SyntaxTree);
                if (document == null)
                    return null;

                documents.Add(document);
            }

            return documents.Count == 0 ? null : documents.ToImmutable();
        }
    }
}
