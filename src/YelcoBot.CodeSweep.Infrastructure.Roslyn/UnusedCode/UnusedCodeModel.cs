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
        Namespace,

        /// <summary>A using / Imports directive that only kept alive a namespace whose last types go in the same cycle.</summary>
        Import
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
    /// A partial type gives one removal per part, all with the same key. The elements of a hierarchy that go together
    /// share the key too (the compile check undoes them as a whole); <see cref="ElementKey"/> tells each one apart.
    /// </summary>
    internal sealed class Removal
    {
        private string? _elementKey;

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

        /// <summary>The removal key: what the compile check blocks or undoes.</summary>
        public string Key { get; set; }

        /// <summary>The element this removal takes out (the key itself unless the element goes in a group).</summary>
        public string ElementKey
        {
            get => _elementKey ?? Key;
            set => _elementKey = value;
        }

        public RemovalKind Kind { get; }

        public RemovalAction Action { get; }

        public string FilePath { get; }

        public TextSpan Span { get; }

        public int RawKind { get; }

        /// <summary>Names a compile error would mention if this removal broke something.</summary>
        public IReadOnlyCollection<string> Names { get; }

        /// <summary>Members counted by this removal; null means one per name (a multi-variable declaration counts each variable).</summary>
        public int? MemberCount { get; set; }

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
            NameLookup names,
            ISet<string> targetPaths,
            ISet<string> blockedKeys)
        {
            Solution = solution;
            Options = options;
            Names = names;
            TargetPaths = targetPaths;
            BlockedKeys = blockedKeys;
            TypeGroups = new TypeGroups(this);
            MemberGroups = new MemberGroups(this);
        }

        /// <summary>Which inherited members go, decided once per group of overrides and implementations in this cycle.</summary>
        public MemberGroups MemberGroups { get; }

        /// <summary>Which types go, decided once per hierarchy in this cycle.</summary>
        public TypeGroups TypeGroups { get; }

        public Solution Solution { get; }

        public SweepOptions Options { get; }

        /// <summary>
        /// Names in strings, inactive #if code, crefs, generic arguments, markup (when the markup protection is on) and
        /// markup or configuration files (always, for types and data types), looked up in the scope of each element.
        /// </summary>
        public NameLookup Names { get; }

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

        /// <summary>
        /// The references of <paramref name="symbol"/> (the type itself or one of its members) outside
        /// <paramref name="ownNodes"/> that count as uses of <paramref name="type"/>: those that bind to the type, a type
        /// nested in it or a member declared there. A use of the same member of another type (a sibling, the parent, the
        /// interface), which the search also returns, does not count. A reference whose symbol cannot be told counts.
        /// </summary>
        public static async Task<List<Location>> FindUsesOfTypeAsync(ISymbol symbol, INamedTypeSymbol type, IReadOnlyCollection<SyntaxNode> ownNodes, Solution solution, CancellationToken cancellationToken)
        {
            IImmutableSet<Document>? scope = UnusedCodePolicy.GetEffectiveAccessibility(symbol) == Accessibility.Private ? GetOutermostTypeDocuments(symbol, solution) : null;
            IEnumerable<ReferencedSymbol> references = await SymbolFinder.FindReferencesAsync(symbol, solution, scope, cancellationToken).ConfigureAwait(false);
            List<Location> uses = new List<Location>();

            foreach (ReferencedSymbol referenced in references)
            {
                bool searched = SymbolEqualityComparer.Default.Equals(referenced.Definition.OriginalDefinition, symbol.OriginalDefinition);
                foreach (ReferenceLocation reference in referenced.Locations)
                {
                    Location location = reference.Location;
                    if (!location.IsInSource || ownNodes.Any(node => IsInside(location, node)))
                        continue;

                    if (searched || await BindsToAsync(reference, type, cancellationToken).ConfigureAwait(false))
                    {
                        uses.Add(location);
                    }
                }
            }

            return uses;
        }

        /// <summary>
        /// The symbol the reference binds to, read with the semantic model, is the type, a type nested in it or a member
        /// declared there. True when the symbol cannot be told.
        /// </summary>
        public static async Task<bool> BindsToAsync(ReferenceLocation reference, INamedTypeSymbol type, CancellationToken cancellationToken)
        {
            SemanticModel? model = await reference.Document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
            SyntaxNode? root = await reference.Document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            if (model == null || root == null)
                return true;

            SyntaxNode node = root.FindNode(reference.Location.SourceSpan, getInnermostNodeForTie: true);
            SymbolInfo info = model.GetSymbolInfo(node, cancellationToken);
            ISymbol? bound = info.Symbol ?? (info.CandidateSymbols.Length > 0 ? info.CandidateSymbols[0] : null);
            return bound == null || BelongsTo(bound, type);
        }

        /// <summary>The symbol is the type, a type nested in it or a member declared in one of them (compared by declaration).</summary>
        public static bool BelongsTo(ISymbol symbol, INamedTypeSymbol type)
        {
            if (symbol is IAliasSymbol alias)
            {
                symbol = alias.Target;
            }

            if (symbol is IMethodSymbol { ReducedFrom: not null } reduced)
            {
                symbol = reduced.ReducedFrom!;
            }

            INamedTypeSymbol? current = symbol as INamedTypeSymbol ?? symbol.ContainingType;
            if (current == null)
                return true;

            for (; current != null; current = current.ContainingType)
            {
                if (SymbolIdentity.SameDeclaration(current, type))
                    return true;
            }

            return false;
        }

        public static string KeyOf(RemovalKind kind, ISymbol symbol, SyntaxNode node)
        {
            return kind + "|" + node.SyntaxTree.FilePath.ToUpperInvariant() + "|" + symbol.Kind + "|" + symbol.ToDisplayString();
        }

        /// <summary>The location is inside the node: the same file (any linked copy) and a span within it.</summary>
        public static bool IsInside(Location location, SyntaxNode node)
        {
            return location.SourceTree != null
                && node.Span.Contains(location.SourceSpan)
                && (location.SourceTree == node.SyntaxTree || string.Equals(location.SourceTree.FilePath, node.SyntaxTree.FilePath, StringComparison.OrdinalIgnoreCase));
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
