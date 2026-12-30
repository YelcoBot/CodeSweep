using FluentAssertions;
using Microsoft.CodeAnalysis;
using Xunit;
using YelcoBot.CodeSweep.Domain.Options;
using YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode
{
    public class UnusedMethodsTests
    {
        private static readonly SweepOptions Default = new SweepOptions { EnableUnusedCode = true, EnableRemoveUnusedMethods = true };

        private static readonly SweepOptions WithInternal = new SweepOptions { EnableUnusedCode = true, EnableRemoveUnusedMethods = true, UnusedMethodsIncludeInternal = true };

        private static UnusedCodeRemover CreateRemover() => new UnusedCodeRemover(new MarkupIdentifierIndex(), new SolutionNameIndex());

        /// <summary>Runs the phase on the given files (all of them when none is given) and returns the resulting solution.</summary>
        private static async Task<UnusedCodeResult> RemoveAsync(TestSolution test, SweepOptions options, params string[] selected)
        {
            IEnumerable<Document> documents = test.Solution.Projects.SelectMany(p => p.Documents);
            List<DocumentId> ids = documents.Where(d => selected.Length == 0 || selected.Contains(d.Name)).Select(d => d.Id).ToList();
            return await CreateRemover().RemoveAsync(test.Solution, ids, options);
        }

        private static async Task<string> CleanAsync(string code, string language, SweepOptions? options = null, string? projectFolder = null)
        {
            using TestSolution test = new TestSolution();
            test.AddProject("TestProject", language, new[] { ("Test", code) }, projectFolder);
            UnusedCodeResult result = await RemoveAsync(test, options ?? Default);
            return await TestSolution.TextOfAsync(result.Solution, result.Solution.Projects.Single().Documents.Single().Id);
        }

        [Fact]
        public async Task CSharp_RemovesUnusedPrivateMethod_KeepsUsedOne()
        {
            string result = await CleanAsync(@"
public class Sample
{
    public void Run() { Used(); }
    private void Used() { }
    private void Unused() { }
}", LanguageNames.CSharp);

            result.Should().Contain("Used()").And.NotContain("Unused");
        }

        [Fact]
        public async Task VisualBasic_RemovesUnusedPrivateMethod_KeepsUsedOne()
        {
            string result = await CleanAsync(@"
Public Class Sample
    Public Sub Run()
        Used()
    End Sub

    Private Sub Used()
    End Sub

    Private Function Unused() As Integer
        Return 1
    End Function
End Class", LanguageNames.VisualBasic);

            result.Should().Contain("Sub Used()").And.NotContain("Unused");
        }

        [Fact]
        public async Task CSharp_RemovesChainOfUnusedMethods()
        {
            string result = await CleanAsync(@"
public class Sample
{
    private void First() { Second(); }
    private void Second() { Third(); }
    private void Third() { Third(); }
}", LanguageNames.CSharp);

            result.Should().NotContain("First").And.NotContain("Second").And.NotContain("Third");
        }

        [Fact]
        public async Task CSharp_RemovesChainLongerThanFiveMethods_InOneFile()
        {
            string result = await CleanAsync(@"
public class Sample
{
    public void Run() { }
    private void M1() { M2(); }
    private void M2() { M3(); }
    private void M3() { M4(); }
    private void M4() { M5(); }
    private void M5() { M6(); }
    private void M6() { M7(); }
    private void M7() { M8(); }
    private void M8() { }
}", LanguageNames.CSharp);

            result.Should().Contain("Run()");
            for (int i = 1; i <= 8; i++)
            {
                result.Should().NotContain("M" + i + "()");
            }
        }

        [Fact]
        public async Task CSharp_RemovesChainAcrossFiles_InOneRun()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp,
                ("A.cs", "public class A { internal static void First() { B.Second(); } }"),
                ("B.cs", "public class B { internal static void Second() { C.Third(); } }"),
                ("C.cs", "public class C { internal static void Third() { } public void Kept() { } }"));

            UnusedCodeResult result = await RemoveAsync(test, WithInternal);

            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("A.cs"))).Should().NotContain("First");
            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("B.cs"))).Should().NotContain("Second");
            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("C.cs"))).Should().NotContain("Third").And.Contain("Kept");
            result.RemovedMethods.Should().Be(3);
            result.Cycles.Should().Be(4);
        }

        [Fact]
        public async Task VisualBasic_RemovesChainAcrossFiles_InOneRun()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.VisualBasic,
                ("A.vb", "Public Class A\n    Friend Shared Sub First()\n        B.Second()\n    End Sub\nEnd Class"),
                ("B.vb", "Public Class B\n    Friend Shared Sub Second()\n        C.Third()\n    End Sub\nEnd Class"),
                ("C.vb", "Public Class C\n    Friend Shared Sub Third()\n    End Sub\n\n    Public Sub Kept()\n    End Sub\nEnd Class"));

            UnusedCodeResult result = await RemoveAsync(test, WithInternal);

            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("A.vb"))).Should().NotContain("First");
            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("B.vb"))).Should().NotContain("Second");
            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("C.vb"))).Should().NotContain("Third").And.Contain("Kept");
        }

        [Fact]
        public async Task CSharp_RemovesChainLongerThanFiveMethods_AcrossFiles()
        {
            (string, string)[] files = Enumerable.Range(1, 7)
                .Select(i => ($"F{i}.cs", $"public class F{i} {{ internal static void Step{i}() {{ {(i < 7 ? $"F{i + 1}.Step{i + 1}();" : "")} }} }}"))
                .ToArray();
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp, files);

            UnusedCodeResult result = await RemoveAsync(test, WithInternal);

            for (int i = 1; i <= 7; i++)
            {
                (await TestSolution.TextOfAsync(result.Solution, test.IdOf($"F{i}.cs"))).Should().NotContain("Step" + i);
            }
            result.RemovedMethods.Should().Be(7);
        }

        [Fact]
        public async Task CSharp_MethodFreedByTwoCallersInDifferentCycles_GoesInTheSameRun()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp,
                ("A.cs", "public class A { internal static void X() { Shared.Bar(); } }"),
                ("D.cs", "public class D { internal static void Start() { Mid(); } internal static void Mid() { Y(); } internal static void Y() { Shared.Bar(); } }"),
                ("Shared.cs", "public class Shared { internal static void Bar() { } }"));

            UnusedCodeResult result = await RemoveAsync(test, WithInternal);

            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("Shared.cs"))).Should().NotContain("Bar");
            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("D.cs"))).Should().NotContain("Start").And.NotContain("Mid").And.NotContain("void Y");
        }

        [Fact]
        public async Task CSharp_PartialClassInSeveralFiles()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp,
                ("Part1.cs", "public partial class P { private void Helper() { } private void Used() { } }"),
                ("Part2.cs", "public partial class P { private void Caller() { Helper(); } public void Run() { Used(); } }"));

            UnusedCodeResult result = await RemoveAsync(test, Default);

            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("Part1.cs"))).Should().NotContain("Helper").And.Contain("Used()");
            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("Part2.cs"))).Should().NotContain("Caller").And.Contain("Run()");
        }

        [Fact]
        public async Task VisualBasic_PartialClassInSeveralFiles()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.VisualBasic,
                ("Part1.vb", "Partial Public Class P\n    Private Sub Helper()\n    End Sub\nEnd Class"),
                ("Part2.vb", "Partial Public Class P\n    Private Sub Caller()\n        Helper()\n    End Sub\nEnd Class"));

            UnusedCodeResult result = await RemoveAsync(test, Default);

            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("Part1.vb"))).Should().NotContain("Helper");
            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("Part2.vb"))).Should().NotContain("Caller");
        }

        [Fact]
        public async Task CSharp_MethodUsedFromNotSelectedFile_IsKept_AndThatFileIsNotChanged()
        {
            string callerCode = "public class Caller { public void Run() { A.Target(); } internal static void Orphan() { A.Other(); } }";
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp,
                ("A.cs", "public class A { internal static void Target() { } internal static void Other() { } internal static void Unused() { } }"),
                ("Caller.cs", callerCode));

            UnusedCodeResult result = await RemoveAsync(test, WithInternal, "A.cs");

            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("A.cs"))).Should().Contain("Target").And.Contain("Other").And.NotContain("Unused");
            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("Caller.cs"))).Should().Be(callerCode);
        }

        [Fact]
        public async Task VisualBasic_MethodUsedFromNotSelectedFile_IsKept()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.VisualBasic,
                ("A.vb", "Public Class A\n    Friend Shared Sub Target()\n    End Sub\n\n    Friend Shared Sub Unused()\n    End Sub\nEnd Class"),
                ("Caller.vb", "Public Class Caller\n    Public Sub Run()\n        A.Target()\n    End Sub\nEnd Class"));

            UnusedCodeResult result = await RemoveAsync(test, WithInternal, "A.vb");

            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("A.vb"))).Should().Contain("Target").And.NotContain("Unused");
        }

        [Fact]
        public async Task CSharp_ProtectionsApplyInEveryCycle()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp,
                ("A.cs", @"
using System;
public class MarkerAttribute : Attribute { }
public class A
{
    private void Start() { Save_Click(null, EventArgs.Empty); Marked(); Plain(); }
    private void Save_Click(object sender, EventArgs e) { }
    [Marker] private void Marked() { }
    private void Plain() { }
}"));

            UnusedCodeResult result = await RemoveAsync(test, Default);
            string text = await TestSolution.TextOfAsync(result.Solution, test.IdOf("A.cs"));

            text.Should().NotContain("Start").And.NotContain("Plain").And.Contain("Save_Click").And.Contain("void Marked");
        }

        [Fact]
        public async Task CSharp_FileWithCompileErrors_KeepsItsMethods()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp,
                ("Broken.cs", "public class Broken { private void Unused() { } public void Run() { Missing(); } }"),
                ("Fine.cs", "public class Fine { private void Unused() { } }"));

            UnusedCodeResult result = await RemoveAsync(test, Default);

            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("Broken.cs"))).Should().Contain("Unused");
            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("Fine.cs"))).Should().NotContain("Unused");
        }

        [Fact]
        public async Task CSharp_LinkedFile_LosesMethodOnlyWhenNoProjectUsesIt()
        {
            string shared = "public class Shared { internal void UsedInB() { } internal void UsedNowhere() { } }";
            using TestSolution test = new TestSolution();
            ProjectId a = test.AddProject("A", LanguageNames.CSharp, new[] { ("Shared.cs", shared) });
            ProjectId b = test.AddProject("B", LanguageNames.CSharp, new[] { ("Shared.cs", shared), ("Caller.cs", "public class Caller { public void Run() { new Shared().UsedInB(); } }") });

            Document sharedA = test.Solution.GetProject(a)!.Documents.Single();
            Document sharedB = test.Solution.GetProject(b)!.Documents.Single(d => d.Name == "Shared.cs");
            UnusedCodeResult result = await CreateRemover().RemoveAsync(test.Solution, new[] { sharedA.Id }, WithInternal);

            foreach (DocumentId id in new[] { sharedA.Id, sharedB.Id })
            {
                (await TestSolution.TextOfAsync(result.Solution, id)).Should().Contain("UsedInB").And.NotContain("UsedNowhere");
            }
        }

        [Fact]
        public async Task SecondRun_RemovesNothingMore()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp,
                ("A.cs", "public class A { internal static void First() { B.Second(); } public void Run() { } }"),
                ("B.cs", "public class B { internal static void Second() { } }"));

            UnusedCodeResult first = await RemoveAsync(test, WithInternal);
            UnusedCodeResult second = await CreateRemover().RemoveAsync(first.Solution, first.Solution.Projects.SelectMany(p => p.DocumentIds).ToList(), WithInternal);

            first.RemovedMethods.Should().Be(2);
            second.RemovedMethods.Should().Be(0);
            second.Cycles.Should().Be(1);
        }

        [Fact]
        public async Task Cancelled_Throws()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp, ("A.cs", "public class A { private void Unused() { } }"));
            using CancellationTokenSource cts = new CancellationTokenSource();
            cts.Cancel();

            Func<Task> act = () => CreateRemover().RemoveAsync(test.Solution, new[] { test.IdOf("A.cs") }, Default, cancellationToken: cts.Token);

            await act.Should().ThrowAsync<OperationCanceledException>();
        }

        [Fact]
        public async Task CSharp_PublicMethod_KeptByDefault_RemovedWhenEnabled()
        {
            string code = @"
public class Sample
{
    public void Unused() { }
}";

            (await CleanAsync(code, LanguageNames.CSharp)).Should().Contain("Unused");

            SweepOptions options = new SweepOptions { EnableUnusedCode = true, EnableRemoveUnusedMethods = true, UnusedMethodsIncludePublic = true };
            (await CleanAsync(code, LanguageNames.CSharp, options)).Should().NotContain("Unused");
        }

        [Fact]
        public async Task CSharp_PublicMethodOfPrivateNestedClass_CountsAsPrivate()
        {
            string result = await CleanAsync(@"
public class Outer
{
    private class Inner
    {
        public void Unused() { }
    }
}", LanguageNames.CSharp);

            result.Should().NotContain("Unused");
        }

        [Fact]
        public async Task CSharp_KeepsFixedExclusions()
        {
            string result = await CleanAsync(@"
using System;
using System.Collections;
public interface IWork { void Work(); }
public abstract class Base { protected abstract void Hook(); protected virtual void Virt() { } }
public sealed class Sample : Base, IWork, IDisposable
{
    public void Work() { }
    protected override void Hook() { }
    void IDisposable.Dispose() { }
    private static void Main() { }
    private IEnumerator GetEnumerator() { return null; }
}", LanguageNames.CSharp, new SweepOptions { EnableUnusedCode = true, EnableRemoveUnusedMethods = true, UnusedMethodsIncludePublic = true, UnusedMethodsIncludeProtected = true });

            result.Should().Contain("Dispose()").And.Contain("Main()").And.Contain("GetEnumerator()");
            result.Should().NotContain("Work()").And.NotContain("Hook()").And.NotContain("Virt()");
        }

        [Fact]
        public async Task CSharp_KeepsEventHandler_UnlessProtectionIsOff()
        {
            string code = @"
using System;
public class Sample
{
    private void Save_Click(object sender, EventArgs e) { }
}";

            (await CleanAsync(code, LanguageNames.CSharp)).Should().Contain("Save_Click");

            SweepOptions options = new SweepOptions { EnableUnusedCode = true, EnableRemoveUnusedMethods = true, UnusedMethodsProtectEventHandlers = false };
            (await CleanAsync(code, LanguageNames.CSharp, options)).Should().NotContain("Save_Click");
        }

        [Fact]
        public async Task VisualBasic_KeepsMethodWithHandlesClause()
        {
            string result = await CleanAsync(@"
Public Class Source
    Public Event Done As System.Action
End Class

Public Class Sample
    Private WithEvents _source As New Source()

    Private Sub OnDone() Handles _source.Done
    End Sub
End Class", LanguageNames.VisualBasic);

            result.Should().Contain("OnDone");
        }

        [Fact]
        public async Task CSharp_KeepsAttributedMethod_ButNotInformativeAttributes()
        {
            string result = await CleanAsync(@"
using System;
public class MarkerAttribute : Attribute { }
public class Sample
{
    [Marker] private void Marked() { }
    [Obsolete] private void Old() { }
}", LanguageNames.CSharp);

            result.Should().Contain("Marked").And.NotContain("void Old");
        }

        [Fact]
        public async Task CSharp_KeepsMethodNamedInStringOrInactiveCode()
        {
            string result = await CleanAsync(@"
public class Sample
{
    public object Run() { return GetType().GetMethod(""ByReflection""); }
    private void ByReflection() { }
    private void ByDebug() { }
#if NEVER_DEFINED
    private void Trace() { ByDebug(); }
#endif
}", LanguageNames.CSharp);

            result.Should().Contain("void ByReflection").And.Contain("void ByDebug");
        }

        [Fact]
        public async Task CSharp_KeepsNamingConventions()
        {
            string result = await CleanAsync(@"
using System;
public class Sample
{
    public int Size { get; set; }
    private bool ShouldSerializeSize() { return true; }
    private void ResetSize() { }
    private void ResetOther() { }
    protected void Page_Load() { }
}", LanguageNames.CSharp, new SweepOptions { EnableUnusedCode = true, EnableRemoveUnusedMethods = true, UnusedMethodsIncludeProtected = true });

            result.Should().Contain("ShouldSerializeSize").And.Contain("ResetSize").And.Contain("Page_Load").And.NotContain("ResetOther");
        }

        [Fact]
        public async Task CSharp_KeepsMethodReferencedFromMarkup()
        {
            string folder = Path.Combine(Path.GetTempPath(), "CodeSweepTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                File.WriteAllText(Path.Combine(folder, "MainWindow.xaml"), "<Window><Button Click=\"FromXaml\" /></Window>");

                string result = await CleanAsync(@"
public class Sample
{
    private void FromXaml() { }
    private void NotInMarkup() { }
}", LanguageNames.CSharp, projectFolder: folder);

                result.Should().Contain("FromXaml").And.NotContain("NotInMarkup");
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }
}
