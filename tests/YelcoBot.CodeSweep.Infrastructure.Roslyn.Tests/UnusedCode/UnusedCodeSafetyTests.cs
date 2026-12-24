using FluentAssertions;
using Microsoft.CodeAnalysis;
using Xunit;
using YelcoBot.CodeSweep.Domain.Options;
using YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode;
using CSSyntax = Microsoft.CodeAnalysis.CSharp.Syntax;
using static YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode.UnusedCodeTest;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode
{
    public class UnusedCodeSafetyTests
    {
        [Fact]
        public async Task MixedChainAcrossFiles_ClassThenMethodThenField_GoesInOneRun()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp,
                ("A.cs", "internal class A { public void Run() { B.Work(); } }"),
                ("B.cs", "public class B { internal static void Work() { C.Count = 1; } public void Kept() { } }"),
                ("C.cs", "public class C { internal static int Count; public void Kept() { } }"));
            SweepOptions options = new SweepOptions { EnableUnusedCode = true, EnableRemoveUnusedMethods = true, EnableRemoveUnusedMembers = true, EnableRemoveUnusedTypes = true, UnusedMethodsIncludeInternal = true };

            UnusedCodeResult result = await RemoveAsync(test, options);

            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("A.cs"))).Should().NotContain("class A");
            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("B.cs"))).Should().NotContain("Work").And.Contain("Kept");
            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("C.cs"))).Should().NotContain("Count").And.Contain("Kept");
            result.RemovedTypes.Should().Be(1);
            result.RemovedMethods.Should().Be(1);
            result.RemovedMembers.Should().Be(1);
            result.Cycles.Should().Be(4);
            (await ErrorsAsync(result.Solution)).Should().BeEmpty();
        }

        [Fact]
        public async Task VisualBasic_MixedChainAcrossFiles_GoesInOneRun()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.VisualBasic,
                ("A.vb", "Friend Class A" + Environment.NewLine + "    Public Sub Run()" + Environment.NewLine + "        B.Work()" + Environment.NewLine + "    End Sub" + Environment.NewLine + "End Class"),
                ("B.vb", "Public Class B" + Environment.NewLine + "    Friend Shared Sub Work()" + Environment.NewLine + "        C.Count = 1" + Environment.NewLine + "    End Sub" + Environment.NewLine + "End Class"),
                ("C.vb", "Public Class C" + Environment.NewLine + "    Friend Shared Count As Integer" + Environment.NewLine + "    Public Sub Kept()" + Environment.NewLine + "    End Sub" + Environment.NewLine + "End Class"));
            SweepOptions options = new SweepOptions { EnableUnusedCode = true, EnableRemoveUnusedMethods = true, EnableRemoveUnusedMembers = true, EnableRemoveUnusedTypes = true, UnusedMethodsIncludeInternal = true };

            UnusedCodeResult result = await RemoveAsync(test, options);

            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("A.vb"))).Should().NotContain("Class A");
            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("B.vb"))).Should().NotContain("Work");
            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("C.vb"))).Should().NotContain("Count").And.Contain("Kept");
            (await ErrorsAsync(result.Solution)).Should().BeEmpty();
        }

        [Fact]
        public async Task RemovalThatBreaksTheBuild_IsUndone_AndTheRestIsApplied()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp,
                ("A.cs", "public class A { public void Run() { Used(); } private void Used() { } private void Unused() { } }"));
            UnusedCodeRemover remover = new UnusedCodeRemover(new MarkupIdentifierIndex(), new SolutionNameIndex(), new IUnusedCodeFinder[] { new BreakingFinder("Used"), new UnusedMethodFinder() });

            UnusedCodeResult result = await remover.RemoveAsync(test.Solution, new[] { test.IdOf("A.cs") }, new SweepOptions { EnableUnusedCode = true, EnableRemoveUnusedMethods = true });
            string text = await TestSolution.TextOfAsync(result.Solution, test.IdOf("A.cs"));

            text.Should().Contain("private void Used()").And.NotContain("Unused");
            result.UndoneRemovals.Should().Be(1);
            result.DiscardedCycles.Should().Be(0);
            (await ErrorsAsync(result.Solution)).Should().BeEmpty();
        }

        [Fact]
        public async Task ErrorThatCannotBeTraced_DiscardsTheWholeCycle_AndAppliesNothing()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp,
                ("A.cs", "public class A { public static void Used() { } private void Unused() { } }"),
                ("Caller.cs", "public class Caller { public void Run() { A.Used(); } }"));
            UnusedCodeRemover remover = new UnusedCodeRemover(new MarkupIdentifierIndex(), new SolutionNameIndex(), new IUnusedCodeFinder[] { new BreakingFinder("Used", reportName: false), new UnusedMethodFinder() });

            UnusedCodeResult result = await remover.RemoveAsync(test.Solution, new[] { test.IdOf("A.cs") }, new SweepOptions { EnableUnusedCode = true, EnableRemoveUnusedMethods = true });

            result.DiscardedCycles.Should().Be(1);
            result.Solution.Should().BeSameAs(test.Solution);
            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("A.cs"))).Should().Contain("Unused");
        }

        [Fact]
        public async Task CSharp_RegionsDirectivesCommentsAndIndentation_StayRight()
        {
            string code = @"public class Sample
{
    #region Fields
    private int _unused;
    #endregion

    /// <summary>Kept and documented.</summary>
    public int Run()
    {
        return 1;
        Log();
    }

#if DEBUG
    private void OnlyInDebug() { }
#endif

    // Helper comment
    private void Log() { }
}";

            string result = (await CleanAsync(code, LanguageNames.CSharp, EverythingButTypes())).Replace("\r\n", "\n");

            result.Should().Be(@"public class Sample
{
    #region Fields
    #endregion

    /// <summary>Kept and documented.</summary>
    public int Run()
    {
        return 1;
    }

#if DEBUG
    private void OnlyInDebug() { }
#endif
}".Replace("\r\n", "\n"));
        }

        [Fact]
        public async Task CSharp_CodeInsideActiveIf_IsKept_ButNeighboursGo()
        {
            string code = @"public class Sample
{
    public int Run() { return 1; }

#if !NEVER
    private int _onlyHere;
    private void OnlyInThisBuild() { }
#endif

    private void Unused() { }
}";

            string result = (await CleanAsync(code, LanguageNames.CSharp, EverythingButTypes())).Replace("\r\n", "\n");

            result.Should().Be(@"public class Sample
{
    public int Run() { return 1; }

#if !NEVER
    private int _onlyHere;
    private void OnlyInThisBuild() { }
#endif
}".Replace("\r\n", "\n"));
        }

        [Fact]
        public async Task VisualBasic_CodeInsideActiveIf_IsKept()
        {
            string code = @"Public Class Sample
    Public Function Run() As Integer
        Return 1
    End Function

#If Not NEVER Then
    Private Sub OnlyInThisBuild()
    End Sub
#End If

    Private Sub Unused()
    End Sub
End Class";

            string result = (await CleanAsync(code, LanguageNames.VisualBasic, EverythingButTypes())).Replace("\r\n", "\n");

            result.Should().Contain("Private Sub OnlyInThisBuild()").And.Contain("#End If").And.NotContain("Unused");
        }

        [Fact]
        public async Task VisualBasic_RegionsAndIndentation_StayRight()
        {
            string code = @"Public Class Sample
#Region ""Fields""
    Private _unused As Integer
#End Region

    ' Kept and documented
    Public Function Run() As Integer
        Return 1
    End Function
End Class";

            string result = (await CleanAsync(code, LanguageNames.VisualBasic, EverythingButTypes())).Replace("\r\n", "\n");

            result.Should().Be(@"Public Class Sample
#Region ""Fields""
#End Region

    ' Kept and documented
    Public Function Run() As Integer
        Return 1
    End Function
End Class".Replace("\r\n", "\n"));
        }

        [Fact]
        public async Task NewOptionsOff_OnlyMethodsGo_AsBefore()
        {
            string code = @"
public class Sample
{
    private int _unusedField;
    private class UnusedType { }
    public int Run() { return 1; Dead(); }
    private void Dead() { }
    private void Unused() { }
}";

            string result = await CleanAsync(code, LanguageNames.CSharp, new SweepOptions { EnableUnusedCode = true, EnableRemoveUnusedMethods = true });

            result.Should().Contain("_unusedField").And.Contain("UnusedType").And.Contain("Dead();").And.Contain("void Dead()").And.NotContain("Unused()");
        }

        [Fact]
        public async Task EverythingOff_ReturnsTheSameSolution()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp, ("A.cs", "public class A { private int _x; private void M() { } }"));

            UnusedCodeResult result = await RemoveAsync(test, new SweepOptions());

            result.Solution.Should().BeSameAs(test.Solution);
            result.Cycles.Should().Be(0);
        }

        [Fact]
        public async Task SecondRun_WithEverythingOn_ChangesNothing()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp,
                ("A.cs", "internal class A { private int _x; public void Run() { return; Helper(); } private void Helper() { } }"),
                ("B.cs", "public class B { private int _used; public int Get() => _used; private int _gone; }"));

            UnusedCodeResult first = await RemoveAsync(test, Everything());
            UnusedCodeResult second = await CreateRemover().RemoveAsync(first.Solution, first.Solution.Projects.SelectMany(p => p.DocumentIds).ToList(), Everything());

            (first.RemovedTypes + first.RemovedMembers + first.RemovedMethods + first.RemovedDeadCode).Should().BeGreaterThan(0);
            second.Solution.Should().BeSameAs(first.Solution);
            second.Cycles.Should().Be(1);
        }

        [Fact]
        public async Task FileWithCompileErrors_KeepsMembersTypesAndDeadCode()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp,
                ("Broken.cs", "public class Broken { private int _x; private class Nested { } public void Run() { return; Missing(); } }"));

            UnusedCodeResult result = await RemoveAsync(test, Everything());

            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("Broken.cs"))).Should().Contain("_x").And.Contain("Nested").And.Contain("Missing();");
        }

        [Fact]
        public async Task LinkedFile_LosesAMemberOnlyWhenNoProjectUsesIt()
        {
            string shared = "public class Shared { internal int UsedInB; internal int UsedNowhere; public void Touch() { } }";
            using TestSolution test = new TestSolution();
            ProjectId a = test.AddProject("A", LanguageNames.CSharp, new[] { ("Shared.cs", shared) });
            ProjectId b = test.AddProject("B", LanguageNames.CSharp, new[] { ("Shared.cs", shared), ("Caller.cs", "public class Caller { public int Run() => new Shared().UsedInB; }") });
            Document sharedA = test.Solution.GetProject(a)!.Documents.Single();

            UnusedCodeResult result = await CreateRemover().RemoveAsync(test.Solution, new[] { sharedA.Id }, new SweepOptions { EnableUnusedCode = true, EnableRemoveUnusedMembers = true, UnusedMethodsIncludeInternal = true });

            (await TestSolution.TextOfAsync(result.Solution, sharedA.Id)).Should().Contain("UsedInB").And.NotContain("UsedNowhere");
        }

        [Fact]
        public async Task Cancelled_Throws()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp, ("A.cs", "public class A { private int _x; }"));
            using CancellationTokenSource cts = new CancellationTokenSource();
            cts.Cancel();

            Func<Task> act = () => CreateRemover().RemoveAsync(test.Solution, new[] { test.IdOf("A.cs") }, Everything(), cancellationToken: cts.Token);

            await act.Should().ThrowAsync<OperationCanceledException>();
        }

        /// <summary>Dead code, methods and members with the default (private) levels: the sample class and its public methods stay.</summary>
        private static SweepOptions EverythingButTypes()
        {
            return new SweepOptions { EnableUnusedCode = true, EnableRemoveUnreachableCode = true, EnableRemoveUnusedLocalFunctions = true, EnableRemoveUnusedLabels = true, EnableRemoveUnusedMethods = true, EnableRemoveUnusedMembers = true };
        }

        /// <summary>A wrong finder: proposes removing a method that is used, so the compile check has something to catch.</summary>
        private sealed class BreakingFinder : IUnusedCodeFinder
        {
            private readonly string _methodName;
            private readonly bool _reportName;

            public BreakingFinder(string methodName, bool reportName = true)
            {
                _methodName = methodName;
                _reportName = reportName;
            }

            public bool IsEnabled(SweepOptions options) => true;

            public Task<IReadOnlyList<Removal>> FindAsync(Document document, SemanticModel model, SyntaxNode root, CycleContext context, CancellationToken cancellationToken)
            {
                List<Removal> removals = root.DescendantNodes()
                    .OfType<CSSyntax.MethodDeclarationSyntax>()
                    .Where(m => m.Identifier.ValueText == _methodName)
                    .Select(m => new Removal("bad|" + _methodName, RemovalKind.Method, m, _reportName ? new[] { _methodName } : Array.Empty<string>()))
                    .Where(r => !context.BlockedKeys.Contains(r.Key))
                    .ToList();
                return Task.FromResult<IReadOnlyList<Removal>>(removals);
            }
        }
    }
}
