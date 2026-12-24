using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.CodeAnalysis;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode
{
    /// <summary>
    /// Compares the compile errors of an in-memory solution with those of the original one, for the projects that
    /// contain a changed document and every project that depends on them (selected or not). Errors are compared as a
    /// multiset of (id, file, message), because removing code moves the positions of the errors that were already there.
    /// The errors of the original solution are computed once per project and reused by every cycle.
    /// </summary>
    internal sealed class CompilationVerifier
    {
        private readonly Solution _original;
        private readonly ConcurrentDictionary<ProjectId, Lazy<Task<Dictionary<string, int>>>> _baseline = new ConcurrentDictionary<ProjectId, Lazy<Task<Dictionary<string, int>>>>();

        public CompilationVerifier(Solution original)
        {
            _original = original;
        }

        /// <summary>The errors of <paramref name="candidate"/> that the original solution did not have.</summary>
        public async Task<IReadOnlyList<Diagnostic>> FindNewErrorsAsync(Solution candidate, IEnumerable<DocumentId> changedDocuments, CancellationToken cancellationToken)
        {
            ProjectDependencyGraph graph = candidate.GetProjectDependencyGraph();
            HashSet<ProjectId> projects = new HashSet<ProjectId>();
            foreach (ProjectId changed in changedDocuments.Select(id => id.ProjectId).Distinct())
            {
                projects.Add(changed);
                projects.UnionWith(graph.GetProjectsThatTransitivelyDependOnThisProject(changed));
            }

            IEnumerable<Task<List<Diagnostic>>> tasks = projects
                .Select(candidate.GetProject)
                .Where(p => p != null && p.SupportsCompilation && p.Language is LanguageNames.CSharp or LanguageNames.VisualBasic)
                .Select(p => Task.Run(() => FindNewErrorsAsync(p!, cancellationToken), cancellationToken));

            List<Diagnostic>[] results = await Task.WhenAll(tasks).ConfigureAwait(false);
            return results.SelectMany(r => r).ToList();
        }

        private async Task<List<Diagnostic>> FindNewErrorsAsync(Project project, CancellationToken cancellationToken)
        {
            Dictionary<string, int> baseline = new Dictionary<string, int>(await GetBaselineAsync(project.Id, cancellationToken).ConfigureAwait(false));
            List<Diagnostic> newErrors = new List<Diagnostic>();

            foreach (Diagnostic error in await GetErrorsAsync(project, cancellationToken).ConfigureAwait(false))
            {
                string key = KeyOf(error);
                if (baseline.TryGetValue(key, out int count) && count > 0)
                {
                    baseline[key] = count - 1;
                }
                else
                {
                    newErrors.Add(error);
                }
            }

            return newErrors;
        }

        private Task<Dictionary<string, int>> GetBaselineAsync(ProjectId projectId, CancellationToken cancellationToken)
        {
            return _baseline.GetOrAdd(projectId, id => new Lazy<Task<Dictionary<string, int>>>(async () =>
            {
                Project? project = _original.GetProject(id);
                Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.Ordinal);
                if (project == null)
                    return counts;

                foreach (Diagnostic error in await GetErrorsAsync(project, cancellationToken).ConfigureAwait(false))
                {
                    string key = KeyOf(error);
                    counts[key] = counts.TryGetValue(key, out int count) ? count + 1 : 1;
                }

                return counts;
            })).Value;
        }

        private static async Task<IEnumerable<Diagnostic>> GetErrorsAsync(Project project, CancellationToken cancellationToken)
        {
            Compilation? compilation = await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
            if (compilation == null)
                return Enumerable.Empty<Diagnostic>();

            return compilation.GetDiagnostics(cancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        }

        private static string KeyOf(Diagnostic diagnostic)
        {
            string file = diagnostic.Location.SourceTree?.FilePath ?? string.Empty;
            return diagnostic.Id + "|" + file.ToUpperInvariant() + "|" + diagnostic.GetMessage(CultureInfo.InvariantCulture);
        }
    }
}
