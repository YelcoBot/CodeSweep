using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode
{
    /// <summary>
    /// Decides which types go, hierarchy by hierarchy. A group is every type of the solution joined to the others by
    /// inheritance or interface implementation, at every level. It starts with the types that could be removed (accessibility,
    /// protections, selected files without errors, blocked keys) and takes out, until nothing changes, every type used from
    /// outside the set: a child that stays uses its parent, so the parent stays too. What is left goes together and shares
    /// one removal key, so the compile check undoes it as a whole. A use counts only for the type it binds to: the same
    /// member of a sibling, of the parent or of the interface does not count (<see cref="ReferenceSearch.BindsToAsync"/>).
    /// A type without a hierarchy is a group of one and gets the decision it got before, under its own key.
    /// One instance per cycle; each hierarchy is evaluated once.
    /// </summary>
    internal sealed class TypeGroups
    {
        private readonly CycleContext _context;
        private readonly ConcurrentDictionary<string, Lazy<Task<Decision>>> _decisions = new ConcurrentDictionary<string, Lazy<Task<Decision>>>(StringComparer.Ordinal);

        public TypeGroups(CycleContext context)
        {
            _context = context;
        }

        /// <summary>The removal key of the group the type goes with, or null when it stays.</summary>
        public async Task<string?> FindRemovalKeyAsync(INamedTypeSymbol type, CancellationToken cancellationToken)
        {
            string? id = SymbolIdentity.Of(type, _context.Solution);
            if (id == null)
                return null;

            Decision decision = await _decisions.GetOrAdd(id, _ => new Lazy<Task<Decision>>(() => DecideAsync(type, cancellationToken))).Value.ConfigureAwait(false);
            return decision.Removed.Contains(id) ? decision.Key : null;
        }

        private async Task<Decision> DecideAsync(INamedTypeSymbol type, CancellationToken cancellationToken)
        {
            Candidate? self = await GetCandidateAsync(type, cancellationToken).ConfigureAwait(false);
            if (self == null)
                return Decision.None;

            Dictionary<string, INamedTypeSymbol> component = await GetComponentAsync(type, cancellationToken).ConfigureAwait(false);
            Dictionary<string, Candidate> candidates = new Dictionary<string, Candidate>(StringComparer.Ordinal) { [self.Id] = self };
            foreach (KeyValuePair<string, INamedTypeSymbol> member in component.Where(m => m.Key != self.Id))
            {
                Candidate? candidate = await GetCandidateAsync(member.Value, cancellationToken).ConfigureAwait(false);
                if (candidate != null)
                {
                    candidates[candidate.Id] = candidate;
                }
            }

            List<SyntaxNode> allParts = candidates.Values.SelectMany(c => c.Parts).ToList();
            HashSet<string> set = new HashSet<string>(StringComparer.Ordinal);
            foreach (Candidate candidate in candidates.Values)
            {
                candidate.InnerUses = await FindUsesAsync(candidate, allParts, cancellationToken).ConfigureAwait(false);
                if (candidate.InnerUses != null)
                {
                    set.Add(candidate.Id);
                }
            }

            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (string id in set.ToList())
                {
                    if (candidates[id].InnerUses!.Any(use => !set.Any(other => candidates[other].Parts.Any(part => ReferenceSearch.IsInside(use, part)))))
                    {
                        set.Remove(id);
                        changed = true;
                    }
                }
            }

            Decision decision = new Decision(set, KeyOf(set.Select(id => candidates[id].ElementKey)));
            foreach (string id in component.Keys)
            {
                _decisions.TryAdd(id, new Lazy<Task<Decision>>(() => Task.FromResult(decision)));
            }

            return decision;
        }

        /// <summary>One element keeps its own key (as before); several share one built from all of theirs.</summary>
        private static string KeyOf(IEnumerable<string> elementKeys)
        {
            List<string> keys = elementKeys.OrderBy(k => k, StringComparer.Ordinal).ToList();
            return keys.Count == 1 ? keys[0] : "Types|" + string.Join("+", keys);
        }

        /// <summary>The type could go if nothing used it: every condition of a single type except the references.</summary>
        private async Task<Candidate?> GetCandidateAsync(INamedTypeSymbol type, CancellationToken cancellationToken)
        {
            if (!UnusedTypePolicy.IsRemovableKind(type))
                return null;

            List<SyntaxNode> parts = UnusedTypeFinder.GetPartNodes(type, cancellationToken);
            if (parts.Count == 0)
                return null;

            Document? home = _context.Solution.GetDocument(parts[0].SyntaxTree);
            string? id = SymbolIdentity.Of(type, _context.Solution);
            if (home == null || id == null || await _context.HasErrorsAsync(home, cancellationToken).ConfigureAwait(false))
                return null;

            bool hasExternalFriends = UnusedCodePolicy.HasExternalFriends(type.ContainingAssembly, _context.Solution);
            if (!UnusedCodePolicy.IsAccessibilityIncluded(UnusedCodePolicy.GetEffectiveAccessibility(type), _context.Options, hasExternalFriends))
                return null;

            if (UnusedTypePolicy.IsProtected(type, _context.Options, _context.Names))
                return null;

            string key = ReferenceSearch.KeyOf(RemovalKind.Type, type, parts[0]);
            if (_context.BlockedKeys.Contains(key))
                return null;

            if (!await UnusedTypeFinder.ArePartsRemovableAsync(parts, home, _context, cancellationToken).ConfigureAwait(false))
                return null;

            return new Candidate(type, id, parts, key);
        }

        /// <summary>The types of the solution joined to this one by inheritance or implementation, at every level (itself included).</summary>
        private async Task<Dictionary<string, INamedTypeSymbol>> GetComponentAsync(INamedTypeSymbol type, CancellationToken cancellationToken)
        {
            Solution solution = _context.Solution;
            Dictionary<string, INamedTypeSymbol> found = new Dictionary<string, INamedTypeSymbol>(StringComparer.Ordinal);
            Queue<INamedTypeSymbol> pending = new Queue<INamedTypeSymbol>();

            void Add(INamedTypeSymbol? candidate)
            {
                if (candidate == null)
                    return;

                INamedTypeSymbol original = candidate.OriginalDefinition;
                string? id = SymbolIdentity.Of(original, solution);
                if (id != null && !found.ContainsKey(id))
                {
                    found[id] = original;
                    pending.Enqueue(original);
                }
            }

            Add(type);
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                INamedTypeSymbol current = pending.Dequeue();

                Add(current.BaseType);
                foreach (INamedTypeSymbol @interface in current.Interfaces)
                {
                    Add(@interface);
                }

                if (current.TypeKind == TypeKind.Interface)
                {
                    foreach (INamedTypeSymbol implementation in await SymbolFinder.FindImplementationsAsync(current, solution, transitive: false, cancellationToken: cancellationToken).ConfigureAwait(false))
                    {
                        Add(implementation);
                    }

                    foreach (INamedTypeSymbol derived in await SymbolFinder.FindDerivedInterfacesAsync(current, solution, transitive: false, cancellationToken: cancellationToken).ConfigureAwait(false))
                    {
                        Add(derived);
                    }
                }
                else if (current.TypeKind == TypeKind.Class)
                {
                    foreach (INamedTypeSymbol derived in await SymbolFinder.FindDerivedClassesAsync(current, solution, transitive: false, cancellationToken: cancellationToken).ConfigureAwait(false))
                    {
                        Add(derived);
                    }
                }
            }

            return found;
        }

        /// <summary>
        /// The uses of the type, its nested types and their members that bind to them and come from outside its own
        /// declarations. Null when one comes from outside every candidate of the group (the type stays whatever happens);
        /// otherwise the ones inside other candidates, which count only while those stay.
        /// </summary>
        private async Task<List<Location>?> FindUsesAsync(Candidate candidate, List<SyntaxNode> allParts, CancellationToken cancellationToken)
        {
            List<Location> inner = new List<Location>();

            foreach (INamedTypeSymbol current in UnusedTypePolicy.AllTypes(candidate.Type))
            {
                IEnumerable<ISymbol> symbols = current.GetMembers().Where(m => !m.IsImplicitlyDeclared && m is not INamedTypeSymbol).Prepend(current);
                foreach (ISymbol symbol in symbols)
                {
                    foreach (Location use in await ReferenceSearch.FindUsesOfTypeAsync(symbol, candidate.Type, candidate.Parts, _context.Solution, cancellationToken).ConfigureAwait(false))
                    {
                        if (!allParts.Any(part => ReferenceSearch.IsInside(use, part)))
                            return null;

                        inner.Add(use);
                    }
                }
            }

            return inner;
        }

        private sealed class Candidate
        {
            public Candidate(INamedTypeSymbol type, string id, List<SyntaxNode> parts, string elementKey)
            {
                Type = type;
                Id = id;
                Parts = parts;
                ElementKey = elementKey;
            }

            public INamedTypeSymbol Type { get; }

            public string Id { get; }

            public List<SyntaxNode> Parts { get; }

            public string ElementKey { get; }

            public List<Location>? InnerUses { get; set; }
        }

        private sealed class Decision
        {
            public static readonly Decision None = new Decision(new HashSet<string>(), string.Empty);

            public Decision(HashSet<string> removed, string key)
            {
                Removed = removed;
                Key = key;
            }

            public HashSet<string> Removed { get; }

            public string Key { get; }
        }
    }

    /// <summary>Identifies a source symbol of the solution across compilations: the document and position of its first declaration.</summary>
    internal static class SymbolIdentity
    {
        /// <summary>Null for a symbol declared outside the solution's documents (.NET, a library).</summary>
        public static string? Of(ISymbol symbol, Solution solution)
        {
            SyntaxReference? first = FirstDeclaration(symbol.OriginalDefinition);
            if (first == null)
                return null;

            DocumentId? document = solution.GetDocumentId(first.SyntaxTree);
            return document == null ? null : document.ProjectId.Id + "|" + document.Id + "|" + first.Span.Start;
        }

        /// <summary>Both symbols come from the same declaration (the same file and position), whatever compilation they were read from.</summary>
        public static bool SameDeclaration(ISymbol left, ISymbol right)
        {
            SyntaxReference? a = FirstDeclaration(left.OriginalDefinition);
            SyntaxReference? b = FirstDeclaration(right.OriginalDefinition);
            return a != null && b != null && a.Span == b.Span && string.Equals(a.SyntaxTree.FilePath, b.SyntaxTree.FilePath, StringComparison.OrdinalIgnoreCase);
        }

        private static SyntaxReference? FirstDeclaration(ISymbol symbol)
        {
            ImmutableArray<SyntaxReference> references = symbol.DeclaringSyntaxReferences;
            if (references.IsEmpty)
                return null;

            return references
                .OrderBy(r => r.SyntaxTree.FilePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.Span.Start)
                .First();
        }
    }
}
