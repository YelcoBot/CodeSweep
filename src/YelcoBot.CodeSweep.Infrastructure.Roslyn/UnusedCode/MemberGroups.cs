using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;
using CSSyntax = Microsoft.CodeAnalysis.CSharp.Syntax;
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode
{
    /// <summary>
    /// Inherited methods, properties, indexers and events go in groups. A group is every member joined to the others by
    /// overriding (abstract / virtual / override, MustOverride / Overridable / Overrides) or by interface implementation
    /// (implicit, explicit, VB Implements with another name, a base member that implements the interface of a derived
    /// class), at every level. The whole group goes, at once and under one removal key, only when every member is declared
    /// in the solution (a root in .NET or a library keeps it), is in the selected files without compile errors, has a
    /// checked access level, is not protected, is not under a fixed exclusion and nothing outside the group's own
    /// declarations uses it: a call through the parent or the interface keeps the whole group. Removing only some of them
    /// would break the build or change which method runs. One instance per cycle; each group is evaluated once.
    /// </summary>
    internal sealed class MemberGroups
    {
        private readonly CycleContext _context;
        private readonly ConcurrentDictionary<string, Lazy<Task<Decision>>> _decisions = new ConcurrentDictionary<string, Lazy<Task<Decision>>>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, Lazy<Task<ImmutableArray<INamedTypeSymbol>>>> _derived = new ConcurrentDictionary<string, Lazy<Task<ImmutableArray<INamedTypeSymbol>>>>(StringComparer.Ordinal);

        public MemberGroups(CycleContext context)
        {
            _context = context;
        }

        /// <summary>The member overrides, is overridable or abstract, belongs to an interface or implements one: it only goes with its group.</summary>
        public static bool IsInheritanceMember(ISymbol member)
        {
            if (!IsGroupKind(member))
                return false;

            if (member.IsOverride || member.IsAbstract || member.IsVirtual || member.ContainingType?.TypeKind == TypeKind.Interface)
                return true;

            return UnusedCodePolicy.ImplementsInterfaceMember(member);
        }

        /// <summary>
        /// The member implements an interface member only for a derived class (the base class does not implement that
        /// interface): it only goes with its group too.
        /// </summary>
        public async Task<bool> ImplementsThroughDerivedAsync(ISymbol member, CancellationToken cancellationToken)
        {
            if (!IsGroupKind(member) || member.IsStatic || member.ContainingType is not { TypeKind: TypeKind.Class } type)
                return false;

            foreach (INamedTypeSymbol derived in await GetDerivedClassesAsync(type, cancellationToken).ConfigureAwait(false))
            {
                if (FindImplementedInterfaceMembers(derived, member).Any())
                    return true;
            }

            return false;
        }

        /// <summary>The removal key of the member's group when the whole group goes; null when it stays.</summary>
        public async Task<string?> FindRemovalKeyAsync(ISymbol member, CancellationToken cancellationToken)
        {
            Decision decision = await DecideOnceAsync(member, cancellationToken).ConfigureAwait(false);
            return decision.Key;
        }

        /// <summary>The names a compile error would quote if the group broke something.</summary>
        public async Task<IReadOnlyCollection<string>> NamesOfAsync(ISymbol member, CancellationToken cancellationToken)
        {
            Decision decision = await DecideOnceAsync(member, cancellationToken).ConfigureAwait(false);
            return decision.Names;
        }

        private Task<Decision> DecideOnceAsync(ISymbol member, CancellationToken cancellationToken)
        {
            string? id = SymbolIdentity.Of(member, _context.Solution);
            if (id == null)
                return Task.FromResult(Decision.None);

            return _decisions.GetOrAdd(id, _ => new Lazy<Task<Decision>>(() => DecideAsync(member.OriginalDefinition, cancellationToken))).Value;
        }

        private async Task<Decision> DecideAsync(ISymbol member, CancellationToken cancellationToken)
        {
            Dictionary<string, ISymbol>? group = await GetGroupAsync(member, cancellationToken).ConfigureAwait(false);
            Decision decision = group == null ? Decision.None : await EvaluateAsync(group, cancellationToken).ConfigureAwait(false);

            if (group != null)
            {
                foreach (string id in group.Keys)
                {
                    _decisions.TryAdd(id, new Lazy<Task<Decision>>(() => Task.FromResult(decision)));
                }
            }

            return decision;
        }

        private async Task<Decision> EvaluateAsync(Dictionary<string, ISymbol> group, CancellationToken cancellationToken)
        {
            Solution solution = _context.Solution;
            List<SyntaxNode> declarations = new List<SyntaxNode>();
            List<string> elementKeys = new List<string>();

            foreach (ISymbol member in group.Values)
            {
                if (!IsRemovableGroupMember(member))
                    return Decision.None;

                SyntaxNode? declaration = DeclarationOf(member, cancellationToken);
                Document? document = declaration == null ? null : solution.GetDocument(declaration.SyntaxTree);
                if (declaration == null || document == null || !_context.TargetPaths.Contains(declaration.SyntaxTree.FilePath))
                    return Decision.None;

                if (await _context.HasErrorsAsync(document, cancellationToken).ConfigureAwait(false))
                    return Decision.None;

                if (!IsAccessibilityIncluded(member))
                    return Decision.None;

                bool isProtected = member is IMethodSymbol method
                    ? UnusedMethodPolicy.IsProtected(method, _context.Options, _context.Names)
                    : UnusedMemberPolicy.IsProtected(member, _context.Options, _context.Names);
                if (isProtected)
                    return Decision.None;

                if (await InitializerRunsCodeAsync(member, document, cancellationToken).ConfigureAwait(false))
                    return Decision.None;

                string key = ReferenceSearch.KeyOf(member is IMethodSymbol ? RemovalKind.Method : RemovalKind.Member, member, declaration);
                if (_context.BlockedKeys.Contains(key))
                    return Decision.None;

                declarations.Add(declaration);
                elementKeys.Add(key);
            }

            foreach (ISymbol member in group.Values)
            {
                if (await ReferenceSearch.IsReferencedOutsideAsync(member, declarations, solution, cancellationToken).ConfigureAwait(false))
                    return Decision.None;
            }

            elementKeys.Sort(StringComparer.Ordinal);
            string groupKey = elementKeys.Count == 1 ? elementKeys[0] : "Members|" + string.Join("+", elementKeys);
            List<string> names = group.Values.Select(m => m.Name).Distinct(StringComparer.Ordinal).ToList();
            return new Decision(groupKey, names);
        }

        /// <summary>
        /// Every member joined to this one by overriding or implementation, keyed by declaration. Null when one of them
        /// is declared outside the solution (.NET, a library): that group is never touched.
        /// </summary>
        private async Task<Dictionary<string, ISymbol>?> GetGroupAsync(ISymbol member, CancellationToken cancellationToken)
        {
            Solution solution = _context.Solution;
            Dictionary<string, ISymbol> found = new Dictionary<string, ISymbol>(StringComparer.Ordinal);
            Queue<ISymbol> pending = new Queue<ISymbol>();
            bool external = false;

            void Add(ISymbol? candidate)
            {
                if (candidate == null || external)
                    return;

                ISymbol original = candidate.OriginalDefinition;
                string? id = SymbolIdentity.Of(original, solution);
                if (id == null)
                {
                    external = true;
                }
                else if (!found.ContainsKey(id))
                {
                    found[id] = original;
                    pending.Enqueue(original);
                }
            }

            Add(member);
            while (pending.Count > 0 && !external)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ISymbol current = pending.Dequeue();

                Add(Overridden(current));
                foreach (ISymbol implemented in ExplicitImplementations(current))
                {
                    Add(implemented);
                }

                if (current.ContainingType is { TypeKind: TypeKind.Class or TypeKind.Struct } type)
                {
                    foreach (ISymbol implemented in FindImplementedInterfaceMembers(type, current))
                    {
                        Add(implemented);
                    }

                    if (external)
                        break;

                    if (!current.IsStatic && type.TypeKind == TypeKind.Class)
                    {
                        foreach (INamedTypeSymbol derived in await GetDerivedClassesAsync(type, cancellationToken).ConfigureAwait(false))
                        {
                            foreach (ISymbol implemented in FindImplementedInterfaceMembers(derived, current))
                            {
                                Add(implemented);
                            }
                        }
                    }
                }

                if (external)
                    break;

                foreach (ISymbol @override in await SymbolFinder.FindOverridesAsync(current, solution, cancellationToken: cancellationToken).ConfigureAwait(false))
                {
                    Add(@override);
                }

                if (current.ContainingType?.TypeKind == TypeKind.Interface)
                {
                    foreach (ISymbol implementation in await SymbolFinder.FindImplementationsAsync(current, solution, cancellationToken: cancellationToken).ConfigureAwait(false))
                    {
                        Add(implementation);
                    }
                }
            }

            return external ? null : found;
        }

        /// <summary>The interface members of <paramref name="type"/>'s interfaces that it implements with <paramref name="member"/>.</summary>
        private static IEnumerable<ISymbol> FindImplementedInterfaceMembers(INamedTypeSymbol type, ISymbol member)
        {
            foreach (INamedTypeSymbol @interface in type.AllInterfaces)
            {
                foreach (ISymbol candidate in @interface.GetMembers())
                {
                    if (candidate.Kind != member.Kind || candidate.IsStatic != member.IsStatic)
                        continue;

                    ISymbol? implementation = type.FindImplementationForInterfaceMember(candidate);
                    if (implementation != null && SymbolIdentity.SameDeclaration(implementation, member))
                        yield return candidate;
                }
            }
        }

        private Task<ImmutableArray<INamedTypeSymbol>> GetDerivedClassesAsync(INamedTypeSymbol type, CancellationToken cancellationToken)
        {
            string? id = SymbolIdentity.Of(type, _context.Solution);
            if (id == null)
                return Task.FromResult(ImmutableArray<INamedTypeSymbol>.Empty);

            return _derived.GetOrAdd(id, _ => new Lazy<Task<ImmutableArray<INamedTypeSymbol>>>(async () =>
            {
                IEnumerable<INamedTypeSymbol> derived = await SymbolFinder.FindDerivedClassesAsync(type.OriginalDefinition, _context.Solution, transitive: true, cancellationToken: cancellationToken).ConfigureAwait(false);
                return derived.ToImmutableArray();
            })).Value;
        }

        private static ISymbol? Overridden(ISymbol member)
        {
            return member switch
            {
                IMethodSymbol method => method.OverriddenMethod,
                IPropertySymbol property => property.OverriddenProperty,
                IEventSymbol @event => @event.OverriddenEvent,
                _ => null
            };
        }

        private static IEnumerable<ISymbol> ExplicitImplementations(ISymbol member)
        {
            return member switch
            {
                IMethodSymbol method => method.ExplicitInterfaceImplementations,
                IPropertySymbol property => property.ExplicitInterfaceImplementations,
                IEventSymbol @event => @event.ExplicitInterfaceImplementations,
                _ => Enumerable.Empty<ISymbol>()
            };
        }

        private static bool IsGroupKind(ISymbol member)
        {
            return member switch
            {
                IMethodSymbol method => method.MethodKind is MethodKind.Ordinary or MethodKind.ExplicitInterfaceImplementation,
                IPropertySymbol or IEventSymbol => true,
                _ => false
            };
        }

        /// <summary>
        /// The fixed exclusions: implicit, extern or partial members, Main, pattern methods, VB WithEvents variables and
        /// Default properties, record parameters, members of structs or StructLayout types that store data.
        /// </summary>
        private static bool IsRemovableGroupMember(ISymbol member)
        {
            if (!IsGroupKind(member) || member.IsImplicitlyDeclared || member.IsExtern)
                return false;

            if (member.ContainingType is not { TypeKind: TypeKind.Class or TypeKind.Interface } type)
                return false;

            if (member.DeclaringSyntaxReferences.Length != 1 || UnusedCodePolicy.IsDeclaredPartial(member))
                return false;

            switch (member)
            {
                case IMethodSymbol method:
                    if (method.IsPartialDefinition || method.PartialImplementationPart != null || method.PartialDefinitionPart != null)
                        return false;

                    if (method.IsStatic && string.Equals(method.Name, "Main", StringComparison.OrdinalIgnoreCase))
                        return false;

                    if (UnusedMethodPolicy.PatternMethodNames.Contains(method.Name) || UnusedMethodPolicy.PatternMethodNames.Contains(SimpleName(method.Name)))
                        return false;

                    break;

                case IPropertySymbol property:
                    if (property.IsWithEvents || UnusedMemberPolicy.IsDefaultProperty(property))
                        return false;

                    if (property.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is CSSyntax.ParameterSyntax))
                        return false;

                    break;
            }

            return !(UnusedCodePolicy.HasFieldLayout(type) && UnusedMemberPolicy.StoresData(member));
        }

        /// <summary>"System.IDisposable.Dispose" (a C# explicit implementation) → "Dispose".</summary>
        private static string SimpleName(string name)
        {
            int dot = name.LastIndexOf('.');
            return dot < 0 ? name : name.Substring(dot + 1);
        }

        /// <summary>
        /// The checked access levels. A private implementation of an interface member (C# explicit, VB Private …
        /// Implements) is reached through that member, which is in the group and is checked instead.
        /// </summary>
        private bool IsAccessibilityIncluded(ISymbol member)
        {
            if (member.DeclaredAccessibility == Accessibility.Private && ExplicitImplementations(member).Any())
                return true;

            bool hasExternalFriends = UnusedCodePolicy.HasExternalFriends(member.ContainingAssembly, _context.Solution);
            return UnusedCodePolicy.IsAccessibilityIncluded(UnusedCodePolicy.GetEffectiveAccessibility(member), _context.Options, hasExternalFriends);
        }

        /// <summary>A property or field-like event whose initializer runs code (a call, New, As New…): removing it would run less.</summary>
        private static async Task<bool> InitializerRunsCodeAsync(ISymbol member, Document document, CancellationToken cancellationToken)
        {
            if (member is IMethodSymbol)
                return false;

            SyntaxNode node = member.DeclaringSyntaxReferences[0].GetSyntax(cancellationToken);
            SyntaxNode? value = node switch
            {
                CSSyntax.PropertyDeclarationSyntax property => property.Initializer?.Value,
                CSSyntax.VariableDeclaratorSyntax variable => variable.Initializer?.Value,
                VBSyntax.PropertyStatementSyntax property => property.Initializer?.Value,
                _ => null
            };

            if (node is VBSyntax.PropertyStatementSyntax { AsClause: VBSyntax.AsNewClauseSyntax })
                return true;

            if (value == null)
                return false;

            SemanticModel? model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
            return model == null || !UnusedMemberPolicy.IsSafeInitializer(value, model, cancellationToken);
        }

        /// <summary>
        /// The node a finder removes for the member: the method, property, indexer or event declaration (the VB block
        /// when there is one). Null for a field-like event declared with others ("event EventHandler A, B;").
        /// </summary>
        public static SyntaxNode? DeclarationOf(ISymbol member, CancellationToken cancellationToken)
        {
            if (member.DeclaringSyntaxReferences.Length != 1)
                return null;

            SyntaxNode node = member.DeclaringSyntaxReferences[0].GetSyntax(cancellationToken);
            return node switch
            {
                CSSyntax.MethodDeclarationSyntax or CSSyntax.PropertyDeclarationSyntax or CSSyntax.IndexerDeclarationSyntax or CSSyntax.EventDeclarationSyntax => node,
                CSSyntax.VariableDeclaratorSyntax { Parent: CSSyntax.VariableDeclarationSyntax { Variables.Count: 1, Parent: CSSyntax.EventFieldDeclarationSyntax field } } => field,
                VBSyntax.MethodStatementSyntax { Parent: VBSyntax.MethodBlockSyntax block } => block,
                VBSyntax.MethodStatementSyntax { Parent: VBSyntax.TypeBlockSyntax } => node,
                VBSyntax.PropertyStatementSyntax { Parent: VBSyntax.PropertyBlockSyntax block } => block,
                VBSyntax.PropertyStatementSyntax { Parent: VBSyntax.TypeBlockSyntax } => node,
                VBSyntax.EventStatementSyntax { Parent: VBSyntax.EventBlockSyntax block } => block,
                VBSyntax.EventStatementSyntax { Parent: VBSyntax.TypeBlockSyntax } => node,
                _ => null
            };
        }

        private sealed class Decision
        {
            public static readonly Decision None = new Decision(null, Array.Empty<string>());

            public Decision(string? key, IReadOnlyCollection<string> names)
            {
                Key = key;
                Names = names;
            }

            /// <summary>Null when the group stays.</summary>
            public string? Key { get; }

            public IReadOnlyCollection<string> Names { get; }
        }
    }
}
