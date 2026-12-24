using FluentAssertions;
using Microsoft.CodeAnalysis;
using Xunit;
using static YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode.UnusedCodeTest;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode
{
    public class DeadCodeTests
    {
        [Fact]
        public async Task CSharp_RemovesStatementsAfterReturnThrowBreakAndContinue()
        {
            string result = await CleanAsync(@"
public class Sample
{
    private static void Log(string text) { }
    public int AfterReturn() { return 1; Log(""a""); }
    public void AfterThrow() { throw new System.Exception(); Log(""b""); }
    public void InLoops(int[] items)
    {
        foreach (int i in items) { if (i > 0) { continue; Log(""c""); } }
        while (true) { break; Log(""d""); }
    }
}", LanguageNames.CSharp, DeadCode);

            result.Should().Contain("return 1;").And.Contain("throw new").And.Contain("continue;").And.Contain("break;");
            foreach (string gone in new[] { "\"a\"", "\"b\"", "\"c\"", "\"d\"" })
            {
                result.Should().NotContain(gone);
            }
        }

        [Fact]
        public async Task VisualBasic_RemovesStatementsAfterReturnExitAndThrow()
        {
            string result = await CleanAsync(@"
Public Class Sample
    Private Shared Sub Log(text As String)
    End Sub

    Public Function AfterReturn() As Integer
        Return 1
        Log(""a"")
    End Function

    Public Sub AfterExit()
        Exit Sub
        Log(""b"")
    End Sub

    Public Sub AfterThrow()
        Throw New System.Exception()
        Log(""c"")
    End Sub
End Class", LanguageNames.VisualBasic, DeadCode);

            result.Should().Contain("Return 1").And.Contain("Exit Sub").And.Contain("Throw New");
            foreach (string gone in new[] { "\"a\"", "\"b\"", "\"c\"" })
            {
                result.Should().NotContain(gone);
            }
        }

        [Fact]
        public async Task CSharp_StopsAtALabel_AndKeepsLocalFunctionsAndUsedDeclarations()
        {
            string result = await CleanAsync(@"
public class Sample
{
    private static void Log(string text) { }
    public int Run()
    {
        goto Done;
        int v = 0;
        Log(""dead"");
        int Helper() => 2;
    Done:
        v = Helper();
        return v;
    }
}", LanguageNames.CSharp, DeadCode);

            result.Should().Contain("int v = 0;").And.Contain("int Helper()").And.Contain("Done:").And.Contain("return v;").And.NotContain("\"dead\"");
        }

        [Fact]
        public async Task CSharp_StatementWithYield_IsKept()
        {
            string result = await CleanAsync(@"
using System.Collections.Generic;
public class Sample
{
    public IEnumerable<int> Run() { throw new System.Exception(); yield return 1; }
}", LanguageNames.CSharp, DeadCode);

            result.Should().Contain("yield return 1;");
        }

        [Fact]
        public async Task CSharp_RemovesUnusedLocalFunction_KeepsUsedOne()
        {
            string result = await CleanAsync(@"
public class Sample
{
    public int Run()
    {
        int Used() => 1;
        int Unused() => 2;
        T Generic<T>(T x) => x;
        return Used() + Generic(1);
    }
}", LanguageNames.CSharp, DeadCode);

            result.Should().Contain("int Used()").And.Contain("Generic<T>").And.NotContain("Unused");
        }

        [Fact]
        public async Task CSharp_UnusedLabel_KeepsItsStatement()
        {
            string result = await CleanAsync(@"
public class Sample
{
    public int Run(int x)
    {
        // counts the item
        Unused:
            x++;
        Inline: x--;
        Used:
        if (x > 10) goto Used;
        return x;
    }
}", LanguageNames.CSharp, DeadCode);

            result.Should().NotContain("Unused:").And.NotContain("Inline:").And.Contain("Used:");
            result.Replace("\r\n", "\n").Should().Contain("        // counts the item\n            x++;").And.Contain("\n        x--;");
        }

        [Fact]
        public async Task VisualBasic_RemovesUnusedLabel_KeepsUsedOne_AndLabelsOfOnError()
        {
            string result = await CleanAsync(@"
Public Class Sample
    Public Function Run(x As Integer) As Integer
Unused:
        x += 1
Used:
        If x < 10 Then GoTo Used
        Return x
    End Function

    Private Shared Sub Log(text As String)
    End Sub

    Public Sub WithErrors()
        On Error GoTo Handler
        Log(""work"")
Kept:
        Exit Sub
Handler:
        Resume Next
    End Sub
End Class", LanguageNames.VisualBasic, DeadCode);

            result.Should().NotContain("Unused:").And.Contain("Used:").And.Contain("Kept:").And.Contain("Handler:");
        }

        [Fact]
        public async Task CSharp_DeadCodeFreesAMethod_InTheSameRun()
        {
            string result = await CleanAsync(@"
public class Sample
{
    public int Run() { return 1; Helper(); }
    private void Helper() { }
}", LanguageNames.CSharp, new YelcoBot.CodeSweep.Domain.Options.SweepOptions { EnableUnusedCode = true, EnableRemoveUnreachableCode = true, EnableRemoveUnusedLocalFunctions = true, EnableRemoveUnusedLabels = true, EnableRemoveUnusedMethods = true });

            result.Should().NotContain("Helper");
        }
    }
}
