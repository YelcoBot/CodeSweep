using FluentAssertions;
using Microsoft.CodeAnalysis;
using Xunit;
using YelcoBot.CodeSweep.Domain.Options;
using static YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode.UnusedCodeTest;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode
{
    /// <summary>The markup, framework, attribute and string protections apply to types only while their option is on.</summary>
    public class TypeProtectionsTests
    {
        private const string VbAttribute = @"
Imports System

Public Class ColumnAttribute
    Inherits Attribute

    Public Sub New(name As String)
    End Sub
End Class
";

        private const string VbClienteBothAttributes = VbAttribute + @"
<Column(""clientes"")>
Friend Class Cliente
    <Column(""id"")>
    Public Property Id As Integer

    <Column(""nombre"")>
    Public Property Nombre As String

    Public Sub New()
    End Sub

    Public Sub New(id As Integer)
        Me.Id = id
    End Sub

    Public Sub New(id As Integer, nombre As String)
        Me.Id = id
        Me.Nombre = nombre
    End Sub
End Class

Public Class Otra
End Class";

        private const string VbClienteClassAttributeOnly = VbAttribute + @"
<Column(""clientes"")>
Friend Class Cliente
    Public Property Id As Integer
    Public Property Nombre As String

    Public Sub New(id As Integer, nombre As String)
        Me.Id = id
        Me.Nombre = nombre
    End Sub
End Class

Public Class Otra
End Class";

        private const string VbClientePropertyAttributeOnly = VbAttribute + @"
Friend Class Cliente
    Public Property Id As Integer

    <Column(""nombre"")>
    Public Property Nombre As String

    Public Sub New(id As Integer, nombre As String)
        Me.Id = id
        Me.Nombre = nombre
    End Sub
End Class

Public Class Otra
End Class";

        /// <summary>Types (private and internal) with every protection on except the ones given as false.</summary>
        private static SweepOptions Options(bool attributed = true, bool strings = true, bool markup = true, bool framework = true, bool inheriting = true) => new SweepOptions
        {
            EnableUnusedCode = true,
            EnableRemoveUnusedTypes = true,
            UnusedMethodsIncludeInternal = true,
            UnusedMethodsProtectAttributed = attributed,
            UnusedMethodsProtectStringReferences = strings,
            UnusedMethodsProtectMarkupReferences = markup,
            UnusedMethodsProtectFrameworkEntryPoints = framework,
            UnusedMethodsProtectInheritingTypes = inheriting
        };

        [Theory]
        [InlineData(VbClienteBothAttributes)]
        [InlineData(VbClienteClassAttributeOnly)]
        [InlineData(VbClientePropertyAttributeOnly)]
        public async Task VisualBasic_Attributes_KeepTheTypeOnlyWhileTheOptionIsOn(string code)
        {
            string kept = await CleanAsync(code, LanguageNames.VisualBasic, Options());
            string removed = await CleanAsync(code, LanguageNames.VisualBasic, Options(attributed: false));

            kept.Should().Contain("Friend Class Cliente").And.Contain("Public Property Nombre");
            removed.Should().NotContain("Cliente").And.NotContain("Nombre").And.NotContain("Me.Id")
                .And.Contain("Public Class Otra").And.Contain("Public Class ColumnAttribute");
        }

        [Fact]
        public async Task CSharp_Attributes_KeepTheTypeOnlyWhileTheOptionIsOn()
        {
            string code = @"
using System;
public class ColumnAttribute : Attribute { public ColumnAttribute(string name) { } }
[Column(""clientes"")]
internal class Cliente
{
    [Column(""id"")] public int Id { get; set; }
    [Column(""nombre"")] public string Nombre { get; set; }
    public Cliente() { }
    public Cliente(int id) { Id = id; }
    public Cliente(int id, string nombre) { Id = id; Nombre = nombre; }
}
[Serializable] internal class Tagged { }
internal class Tests { [Column(""x"")] public void Works() { } }
public class Otra { }";

            string kept = await CleanAsync(code, LanguageNames.CSharp, Options());
            string removed = await CleanAsync(code, LanguageNames.CSharp, Options(attributed: false));

            kept.Should().Contain("class Cliente").And.Contain("class Tagged").And.Contain("class Tests");
            removed.Should().NotContain("Cliente").And.NotContain("Tagged").And.NotContain("class Tests").And.Contain("class Otra");
        }

        [Fact]
        public async Task VisualBasic_OnePropertyUsedFromOutside_KeepsTheTypeWithTheOptionOff()
        {
            string code = VbClienteBothAttributes.Replace("Public Class Otra\nEnd Class", "").Replace("Public Class Otra\r\nEnd Class", "") + @"
Public Class Lector
    Public Function Leer() As String
        Dim c = New Cliente(1, ""Ana"")
        Return c.Nombre
    End Function
End Class";

            string result = await CleanAsync(code, LanguageNames.VisualBasic, Options(attributed: false));

            result.Should().Contain("Friend Class Cliente").And.Contain("Public Property Nombre").And.Contain("Public Property Id");
        }

        [Fact]
        public async Task CSharp_NamedInString_KeptOnlyWhileTheOptionIsOn()
        {
            string code = @"
internal class Plugin { }
public class Loader { public string Name() => ""Plugin""; }";

            string kept = await CleanAsync(code, LanguageNames.CSharp, Options());
            string removed = await CleanAsync(code, LanguageNames.CSharp, Options(strings: false));

            kept.Should().Contain("class Plugin");
            removed.Should().NotContain("class Plugin").And.Contain("class Loader");
        }

        [Fact]
        public async Task VisualBasic_NamedInString_KeptOnlyWhileTheOptionIsOn()
        {
            string code = @"
Friend Class Plugin
End Class

Public Class Loader
    Public Function Name() As String
        Return ""Plugin""
    End Function
End Class";

            string kept = await CleanAsync(code, LanguageNames.VisualBasic, Options());
            string removed = await CleanAsync(code, LanguageNames.VisualBasic, Options(strings: false));

            kept.Should().Contain("Friend Class Plugin");
            removed.Should().NotContain("Class Plugin").And.Contain("Public Class Loader");
        }

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task NamedInAspxOrConfig_KeptOnlyWhileTheOptionIsOn(string language)
        {
            string folder = Path.Combine(Path.GetTempPath(), "CodeSweepTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                File.WriteAllText(Path.Combine(folder, "Default.aspx"), "<%@ Page Inherits=\"App.DefaultPage\" %>");
                File.WriteAllText(Path.Combine(folder, "web.config"), "<add type=\"App.LoggingModule, App\" />");

                string code = language == LanguageNames.CSharp
                    ? @"
namespace App
{
    internal class DefaultPage { }
    internal class LoggingModule { }
    public class Keep { }
}"
                    : @"
Namespace App
    Friend Class DefaultPage
    End Class

    Friend Class LoggingModule
    End Class

    Public Class Keep
    End Class
End Namespace";

                string kept = await CleanAsync(code, language, Options(), folder);
                string removed = await CleanAsync(code, language, Options(markup: false), folder);

                kept.Should().Contain("DefaultPage").And.Contain("LoggingModule");
                removed.Should().NotContain("DefaultPage").And.NotContain("LoggingModule").And.Contain("Keep");
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        [Fact]
        public async Task CSharp_FrameworkTypesAndStartup_KeptOnlyWhileTheOptionIsOn()
        {
            string code = @"
internal class HomeController { }
internal class ChatHub { }
internal class Startup { }
internal class Area { internal class AdminController { } }
public class Keep { }";

            string kept = await CleanAsync(code, LanguageNames.CSharp, Options());
            string removed = await CleanAsync(code, LanguageNames.CSharp, Options(framework: false));

            foreach (string name in new[] { "class HomeController", "class ChatHub", "class Startup", "class Area" })
            {
                kept.Should().Contain(name);
                removed.Should().NotContain(name);
            }

            removed.Should().Contain("class Keep");
        }

        [Fact]
        public async Task VisualBasic_FrameworkTypesAndStartup_KeptOnlyWhileTheOptionIsOn()
        {
            string code = @"
Friend Class HomeController
End Class

Friend Class Startup
End Class

Public Class Keep
End Class";

            string kept = await CleanAsync(code, LanguageNames.VisualBasic, Options());
            string removed = await CleanAsync(code, LanguageNames.VisualBasic, Options(framework: false));

            kept.Should().Contain("Class HomeController").And.Contain("Class Startup");
            removed.Should().NotContain("HomeController").And.NotContain("Startup").And.Contain("Public Class Keep");
        }

        [Fact]
        public async Task CSharp_OneOptionOff_AnotherOnStillKeepsTheType()
        {
            string code = @"
using System;
[Serializable] internal class HomeController { }
internal class Plugin : IDisposable { public void Dispose() { } }
public class Loader { public string Name() => ""Plugin""; }";

            string result = await CleanAsync(code, LanguageNames.CSharp, Options(framework: false, strings: false));
            string bothOff = await CleanAsync(code, LanguageNames.CSharp, Options(framework: false, strings: false, attributed: false, inheriting: false));

            result.Should().Contain("class HomeController").And.Contain("class Plugin");
            bothOff.Should().NotContain("HomeController").And.NotContain("class Plugin");
        }

        [Fact]
        public async Task CSharp_MainDisabledCodeAndCref_KeptWithEveryOptionOff()
        {
            string code = @"
internal class Program { static void Main() { } }
internal class NamedInDisabledCode { }
internal class Factory { }
internal class Plain { }
/// <summary>Built by <see cref=""Factory""/>.</summary>
public class Uses
{
    public void Run()
    {
#if NEVER
        new NamedInDisabledCode();
#endif
    }
}";

            string result = await CleanAsync(code, LanguageNames.CSharp, Options(false, false, false, false, false));

            result.Should().Contain("class Program").And.Contain("class NamedInDisabledCode").And.Contain("class Factory").And.NotContain("class Plain");
        }

        [Fact]
        public async Task VisualBasic_MainDisabledCodeAndCref_KeptWithEveryOptionOff()
        {
            string code = @"
Friend Module Program
    Sub Main()
    End Sub
End Module

Friend Class NamedInDisabledCode
End Class

Friend Class Factory
End Class

Friend Class Plain
End Class

''' <summary>Built by <see cref=""Factory""/>.</summary>
Public Class Uses
    Public Sub Run()
#If NEVER Then
        Dim x = New NamedInDisabledCode()
#End If
    End Sub
End Class";

            string result = await CleanAsync(code, LanguageNames.VisualBasic, Options(false, false, false, false, false));

            result.Should().Contain("Module Program").And.Contain("Class NamedInDisabledCode").And.Contain("Class Factory").And.NotContain("Class Plain");
        }

        [Fact]
        public async Task CSharp_DtoNamedInMarkup_KeepsItsPropertiesWithTheMarkupOptionOff()
        {
            string folder = Path.Combine(Path.GetTempPath(), "CodeSweepTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                File.WriteAllText(Path.Combine(folder, "Grid.aspx"), "<asp:GridView ItemType=\"App.Row\" runat=\"server\" />");
                string code = @"
namespace App
{
    internal class Row
    {
        public int Total { get; set; }
        public int Twice() => 2;
    }
    internal class Other
    {
        public int Total { get; set; }
        public int Twice() => 2;
    }
    public class Uses { public int Run() => new Row().Twice() + new Other().Twice(); }
}";
                SweepOptions options = new SweepOptions
                {
                    EnableUnusedCode = true,
                    EnableRemoveUnusedMembers = true,
                    UnusedMethodsIncludeInternal = true,
                    UnusedMethodsIncludePublic = true,
                    UnusedMethodsProtectMarkupReferences = false
                };

                string result = await CleanAsync(code, LanguageNames.CSharp, options, folder);

                result.Split(new[] { "public int Total" }, StringSplitOptions.None).Length.Should().Be(2, "only the DTO named in markup keeps its unused property");
                result.IndexOf("public int Total", StringComparison.Ordinal).Should().BeGreaterThan(result.IndexOf("class Row", StringComparison.Ordinal))
                    .And.BeLessThan(result.IndexOf("class Other", StringComparison.Ordinal));
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }
}
