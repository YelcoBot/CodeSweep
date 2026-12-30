using FluentAssertions;
using Microsoft.CodeAnalysis;
using Xunit;
using YelcoBot.CodeSweep.Domain.Options;
using static YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode.UnusedCodeTest;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode
{
    public class UnusedMembersTests
    {
        [Fact]
        public async Task CSharp_RemovesUnusedFieldConstPropertyIndexerAndEvent_KeepsUsedOnes()
        {
            string result = await CleanAsync(@"
using System;
public class Sample
{
    private int _usedField;
    private int _unusedField;
    private const int UsedConst = 1;
    private const int UnusedConst = 2;
    private int UsedProperty { get; set; }
    private int UnusedProperty { get; set; }
    private int this[int i] => i;
    private event EventHandler UsedEvent;
    private event EventHandler UnusedEvent;
    public int Run() { UsedEvent?.Invoke(this, EventArgs.Empty); return _usedField + UsedConst + UsedProperty; }
}", LanguageNames.CSharp, Members);

            result.Should().Contain("_usedField;").And.Contain("UsedConst = 1").And.Contain("UsedProperty {").And.Contain("UsedEvent;");
            result.Should().NotContain("_unusedField").And.NotContain("UnusedConst").And.NotContain("UnusedProperty").And.NotContain("UnusedEvent").And.NotContain("this[");
        }

        [Fact]
        public async Task CSharp_UsedIndexer_IsKept()
        {
            string result = await CleanAsync(@"
public class Sample
{
    private int this[int i] => i;
    public int Run() => this[1];
}", LanguageNames.CSharp, Members);

            result.Should().Contain("this[int i]");
        }

        [Fact]
        public async Task VisualBasic_RemovesUnusedFieldConstPropertyAndEvent_KeepsUsedOnes()
        {
            string result = await CleanAsync(@"
Public Class Sample
    Private _usedField As Integer
    Private _unusedField As Integer
    Private Const UsedConst As Integer = 1
    Private Const UnusedConst As Integer = 2
    Private Property UsedProperty As Integer
    Private Property UnusedProperty As Integer
    Private Property UnusedExpanded As Integer
        Get
            Return 1
        End Get
        Set(value As Integer)
        End Set
    End Property
    Private Event UsedEvent As System.EventHandler
    Private Event UnusedEvent As System.EventHandler

    Public Function Run() As Integer
        RaiseEvent UsedEvent(Me, System.EventArgs.Empty)
        Return _usedField + UsedConst + UsedProperty
    End Function
End Class", LanguageNames.VisualBasic, Members);

            result.Should().Contain("_usedField As").And.Contain("UsedConst As").And.Contain("Property UsedProperty").And.Contain("Event UsedEvent");
            result.Should().NotContain("_unusedField").And.NotContain("UnusedConst").And.NotContain("UnusedProperty").And.NotContain("UnusedExpanded").And.NotContain("UnusedEvent");
        }

        [Fact]
        public async Task CSharp_SeveralVariables_RemovesOnlyTheUnusedOne()
        {
            string result = await CleanAsync(@"
public class Sample
{
    private int a, b, c;
    private int d, e;
    public int Run() => b;
}", LanguageNames.CSharp, Members);

            result.Should().Contain("private int b;").And.NotContain("d, e").And.NotContain(" a").And.NotContain(" c;");
        }

        [Fact]
        public async Task VisualBasic_SeveralVariables_RemovesOnlyTheUnusedOne()
        {
            string result = await CleanAsync(@"
Public Class Sample
    Private a, b, c As Integer
    Private d As Integer, e As String

    Public Function Run() As Integer
        Return b
    End Function
End Class", LanguageNames.VisualBasic, Members);

            result.Should().Contain("Private b As Integer").And.NotContain("d As").And.NotContain("e As").And.NotContain("a,").And.NotContain(", c");
        }

        [Fact]
        public async Task CSharp_AssignmentObjectInitializerAndNameof_CountAsUse()
        {
            string result = await CleanAsync(@"
public class Sample
{
    private int _assigned;
    private int _named;
    private sealed class Inner { public int Value { get; set; } public int Other { get; set; } public void Touch() { } }
    public void Run() { _assigned = 1; object o = new Inner { Value = 1 }; string n = nameof(_named); }
}", LanguageNames.CSharp, Members);

            result.Should().Contain("_assigned;").And.Contain("_named;").And.Contain("Value {").And.NotContain("Other");
        }

        [Fact]
        public async Task CSharp_FieldWhoseInitializerRunsCode_IsKept()
        {
            string result = await CleanAsync(@"
public class Sample
{
    private static int Compute() => 1;
    private int _call = Compute();
    private object _created = new object();
    private int _constant = 5;
    private System.Func<int> _lambda = () => 1;
    public int Run() => Compute();
}", LanguageNames.CSharp, Members);

            result.Should().Contain("_call").And.Contain("_created").And.NotContain("_constant").And.NotContain("_lambda");
        }

        [Fact]
        public async Task VisualBasic_FieldWhoseInitializerRunsCode_IsKept()
        {
            string result = await CleanAsync(@"
Public Class Sample
    Private _created As New System.Text.StringBuilder()
    Private _call As Integer = Compute()
    Private _constant As Integer = 5

    Public Shared Function Compute() As Integer
        Return 1
    End Function
End Class", LanguageNames.VisualBasic, Members);

            result.Should().Contain("_created").And.Contain("_call").And.NotContain("_constant");
        }

        [Fact]
        public async Task CSharp_FieldsOfStructsAndStructLayoutTypes_AreKept()
        {
            string result = await CleanAsync(@"
using System.Runtime.InteropServices;
public struct Point { private int _x; private int Auto { get; set; } private int Computed => 1; public void Touch() { } }
[StructLayout(LayoutKind.Sequential)]
public class Native { private int _handle; }
", LanguageNames.CSharp, Members);

            result.Should().Contain("_x;").And.Contain("Auto {").And.Contain("_handle").And.NotContain("Computed");
        }

        [Fact]
        public async Task VisualBasic_FieldsOfStructures_AreKept()
        {
            string result = await CleanAsync(@"
Public Structure Point
    Private _x As Integer
End Structure", LanguageNames.VisualBasic, Members);

            result.Should().Contain("_x As Integer");
        }

        [Fact]
        public async Task CSharp_PropertiesOfDataTypes_AreKept()
        {
            string result = await CleanAsync(@"
using System;
using System.Collections.Generic;
[Serializable]
public class Serialized { private int Hidden { get; set; } public void Touch() { } }
public class Dto { public int Id { get; set; } public string Name { get; set; } }
public record Person(string Name) { public int Age { get; set; } }
public class Bound { public int Shown { get; set; } public void Touch() { } }
public class Repository { public List<Bound> Load() => new List<Bound>(); }
public class Plain { private int Gone { get; set; } public void Touch() { } }
", LanguageNames.CSharp, new SweepOptions { EnableUnusedCode = true, EnableRemoveUnusedMembers = true, UnusedMethodsIncludePublic = true });

            result.Should().Contain("Hidden").And.Contain("int Id").And.Contain("string Name {").And.Contain("Age").And.Contain("Shown");
            result.Should().NotContain("Gone");
        }

        [Fact]
        public async Task VisualBasic_PropertiesOfDataTypes_AreKept()
        {
            string result = await CleanAsync(@"
<System.Serializable>
Public Class Serialized
    Private Property Hidden As Integer
    Public Sub Touch()
    End Sub
End Class

Public Class Plain
    Private Property Gone As Integer
    Public Sub Touch()
    End Sub
End Class", LanguageNames.VisualBasic, Members);

            result.Should().Contain("Hidden").And.NotContain("Gone");
        }

        [Fact]
        public async Task CSharp_ForbiddenElements_AreKept_WithEverythingOn()
        {
            string result = await CleanAsync(@"
using System;
public interface IShape { int Sides { get; } event EventHandler Changed; }
public abstract class Base { public abstract int Abstract { get; } public virtual int Virtual => 1; }
public enum Color { Red, Green, Blue }
public record Point(int X, int Y);
public partial class Partial { public partial int Declared { get; } }
public partial class Partial { public partial int Declared => 1; }
public sealed class Shape : Base, IShape
{
    private Shape() { }
    static Shape() { }
    ~Shape() { }
    public int Sides => 4;
    public event EventHandler Changed;
    public override int Abstract => 2;
    public override int Virtual => 3;
    public static Shape operator +(Shape a, Shape b) => a;
    public static implicit operator int(Shape s) => 0;
    public static void Main(string[] args) { Color c = Color.Red; Point p = new Point(1, 2); Partial q = new Partial(); Changed2(); }
    private static void Changed2() { }
}", LanguageNames.CSharp, Everything());

            foreach (string kept in new[] { "Green", "Blue", "int X, int Y", "private Shape()", "static Shape()", "~Shape()", "int Sides",
                         "override int Abstract", "override int Virtual", "operator +", "implicit operator", "partial int Declared { get; }", "partial int Declared =>" })
            {
                result.Should().Contain(kept);
            }

            result.Should().NotContain("event EventHandler Changed");
        }

        [Fact]
        public async Task VisualBasic_ForbiddenElements_AreKept_WithEverythingOn()
        {
            string result = await CleanAsync(@"
Public Interface IShape
    ReadOnly Property Sides As Integer
End Interface

Public Enum Color
    Red
    Green
End Enum

Public Class Ticker
    Public Event Tick As System.EventHandler
End Class

Public Class Shape
    Implements IShape

    Private WithEvents _timer As Ticker

    Private Sub New()
    End Sub

    Public ReadOnly Property Sides As Integer Implements IShape.Sides
        Get
            Return 4
        End Get
    End Property

    Default Public ReadOnly Property Item(i As Integer) As Integer
        Get
            Return i
        End Get
    End Property

    Public Shared Sub Main()
        Dim c As Color = Color.Red
    End Sub
End Class", LanguageNames.VisualBasic, Everything());

            result.Should().Contain("Green").And.Contain("Private Sub New()").And.Contain("Property Sides").And.Contain("WithEvents _timer").And.Contain("Default Public");
        }

        [Fact]
        public async Task CSharp_Protections_KeepMembers()
        {
            string result = await CleanAsync(@"
using System;
public class MarkerAttribute : Attribute { }
public class Sample
{
    [Marker] private int _attributed;
    private int _inString;
    private int _inDisabledCode;
    private int _inCref;
    private int _plain;
    /// <summary>See <see cref=""_inCref""/>.</summary>
    public string Run()
    {
#if NEVER
        return _inDisabledCode.ToString();
#endif
        return ""_inString"";
    }
}", LanguageNames.CSharp, Members);

            result.Should().Contain("_attributed;").And.Contain("_inString;").And.Contain("_inDisabledCode;").And.Contain("_inCref;").And.NotContain("_plain");
        }

        [Fact]
        public async Task CSharp_MemberReferencedFromMarkup_IsKept()
        {
            string folder = Path.Combine(Path.GetTempPath(), "CodeSweepTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                File.WriteAllText(Path.Combine(folder, "MainWindow.xaml"), "<Window><TextBlock Text=\"{Binding Title}\" /></Window>");

                string result = await CleanAsync(@"
public class ViewModel
{
    private string Title { get; set; }
    private string NotBound { get; set; }
    public void Touch() { }
}", LanguageNames.CSharp, Members, folder);

                result.Should().Contain("Title").And.NotContain("NotBound");
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        [Fact]
        public async Task CSharp_PublicMembers_KeptByDefault()
        {
            string result = await CleanAsync(@"
public class Sample
{
    public int PublicField;
    internal int InternalField;
    private int _privateField;
    public void Touch() { }
}", LanguageNames.CSharp, Members);

            result.Should().Contain("PublicField").And.Contain("InternalField").And.NotContain("_privateField");
        }
    }
}
