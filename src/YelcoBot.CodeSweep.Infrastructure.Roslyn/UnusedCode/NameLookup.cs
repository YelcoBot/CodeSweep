using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode
{
    /// <summary>
    /// Which projects can use the code of each project: the project itself and every project that depends on it,
    /// directly or not, through a project reference or through a reference to its DLL by path (the file name of the
    /// reference matches the project's assembly name). Built once per run: removing code does not change the graph.
    /// </summary>
    internal sealed class ProjectScopes
    {
        private readonly Dictionary<ProjectId, HashSet<ProjectId>> _dependents = new Dictionary<ProjectId, HashSet<ProjectId>>();
        private readonly ConcurrentDictionary<ProjectId, HashSet<ProjectId>> _closures = new ConcurrentDictionary<ProjectId, HashSet<ProjectId>>();

        public ProjectScopes(Solution solution)
        {
            ILookup<string, ProjectId> byAssembly = solution.Projects.ToLookup(p => p.AssemblyName, p => p.Id, StringComparer.OrdinalIgnoreCase);

            foreach (Project project in solution.Projects)
            {
                foreach (ProjectReference reference in project.ProjectReferences)
                {
                    AddDependent(reference.ProjectId, project.Id);
                }

                foreach (PortableExecutableReference reference in project.MetadataReferences.OfType<PortableExecutableReference>())
                {
                    if (string.IsNullOrEmpty(reference.FilePath))
                        continue;

                    foreach (ProjectId referenced in byAssembly[Path.GetFileNameWithoutExtension(reference.FilePath)])
                    {
                        if (referenced != project.Id)
                        {
                            AddDependent(referenced, project.Id);
                        }
                    }
                }
            }
        }

        /// <summary>The project and every project that depends on it, directly or not.</summary>
        public HashSet<ProjectId> Of(ProjectId project)
        {
            return _closures.GetOrAdd(project, start =>
            {
                HashSet<ProjectId> scope = new HashSet<ProjectId> { start };
                Queue<ProjectId> pending = new Queue<ProjectId>(scope);
                while (pending.Count > 0)
                {
                    if (!_dependents.TryGetValue(pending.Dequeue(), out HashSet<ProjectId>? dependents))
                        continue;

                    foreach (ProjectId dependent in dependents)
                    {
                        if (scope.Add(dependent))
                        {
                            pending.Enqueue(dependent);
                        }
                    }
                }

                return scope;
            });
        }

        private void AddDependent(ProjectId referenced, ProjectId dependent)
        {
            if (!_dependents.TryGetValue(referenced, out HashSet<ProjectId>? dependents))
            {
                dependents = new HashSet<ProjectId>();
                _dependents[referenced] = dependents;
            }

            dependents.Add(dependent);
        }
    }

    /// <summary>
    /// Answers whether a name appears where an element (type, method or member) can be used: in strings, inactive #if
    /// code, crefs, generic arguments / typeof and markup, but only in the projects of its scope. The scope is the
    /// project that declares the element and every project that depends on it (<see cref="ProjectScopes"/>), for each
    /// copy of a linked or multi-targeted file, plus the projects whose strings, markup or configuration files name
    /// the type (or a type that contains it) by its full name ("App.Plugin", Type.GetType, web.config). A member has
    /// the scope of its type. When the scope cannot be told (no source file), the whole solution counts.
    /// </summary>
    internal sealed class NameLookup
    {
        private static readonly SymbolDisplayFormat FullNameFormat = new SymbolDisplayFormat(
            globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
            typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces);

        private readonly Solution _solution;
        private readonly ProjectScopes _projectScopes;
        private readonly MarkupNames _markup;
        private readonly MarkupNames _typeMarkup;
        private readonly ConcurrentDictionary<ISymbol, HashSet<ProjectId>?> _scopes = new ConcurrentDictionary<ISymbol, HashSet<ProjectId>?>(SymbolEqualityComparer.Default);

        public NameLookup(Solution solution, ProjectScopes projectScopes, SolutionNames names, MarkupNames markup, MarkupNames typeMarkup)
        {
            _solution = solution;
            _projectScopes = projectScopes;
            Names = names;
            _markup = markup;
            _typeMarkup = typeMarkup;
        }

        public SolutionNames Names { get; }

        /// <summary>The name of the element appears in a string of its scope.</summary>
        public bool InStrings(ISymbol symbol) => InCode(symbol, p => p.StringNames);

        /// <summary>The name of the element appears in inactive #if code of its scope.</summary>
        public bool InDisabledCode(ISymbol symbol) => InCode(symbol, p => p.DisabledCodeNames);

        /// <summary>The name appears in inactive #if code of the projects that can use the code of the file.</summary>
        public bool InDisabledCode(SyntaxTree tree, string name)
        {
            HashSet<ProjectId>? scope = ScopeOfFiles(new[] { tree });
            return ProjectsOf(scope, Names.Projects).Any(p => p.DisabledCodeNames.Contains(name));
        }

        /// <summary>The name of the element appears in a cref of its scope.</summary>
        public bool InCref(ISymbol symbol) => InCode(symbol, p => p.CrefNames);

        /// <summary>The name of the type appears as a generic argument or in typeof / GetType in its scope.</summary>
        public bool InTypeArguments(ISymbol symbol) => InCode(symbol, p => p.TypeArgumentNames);

        /// <summary>The name of the method or member appears in a markup file of its scope (empty when the markup protection is off).</summary>
        public bool InMarkup(ISymbol symbol) => ProjectsOf(ScopeOf(symbol), _markup.Projects).Any(p => p.Identifiers.Contains(symbol.Name));

        /// <summary>The name of the type appears in a markup or configuration file of its scope.</summary>
        public bool InTypeMarkup(ISymbol symbol) => ProjectsOf(ScopeOf(symbol), _typeMarkup.Projects).Any(p => p.Identifiers.Contains(symbol.Name));

        private bool InCode(ISymbol symbol, Func<ProjectNames, ISet<string>> set)
        {
            return ProjectsOf(ScopeOf(symbol), Names.Projects).Any(p => set(p).Contains(symbol.Name));
        }

        private static IEnumerable<T> ProjectsOf<T>(HashSet<ProjectId>? scope, Dictionary<ProjectId, T> byProject)
        {
            if (scope == null)
                return byProject.Values;

            return scope.Select(id => byProject.TryGetValue(id, out T? value) ? value : default).Where(value => value != null)!;
        }

        /// <summary>The scope of a type, or of the type that contains the method or member. Null means the whole solution.</summary>
        private HashSet<ProjectId>? ScopeOf(ISymbol symbol)
        {
            ISymbol key = symbol as INamedTypeSymbol ?? (ISymbol?)symbol.ContainingType ?? symbol;
            return _scopes.GetOrAdd(key, Compute);
        }

        private HashSet<ProjectId>? Compute(ISymbol symbol)
        {
            HashSet<ProjectId>? scope = ScopeOfFiles(symbol.DeclaringSyntaxReferences.Select(r => r.SyntaxTree));
            if (scope == null)
                return null;

            for (INamedTypeSymbol? type = symbol as INamedTypeSymbol; type != null; type = type.ContainingType)
            {
                string fullName = type.ToDisplayString(FullNameFormat);
                if (fullName.IndexOf('.') < 0)
                    continue;

                scope.UnionWith(Names.Projects.Where(p => p.Value.QualifiedNames.Contains(fullName)).Select(p => p.Key));
                scope.UnionWith(_typeMarkup.Projects.Where(p => p.Value.QualifiedNames.Contains(fullName)).Select(p => p.Key));
                scope.UnionWith(_markup.Projects.Where(p => p.Value.QualifiedNames.Contains(fullName)).Select(p => p.Key));
            }

            return scope;
        }

        /// <summary>The union of the scopes of every project that compiles one of the files (linked copies included).</summary>
        private HashSet<ProjectId>? ScopeOfFiles(IEnumerable<SyntaxTree> trees)
        {
            HashSet<ProjectId> scope = new HashSet<ProjectId>();
            bool found = false;

            foreach (SyntaxTree tree in trees)
            {
                DocumentId? single = string.IsNullOrEmpty(tree.FilePath) ? _solution.GetDocumentId(tree) : null;
                IEnumerable<DocumentId> documents = string.IsNullOrEmpty(tree.FilePath)
                    ? (single == null ? Array.Empty<DocumentId>() : new[] { single })
                    : _solution.GetDocumentIdsWithFilePath(tree.FilePath);

                foreach (DocumentId document in documents)
                {
                    found = true;
                    scope.UnionWith(_projectScopes.Of(document.ProjectId));
                }
            }

            return found ? scope : null;
        }
    }
}
