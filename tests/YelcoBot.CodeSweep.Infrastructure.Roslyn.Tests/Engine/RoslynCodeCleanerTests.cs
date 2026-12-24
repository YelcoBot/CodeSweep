using FluentAssertions;
using Microsoft.CodeAnalysis;
using NSubstitute;
using Xunit;
using YelcoBot.CodeSweep.Domain.Options;
using YelcoBot.CodeSweep.Domain.Results;
using YelcoBot.CodeSweep.Domain.Selection;
using YelcoBot.CodeSweep.Domain.Services;
using YelcoBot.CodeSweep.Infrastructure.Roslyn.Abstractions;
using YelcoBot.CodeSweep.Infrastructure.Roslyn.Engine;
using YelcoBot.CodeSweep.Infrastructure.Roslyn.Rules;
using YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.Engine
{
    public class RoslynCodeCleanerTests
    {
        private static readonly SweepOptions WithInternal = new SweepOptions { EnableUnusedCode = true, EnableRemoveUnusedMethods = true, UnusedMethodsIncludeInternal = true };

        private static RoslynCodeCleaner CreateCleaner(TestSolution test, params ISweepRule[] rules)
        {
            return new RoslynCodeCleaner(
                new TestWorkspaceAccessor(test.Workspace),
                new UnusedCodeRemover(new MarkupIdentifierIndex(), new SolutionNameIndex()),
                new DocumentSweeper(rules),
                new GeneratedCodeDetector(),
                Substitute.For<ILooseFileStore>());
        }

        private static TestSolution CreateChain()
        {
            return TestSolution.Create(LanguageNames.CSharp,
                ("A.cs", "public class A { internal static void First() { B.Second(); } public void Run() { } }"),
                ("B.cs", "public class B { internal static void Second() { C.Third(); } }"),
                ("C.cs", "public class C { internal static void Third() { } }"),
                ("NotSelected.cs", "public class NotSelected { internal static void Lonely() { } }"));
        }

        [Fact]
        public async Task RemovesChainAcrossFiles_AndAppliesIt_InOneRun()
        {
            using TestSolution test = CreateChain();
            DocumentSelection selection = DocumentSelection.Files(new[] { "A.cs", "B.cs", "C.cs" }.Select(test.PathOf));

            SweepSummary summary = await CreateCleaner(test).CleanAsync(selection, WithInternal);

            summary.ChangedFilesCount.Should().Be(3);
            summary.Failures.Should().BeEmpty();
            (await TestSolution.TextOfAsync(test.Solution, test.IdOf("A.cs"))).Should().NotContain("First").And.Contain("Run()");
            (await TestSolution.TextOfAsync(test.Solution, test.IdOf("B.cs"))).Should().NotContain("Second");
            (await TestSolution.TextOfAsync(test.Solution, test.IdOf("C.cs"))).Should().NotContain("Third");
        }

        [Fact]
        public async Task NotSelectedFile_IsNeverChanged()
        {
            using TestSolution test = CreateChain();
            string before = await TestSolution.TextOfAsync(test.Solution, test.IdOf("NotSelected.cs"));
            DocumentSelection selection = DocumentSelection.Files(new[] { "A.cs", "B.cs", "C.cs" }.Select(test.PathOf));

            await CreateCleaner(test, new WhitespaceRule()).CleanAsync(selection, WithInternal);

            (await TestSolution.TextOfAsync(test.Solution, test.IdOf("NotSelected.cs"))).Should().Be(before);
        }

        /// <summary>No phase 2 rules: the file changes only in phase 1, and it must still be saved.</summary>
        [Fact]
        public async Task FileChangedOnlyInPhaseOne_IsSaved()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp, ("C.cs", "public class C { internal static void Third() { } }"));

            SweepSummary summary = await CreateCleaner(test).CleanAsync(DocumentSelection.File(test.PathOf("C.cs")), WithInternal);

            summary.ChangedFilesCount.Should().Be(1);
            (await TestSolution.TextOfAsync(test.Solution, test.IdOf("C.cs"))).Should().NotContain("Third");
        }

        [Fact]
        public async Task SecondRun_ChangesNothing()
        {
            using TestSolution test = CreateChain();
            DocumentSelection selection = DocumentSelection.Files(new[] { "A.cs", "B.cs", "C.cs" }.Select(test.PathOf));

            await CreateCleaner(test).CleanAsync(selection, WithInternal);
            SweepSummary second = await CreateCleaner(test).CleanAsync(selection, WithInternal);

            second.ChangedFilesCount.Should().Be(0);
        }

        [Fact]
        public async Task GeneratedFile_IsNotTouched()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp,
                ("Form1.Designer.cs", "public class Generated { private void Unused() { } }"));

            await CreateCleaner(test).CleanAsync(DocumentSelection.Solution(), new SweepOptions { EnableUnusedCode = true, EnableRemoveUnusedMethods = true });

            (await TestSolution.TextOfAsync(test.Solution, test.IdOf("Form1.Designer.cs"))).Should().Contain("Unused");
        }

        [Fact]
        public async Task Cancelled_AppliesNothing()
        {
            using TestSolution test = CreateChain();
            Solution before = test.Solution;
            DocumentSelection selection = DocumentSelection.Files(new[] { "A.cs", "B.cs", "C.cs" }.Select(test.PathOf));
            using CancellationTokenSource cts = new CancellationTokenSource();
            IProgress<SweepProgress> cancelOnFirstReport = new SyncProgress(_ => cts.Cancel());

            SweepSummary summary = await CreateCleaner(test).CleanAsync(selection, WithInternal, cancelOnFirstReport, cts.Token);

            summary.IsCancelled.Should().BeTrue();
            summary.ChangedFilesCount.Should().Be(0);
            test.Solution.Should().BeSameAs(before);
        }

        /// <summary>IProgress that runs the callback right away (Progress&lt;T&gt; posts it to the thread pool).</summary>
        private sealed class SyncProgress : IProgress<SweepProgress>
        {
            private readonly Action<SweepProgress> _report;

            public SyncProgress(Action<SweepProgress> report) => _report = report;

            public void Report(SweepProgress value) => _report(value);
        }

        private sealed class TestWorkspaceAccessor : IWorkspaceAccessor
        {
            private readonly Workspace _workspace;

            public TestWorkspaceAccessor(Workspace workspace) => _workspace = workspace;

            public Solution? CurrentSolution => _workspace.CurrentSolution;

            public IReadOnlyList<DocumentId> GetOpenDocumentIds() => Array.Empty<DocumentId>();

            public Task<bool> TryApplyChangesAsync(Solution newSolution, CancellationToken cancellationToken = default)
                => Task.FromResult(_workspace.TryApplyChanges(newSolution));
        }
    }
}
