using FluentAssertions;
using Microsoft.CodeAnalysis;
using Xunit;
using YelcoBot.CodeSweep.Domain.Options;
using YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode;
using static YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode.UnusedCodeTest;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode
{
    public class UnusedTypesTests
    {
        [Fact]
        public async Task CSharp_RemovesEveryUnusedKind_KeepsUsedOnes()
        {
            string result = await CleanAsync(@"
public class Host
{
    private class UnusedClass { }
    private struct UnusedStruct { }
    private record UnusedRecord(int X);
    private interface IUnused { }
    private enum UnusedEnum { A }
    private delegate void UnusedDelegate();
    private class UsedClass { }
    private enum UsedEnum { A }
    public object Run() => new UsedClass() is object ? UsedEnum.A : null;
}", LanguageNames.CSharp, Types);

            result.Should().Contain("class UsedClass").And.Contain("enum UsedEnum");
            foreach (string gone in new[] { "UnusedClass", "UnusedStruct", "UnusedRecord", "IUnused", "UnusedEnum", "UnusedDelegate" })
            {
                result.Should().NotContain(gone);
            }
        }

        [Fact]
        public async Task VisualBasic_RemovesEveryUnusedKind_KeepsUsedOnes()
        {
            string result = await CleanAsync(@"
Public Class Host
    Private Class UnusedClass
    End Class

    Private Structure UnusedStructure
        Public X As Integer
    End Structure

    Private Interface IUnused
    End Interface

    Private Enum UnusedEnum
        A
    End Enum

    Private Delegate Sub UnusedDelegate()

    Private Class UsedClass
    End Class

    Public Function Run() As Object
        Return New UsedClass()
    End Function
End Class

Friend Module UnusedModule
    Sub Helper()
    End Sub
End Module", LanguageNames.VisualBasic, TypesWithInternal);

            result.Should().Contain("Class UsedClass");
            foreach (string gone in new[] { "UnusedClass", "UnusedStructure", "IUnused", "UnusedEnum", "UnusedDelegate", "UnusedModule" })
            {
                result.Should().NotContain(gone);
            }
        }

        [Fact]
        public async Task CSharp_ReferencesInsideTheTypeItself_DoNotCount()
        {
            string result = await CleanAsync(@"
internal class Node
{
    private Node _next;
    public static Node Create() => new Node();
    public Node Next => _next;
}
public class Keep { }", LanguageNames.CSharp, TypesWithInternal);

            result.Should().NotContain("Node").And.Contain("class Keep");
        }

        [Fact]
        public async Task CSharp_MemberUsedFromOutside_KeepsTheType()
        {
            string result = await CleanAsync(@"
using static Helpers;
internal static class Extensions { public static int Twice(this int x) => x * 2; }
internal static class Helpers { public static int Three() => 3; }
internal static class Lonely { public static int Four() => 4; }
public class Caller { public int Run() => 5.Twice() + Three(); }", LanguageNames.CSharp, TypesWithInternal);

            result.Should().Contain("class Extensions").And.Contain("class Helpers").And.NotContain("Lonely");
        }

        [Fact]
        public async Task VisualBasic_ModuleMemberUsedWithoutTheModuleName_KeepsTheModule()
        {
            string result = await CleanAsync(@"
Friend Module Tools
    Function Three() As Integer
        Return 3
    End Function
End Module

Friend Module Lonely
    Function Four() As Integer
        Return 4
    End Function
End Module

Public Class Caller
    Public Function Run() As Integer
        Return Three()
    End Function
End Class", LanguageNames.VisualBasic, TypesWithInternal);

            result.Should().Contain("Module Tools").And.NotContain("Lonely");
        }

        [Fact]
        public async Task CSharp_Cref_CountsAsUse()
        {
            string result = await CleanAsync(@"
/// <summary>Built by <see cref=""Factory""/>.</summary>
public class Product { }
internal class Factory { }
internal class Unrelated { }", LanguageNames.CSharp, TypesWithInternal);

            result.Should().Contain("class Factory").And.NotContain("Unrelated");
        }

        [Fact]
        public async Task CSharp_FixedProtections_KeepTypes()
        {
            string result = await CleanAsync(@"
using System;
public class TestAttribute : Attribute { }
internal class Program { static void Main() { } }
internal class HomeController { }
internal class ChatHub { }
internal class Startup { }
internal class Tests { [Test] public void Works() { } }
[Serializable] internal class Tagged { }
internal class NamedInString { }
internal class NamedInDisabledCode { }
internal class Plain { }
public class Uses
{
    public string Run()
    {
#if NEVER
        new NamedInDisabledCode();
#endif
        return ""NamedInString"";
    }
}", LanguageNames.CSharp, TypesWithInternal);

            foreach (string kept in new[] { "class Program", "class HomeController", "class ChatHub", "class Startup", "class Tests", "class Tagged", "class NamedInString", "class NamedInDisabledCode" })
            {
                result.Should().Contain(kept);
            }

            result.Should().NotContain("class Plain");
        }

        [Fact]
        public async Task CSharp_TypeNamedInMarkupOrConfig_IsKept()
        {
            string folder = Path.Combine(Path.GetTempPath(), "CodeSweepTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                File.WriteAllText(Path.Combine(folder, "Default.aspx"), "<%@ Page Inherits=\"App.DefaultPage\" %>");
                File.WriteAllText(Path.Combine(folder, "web.config"), "<add type=\"App.LoggingModule, App\" />");

                string result = await CleanAsync(@"
namespace App
{
    internal class DefaultPage { }
    internal class LoggingModule { }
    internal class Plain { }
}", LanguageNames.CSharp, TypesWithInternal, folder);

                result.Should().Contain("class DefaultPage").And.Contain("class LoggingModule").And.NotContain("class Plain");
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        [Fact]
        public async Task CSharp_InheritingTypes_KeptByDefault_RemovedWhenProtectionIsOff()
        {
            string code = @"
using System;
internal class Disposable : IDisposable { public void Dispose() { } }
internal class Derived : Exception { }
internal class Plain { }";

            string kept = await CleanAsync(code, LanguageNames.CSharp, TypesWithInternal);
            string removed = await CleanAsync(code, LanguageNames.CSharp, new SweepOptions { EnableUnusedCode = true, EnableRemoveUnusedTypes = true, UnusedMethodsIncludeInternal = true, UnusedMethodsProtectInheritingTypes = false });

            kept.Should().Contain("class Disposable").And.Contain("class Derived").And.NotContain("Plain");
            removed.Should().NotContain("Disposable").And.NotContain("Derived");
        }

        [Fact]
        public async Task VisualBasic_InheritingTypes_KeptByDefault()
        {
            string result = await CleanAsync(@"
Friend Class Derived
    Inherits System.Exception
End Class

Friend Class Plain
End Class", LanguageNames.VisualBasic, TypesWithInternal);

            result.Should().Contain("Class Derived").And.NotContain("Plain");
        }

        [Fact]
        public async Task CSharp_PartialType_RemovedOnlyWhenEveryPartIsSelected()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp,
                ("A1.cs", "internal partial class A { }"),
                ("A2.cs", "internal partial class A { private int _x; }"),
                ("Keep.cs", "public class Keep { }"));

            UnusedCodeResult partial = await RemoveAsync(test, TypesWithInternal, "A1.cs", "Keep.cs");
            UnusedCodeResult all = await RemoveAsync(test, TypesWithInternal);

            (await TestSolution.TextOfAsync(partial.Solution, test.IdOf("A1.cs"))).Should().Contain("partial class A");
            (await TestSolution.TextOfAsync(all.Solution, test.IdOf("A1.cs"))).Should().NotContain("class A");
            (await TestSolution.TextOfAsync(all.Solution, test.IdOf("A2.cs"))).Should().NotContain("class A");
            all.RemovedTypes.Should().Be(1);
        }

        [Fact]
        public async Task VisualBasic_PartialType_RemovedOnlyWhenEveryPartIsSelected()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.VisualBasic,
                ("A1.vb", "Partial Friend Class A" + Environment.NewLine + "End Class"),
                ("A2.vb", "Partial Friend Class A" + Environment.NewLine + "End Class"));

            UnusedCodeResult partial = await RemoveAsync(test, TypesWithInternal, "A1.vb");
            UnusedCodeResult all = await RemoveAsync(test, TypesWithInternal);

            (await TestSolution.TextOfAsync(partial.Solution, test.IdOf("A1.vb"))).Should().Contain("Class A");
            (await TestSolution.TextOfAsync(all.Solution, test.IdOf("A1.vb"))).Should().NotContain("Class A");
            (await TestSolution.TextOfAsync(all.Solution, test.IdOf("A2.vb"))).Should().NotContain("Class A");
        }

        [Fact]
        public async Task CSharp_OnlyTypeOfAnImportedNamespace_IsKeptWhileAFileNotSelectedImportsIt()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp,
                ("Lonely.cs", "namespace Lonely { internal class Only { } }"),
                ("Shared.cs", "namespace Shared { internal class First { } internal class Second { } }"),
                ("User.cs", "using Lonely;" + Environment.NewLine + "public class User { }"));

            UnusedCodeResult kept = await RemoveAsync(test, TypesWithInternal, "Lonely.cs", "Shared.cs");
            UnusedCodeResult released = await RemoveAsync(test, TypesWithInternal);

            (await TestSolution.TextOfAsync(kept.Solution, test.IdOf("Lonely.cs"))).Should().Contain("class Only");
            (await TestSolution.TextOfAsync(kept.Solution, test.IdOf("Shared.cs"))).Should().NotContain("First").And.NotContain("Second");
            (await TestSolution.TextOfAsync(released.Solution, test.IdOf("Lonely.cs"))).Should().NotContain("class Only");
            (await TestSolution.TextOfAsync(released.Solution, test.IdOf("User.cs"))).Should().NotContain("using Lonely").And.Contain("class User");
            (await ErrorsAsync(released.Solution)).Should().BeEmpty();
        }

        [Fact]
        public async Task CSharp_FileLeftWithoutTypes_IsReported_AndNotDeleted()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp,
                ("Empty.cs", "namespace App" + Environment.NewLine + "{" + Environment.NewLine + "    internal class Gone { }" + Environment.NewLine + "}"),
                ("Keep.cs", "public class Keep { }"));

            UnusedCodeResult result = await RemoveAsync(test, TypesWithInternal);

            result.FilesWithoutTypes.Should().ContainSingle().Which.Should().Be(test.PathOf("Empty.cs"));
            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("Empty.cs"))).Should().NotContain("namespace App", "empty namespaces are removed by default");
            result.EmptyFiles.Should().BeEmpty("a file of a project without path is never offered for deletion");
        }

        [Fact]
        public async Task CSharp_FileLeftWithoutTypes_KeepsItsNamespace_WhenEmptyNamespacesAreOff()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp,
                ("Empty.cs", "namespace App" + Environment.NewLine + "{" + Environment.NewLine + "    internal class Gone { }" + Environment.NewLine + "}"),
                ("Keep.cs", "public class Keep { }"));
            SweepOptions options = new SweepOptions { EnableUnusedCode = true, EnableRemoveUnusedTypes = true, UnusedMethodsIncludeInternal = true, EnableRemoveEmptyNamespaces = false, EnableDeleteEmptyFiles = false };

            UnusedCodeResult result = await RemoveAsync(test, options);

            result.FilesWithoutTypes.Should().ContainSingle().Which.Should().Be(test.PathOf("Empty.cs"));
            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("Empty.cs"))).Should().Contain("namespace App");
        }

        [Fact]
        public async Task CSharp_TopLevelTypes_KeptByDefault()
        {
            string result = await CleanAsync(@"
internal class InternalType { }
public class Host { private class Nested { } }", LanguageNames.CSharp, Types);

            result.Should().Contain("class InternalType").And.NotContain("Nested");
        }
    }
}
