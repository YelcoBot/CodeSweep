using Microsoft.CodeAnalysis;
using YelcoBot.CodeSweep.Domain.Options;
using YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode
{
    /// <summary>Shared helpers for the unused-code tests.</summary>
    internal static class UnusedCodeTest
    {
        public static readonly SweepOptions Members = new SweepOptions { EnableUnusedCode = true, EnableRemoveUnusedMembers = true };

        public static readonly SweepOptions Types = new SweepOptions { EnableUnusedCode = true, EnableRemoveUnusedTypes = true };

        public static readonly SweepOptions TypesWithInternal = new SweepOptions { EnableUnusedCode = true, EnableRemoveUnusedTypes = true, UnusedMethodsIncludeInternal = true };

        public static readonly SweepOptions DeadCode = new SweepOptions { EnableUnusedCode = true, EnableRemoveUnreachableCode = true, EnableRemoveUnusedLocalFunctions = true, EnableRemoveUnusedLabels = true };

        /// <summary>Every kind of removal and every accessibility level on: what must survive this survives anything.</summary>
        public static SweepOptions Everything() => new SweepOptions
        {
            EnableUnusedCode = true,
            EnableRemoveUnreachableCode = true,
            EnableRemoveUnusedLocalFunctions = true,
            EnableRemoveUnusedLabels = true,
            EnableRemoveUnusedMethods = true,
            EnableRemoveUnusedMembers = true,
            EnableRemoveUnusedTypes = true,
            UnusedMethodsIncludePrivate = true,
            UnusedMethodsIncludePrivateProtected = true,
            UnusedMethodsIncludeInternal = true,
            UnusedMethodsIncludeProtected = true,
            UnusedMethodsIncludeProtectedInternal = true,
            UnusedMethodsIncludePublic = true
        };

        public static UnusedCodeRemover CreateRemover() => new UnusedCodeRemover(new MarkupIdentifierIndex(), new SolutionNameIndex());

        /// <summary>Runs the phase on the given files (all of them when none is given).</summary>
        public static Task<UnusedCodeResult> RemoveAsync(TestSolution test, SweepOptions options, params string[] selected)
        {
            List<DocumentId> ids = test.Solution.Projects
                .SelectMany(p => p.Documents)
                .Where(d => selected.Length == 0 || selected.Contains(d.Name))
                .Select(d => d.Id)
                .ToList();
            return CreateRemover().RemoveAsync(test.Solution, ids, options);
        }

        /// <summary>One file in one project: returns its text after the phase.</summary>
        public static async Task<string> CleanAsync(string code, string language, SweepOptions options, string? projectFolder = null)
        {
            using TestSolution test = new TestSolution();
            test.AddProject("TestProject", language, new[] { ("Test", code) }, projectFolder);
            UnusedCodeResult result = await RemoveAsync(test, options);
            return await TestSolution.TextOfAsync(result.Solution, result.Solution.Projects.Single().Documents.Single().Id);
        }

        /// <summary>The compile errors of every project of the solution (used to prove a result still builds).</summary>
        public static async Task<List<string>> ErrorsAsync(Solution solution)
        {
            List<string> errors = new List<string>();
            foreach (Project project in solution.Projects)
            {
                Compilation compilation = (await project.GetCompilationAsync())!;
                errors.AddRange(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()));
            }

            return errors;
        }
    }
}
