using FluentAssertions;
using Microsoft.CodeAnalysis;
using Xunit;
using YelcoBot.CodeSweep.Domain.Options;
using YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode;
using static YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode.UnusedCodeTest;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode
{
    /// <summary>
    /// Inherited members go in groups: the abstract or virtual member, its overrides, the interface member and its
    /// implementations go together, and only when none of them is used, protected or out of reach. The classes are in
    /// use (Programa creates them), only the members are evaluated.
    /// </summary>
    public class InheritedMembersTests
    {
        /// <summary>Public methods and members (types off), every protection on.</summary>
        private static SweepOptions Options() => new SweepOptions
        {
            EnableUnusedCode = true,
            EnableRemoveUnusedMethods = true,
            EnableRemoveUnusedMembers = true,
            UnusedMethodsIncludeInternal = true,
            UnusedMethodsIncludeProtected = true,
            UnusedMethodsIncludePublic = true
        };

        private const string CsParent = @"
public abstract class ClaseA
{
    public abstract int Valor { get; set; }
    public abstract void Clear();
}";

        private static string CsChild(string name, string extra = "") => @"
using System.Collections;
public class " + name + @" : ClaseA
{
    protected int _valor;
    public override int Valor { get { return _valor; } set { _valor = value; } }
    public " + name + @"(IDictionary dicc) { Valor = int.Parse(dicc[""valor""].ToString()); }
    public override void Clear() { Valor = 0; }
" + extra + @"
}";

        private const string VbParent = @"
Public MustInherit Class ClaseA
    MustOverride Property Valor() As Integer
    MustOverride Sub Clear()
End Class";

        private static string VbChild(string name, string extra = "") => @"
Imports System.Collections

Public Class " + name + @"
    Inherits ClaseA

    Protected _valor As Integer
    Public Overrides Property Valor() As Integer
        Get
            Return _valor
        End Get
        Set(ByVal value As Integer)
            _valor = value
        End Set
    End Property

    Public Sub New(ByVal dicc As IDictionary)
        Valor = Integer.Parse(dicc(""valor"").ToString)
    End Sub

    Public Overrides Sub Clear()
        Valor = Nothing
    End Sub
" + extra + @"
End Class";

        private static string Program(string language, string body)
        {
            return language == LanguageNames.CSharp
                ? "public class Programa\n{\n    public static void Main()\n    {\n        ClaseB b = new ClaseB(null);\n        ClaseC c = new ClaseC(null);\n        " + body + "\n    }\n}\n"
                : "Public Class Programa\n    Public Shared Sub Main()\n        Dim b As New ClaseB(Nothing)\n        Dim c As New ClaseC(Nothing)\n        " + body + "\n    End Sub\nEnd Class\n";
        }

        private static (string, string)[] Hierarchy(string language, string body, string childExtra = "", string parentExtra = "")
        {
            bool cs = language == LanguageNames.CSharp;
            string parent = cs ? CsParent.Replace("    public abstract void Clear();", "    public abstract void Clear();\n" + parentExtra) : VbParent.Replace("    MustOverride Sub Clear()", "    MustOverride Sub Clear()\n" + parentExtra);
            return new[]
            {
                ("ClaseA", parent),
                ("ClaseB", cs ? CsChild("ClaseB", childExtra) : VbChild("ClaseB", childExtra)),
                ("ClaseC", cs ? CsChild("ClaseC", childExtra) : VbChild("ClaseC", childExtra)),
                ("Programa", Program(language, body))
            };
        }

        private static async Task<Dictionary<string, string>> RunAsync(string language, (string Name, string Code)[] files, SweepOptions options, params string[] selected)
        {
            using TestSolution test = TestSolution.Create(language, files);
            UnusedCodeResult result = await RemoveAsync(test, options, selected);
            (await ErrorsAsync(result.Solution)).Should().BeEmpty();

            Dictionary<string, string> texts = new Dictionary<string, string>();
            foreach (Document document in result.Solution.Projects.SelectMany(p => p.Documents))
            {
                texts[Path.GetFileNameWithoutExtension(document.Name)] = (await document.GetTextAsync()).ToString();
            }

            return texts;
        }

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task Case9_NobodyCallsClear_TheAbstractMemberAndEveryOverrideGo(string language)
        {
            Dictionary<string, string> texts = await RunAsync(language, Hierarchy(language, string.Empty), Options());

            texts["ClaseA"].Should().NotContain("Clear").And.Contain("Valor");
            texts["ClaseB"].Should().NotContain("Clear").And.Contain("Valor");
            texts["ClaseC"].Should().NotContain("Clear").And.Contain("Valor");
        }

        [Theory]
        [InlineData(LanguageNames.CSharp, "ClaseA x = b; x.Clear();")]
        [InlineData(LanguageNames.CSharp, "b.Clear();")]
        [InlineData(LanguageNames.VisualBasic, "Dim x As ClaseA = b\n        x.Clear()")]
        [InlineData(LanguageNames.VisualBasic, "b.Clear()")]
        public async Task Case10_CalledThroughTheParentOrOneChild_EveryMemberStays(string language, string body)
        {
            Dictionary<string, string> texts = await RunAsync(language, Hierarchy(language, body), Options());

            texts["ClaseA"].Should().Contain("Clear");
            texts["ClaseB"].Should().Contain("Clear");
            texts["ClaseC"].Should().Contain("Clear");
        }

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task Case11_MyBaseCallInsideTheGroup_IsNotAUse(string language)
        {
            bool cs = language == LanguageNames.CSharp;
            (string, string)[] files = Hierarchy(language, cs ? "ClaseD d = new ClaseD();" : "Dim d As New ClaseD()")
                .Append(("ClaseD", cs
                    ? "public class ClaseD : ClaseB\n{\n    public ClaseD() : base(null) { }\n    public override void Clear() { base.Clear(); }\n}\n"
                    : "Public Class ClaseD\n    Inherits ClaseB\n\n    Public Sub New()\n        MyBase.New(Nothing)\n    End Sub\n\n    Public Overrides Sub Clear()\n        MyBase.Clear()\n    End Sub\nEnd Class\n"))
                .ToArray();

            Dictionary<string, string> texts = await RunAsync(language, files, Options());

            foreach (string name in new[] { "ClaseA", "ClaseB", "ClaseC", "ClaseD" })
            {
                texts[name].Should().NotContain("Clear", name);
            }
        }

        [Fact]
        public async Task Case12_CSharp_PropertyIndexerEventAndVirtual_GoAsGroups()
        {
            string parentExtra = "    public virtual string Nombre { get { return null; } }\n    public virtual int this[int i] { get { return i; } }\n    public abstract event System.EventHandler Cambio;\n    public virtual void Reset() { }\n    public void Usar() { }\n";
            string childExtra = "    public override string Nombre { get { return \"x\"; } }\n    public override int this[int i] { get { return 0; } }\n    public override event System.EventHandler Cambio;\n    public override void Reset() { }\n    public void Imprimir() { }\n";
            Dictionary<string, string> texts = await RunAsync(LanguageNames.CSharp, Hierarchy(LanguageNames.CSharp, "b.Imprimir(); c.Imprimir(); b.Usar();", childExtra, parentExtra), Options());

            foreach (string name in new[] { "ClaseA", "ClaseB", "ClaseC" })
            {
                texts[name].Should().NotContain("Nombre", name).And.NotContain("this[", name).And.NotContain("Cambio", name).And.NotContain("Reset", name);
            }
        }

        [Fact]
        public async Task Case12_CSharp_PropertyIndexerEventAndVirtual_StayWhenOneIsUsed()
        {
            string parentExtra = "    public virtual string Nombre { get { return null; } }\n    public virtual int this[int i] { get { return i; } }\n    public abstract event System.EventHandler Cambio;\n    public virtual void Reset() { }\n    public void Usar() { }\n";
            string childExtra = "    public override string Nombre { get { return \"x\"; } }\n    public override int this[int i] { get { return 0; } }\n    public override event System.EventHandler Cambio;\n    public override void Reset() { }\n    public void Imprimir() { }\n";
            string body = "b.Imprimir(); c.Imprimir(); b.Usar(); ClaseA a = c; string n = a.Nombre; int i = c[1]; b.Cambio += (s, e) => { }; a.Reset();";
            Dictionary<string, string> texts = await RunAsync(LanguageNames.CSharp, Hierarchy(LanguageNames.CSharp, body, childExtra, parentExtra), Options());

            foreach (string name in new[] { "ClaseA", "ClaseB", "ClaseC" })
            {
                texts[name].Should().Contain("Nombre", name).And.Contain("this[", name).And.Contain("Cambio", name).And.Contain("Reset", name);
            }
        }

        [Fact]
        public async Task Case12_VisualBasic_PropertyParameterizedPropertyEventAndOverridable_GoAsGroups()
        {
            string parentExtra = "    Public Overridable ReadOnly Property Nombre() As String\n        Get\n            Return Nothing\n        End Get\n    End Property\n\n"
                + "    Public Overridable ReadOnly Property Celda(ByVal i As Integer) As Integer\n        Get\n            Return i\n        End Get\n    End Property\n\n"
                + "    Public Overridable Sub Reset()\n    End Sub\n\n    Public Sub Usar()\n    End Sub\n";
            string childExtra = "    Public Overrides ReadOnly Property Nombre() As String\n        Get\n            Return \"x\"\n        End Get\n    End Property\n\n"
                + "    Public Overrides ReadOnly Property Celda(ByVal i As Integer) As Integer\n        Get\n            Return 0\n        End Get\n    End Property\n\n"
                + "    Public Overrides Sub Reset()\n    End Sub\n\n    Public Sub Imprimir()\n    End Sub\n";
            (string, string)[] files = Hierarchy(LanguageNames.VisualBasic, "b.Imprimir()\n        c.Imprimir()\n        b.Usar()\n        Dim n As New Notificador()", childExtra, parentExtra)
                .Append(("Notificador", "Public Interface IAvisa\n    Event Cambio As System.EventHandler\nEnd Interface\n\nPublic Class Notificador\n    Implements IAvisa\n\n    Public Event Cambio As System.EventHandler Implements IAvisa.Cambio\n\n    Public Sub Avisar()\n    End Sub\nEnd Class\n"))
                .ToArray();

            Dictionary<string, string> texts = await RunAsync(LanguageNames.VisualBasic, files, Options());

            foreach (string name in new[] { "ClaseA", "ClaseB", "ClaseC" })
            {
                texts[name].Should().NotContain("Nombre", name).And.NotContain("Celda", name).And.NotContain("Reset", name);
            }

            texts["Notificador"].Should().NotContain("Cambio").And.Contain("Interface IAvisa");
        }

        [Fact]
        public async Task Case13_CSharp_InterfaceMember_ImplicitExplicitAndThroughABaseClass_GoTogether()
        {
            string code = @"
public interface IAccion { void Ejecutar(); void Otra(); }
public class Implicita : IAccion { public void Ejecutar() { } public void Otra() { } }
public class Explicita : IAccion { void IAccion.Ejecutar() { } void IAccion.Otra() { } }
public class Base { public void Ejecutar() { } public void Otra() { } }
public class Derivada : Base, IAccion { }
public class Programa
{
    public static void Main()
    {
        IAccion[] todas = { new Implicita(), new Explicita(), new Derivada() };
        todas[0].Otra();
    }
}";
            Dictionary<string, string> texts = await RunAsync(LanguageNames.CSharp, new[] { ("Test", code) }, Options());

            texts["Test"].Should().NotContain("Ejecutar").And.Contain("void Otra();").And.Contain("public void Otra()").And.Contain("void IAccion.Otra()");
        }

        [Fact]
        public async Task Case13_VisualBasic_ImplementsWithAnotherNameAndTwoInterfaces_GoTogether()
        {
            string code = @"
Public Interface IA
    Sub X()
End Interface

Public Interface IB
    Sub Y()
End Interface

Public Class Hace
    Implements IA, IB

    Public Sub Hacer() Implements IA.X, IB.Y
    End Sub
End Class

Public Class Usada
    Implements IA

    Public Sub Correr() Implements IA.X
    End Sub
End Class

Public Class Programa
    Public Shared Sub Main()
        Dim h As New Hace()
        Dim u As New Usada()
    End Sub
End Class";
            Dictionary<string, string> texts = await RunAsync(LanguageNames.VisualBasic, new[] { ("Test", code) }, Options());

            texts["Test"].Should().NotContain("Sub X()").And.NotContain("Sub Y()").And.NotContain("Hacer").And.NotContain("Correr");
        }

        [Fact]
        public async Task Case13_CalledThroughTheInterface_EveryImplementationStays()
        {
            string code = @"
public interface IAccion { void Ejecutar(); }
public class Implicita : IAccion { public void Ejecutar() { } }
public class Base { public void Ejecutar() { } }
public class Derivada : Base, IAccion { }
public class Programa
{
    public static void Main()
    {
        IAccion a = new Derivada();
        a.Ejecutar();
        Implicita i = new Implicita();
    }
}";
            Dictionary<string, string> texts = await RunAsync(LanguageNames.CSharp, new[] { ("Test", code) }, Options());

            texts["Test"].Should().Contain("void Ejecutar();").And.Contain("class Implicita : IAccion { public void Ejecutar()").And.Contain("class Base { public void Ejecutar()");
        }

        [Fact]
        public async Task Case13_BaseMemberImplementingADerivedInterface_IsNotRemovedAlone()
        {
            string code = @"
public interface IAccion { void Ejecutar(); }
public class Base { public void Ejecutar() { } }
public class Derivada : Base, IAccion { }
public class Programa
{
    public static void Main()
    {
        IAccion a = new Derivada();
        a.Ejecutar();
    }
}";
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp, ("Test", code));
            UnusedCodeResult result = await RemoveAsync(test, Options());

            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("Test.cs"))).Should().Contain("class Base { public void Ejecutar()");
            result.UndoneRemovals.Should().Be(0);
        }

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task Case14_RootsInDotNet_AreNotTouched(string language)
        {
            string code = language == LanguageNames.CSharp
                ? @"
using System;
public class Recurso : IDisposable
{
    public void Dispose() { }
    public override string ToString() { return ""r""; }
}
public class Fallo : Exception
{
    public override Exception GetBaseException() { return this; }
    public override string Message { get { return ""m""; } }
}
public class Programa { public static void Main() { Recurso r = new Recurso(); Fallo f = new Fallo(); } }"
                : @"
Imports System
Public Class Recurso
    Implements IDisposable

    Public Sub Liberar() Implements IDisposable.Dispose
    End Sub

    Public Overrides Function ToString() As String
        Return ""r""
    End Function
End Class

Public Class Fallo
    Inherits Exception

    Public Overrides Function GetBaseException() As Exception
        Return Me
    End Function

    Public Overrides ReadOnly Property Message As String
        Get
            Return ""m""
        End Get
    End Property
End Class

Public Class Programa
    Public Shared Sub Main()
        Dim r As New Recurso()
        Dim f As New Fallo()
    End Sub
End Class";
            Dictionary<string, string> texts = await RunAsync(language, new[] { ("Test", code) }, Options());

            texts["Test"].Should().Contain("ToString").And.Contain("GetBaseException").And.Contain("Message")
                .And.Contain(language == LanguageNames.CSharp ? "Dispose" : "Liberar");
        }

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task Case15_OneMemberWithAnAttribute_KeepsTheWholeGroup(string language)
        {
            bool cs = language == LanguageNames.CSharp;
            (string Name, string Code)[] files = Hierarchy(language, string.Empty);
            files[2].Code = cs
                ? files[2].Code.Replace("    public override void Clear()", "    [Marca]\n    public override void Clear()")
                : files[2].Code.Replace("    Public Overrides Sub Clear()", "    <Marca>\n    Public Overrides Sub Clear()");
            files = files.Append(("Marca", cs ? "public class MarcaAttribute : System.Attribute { }" : "Public Class MarcaAttribute\n    Inherits System.Attribute\nEnd Class\n")).ToArray();

            Dictionary<string, string> texts = await RunAsync(language, files, Options());

            texts["ClaseA"].Should().Contain("Clear");
            texts["ClaseB"].Should().Contain("Clear");
        }

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task Case15_NameInAString_KeepsTheWholeGroup(string language)
        {
            string body = language == LanguageNames.CSharp ? "string metodo = \"Clear\";" : "Dim metodo As String = \"Clear\"";
            Dictionary<string, string> texts = await RunAsync(language, Hierarchy(language, body), Options());

            texts["ClaseA"].Should().Contain("Clear");
            texts["ClaseB"].Should().Contain("Clear");
            texts["ClaseC"].Should().Contain("Clear");
        }

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task Case15_NameInMarkup_KeepsTheWholeGroup(string language)
        {
            string folder = Path.Combine(Path.GetTempPath(), "CodeSweepGroups" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                File.WriteAllText(Path.Combine(folder, "Default.aspx"), "<asp:Button runat=\"server\" OnClick=\"Clear\" />");
                using TestSolution test = new TestSolution();
                test.AddProject("Web", language, Hierarchy(language, string.Empty), folder);
                UnusedCodeResult result = await RemoveAsync(test, Options());
                string extension = language == LanguageNames.CSharp ? ".cs" : ".vb";

                (await TestSolution.TextOfAsync(result.Solution, test.IdOf("ClaseA" + extension))).Should().Contain("Clear");
                (await TestSolution.TextOfAsync(result.Solution, test.IdOf("ClaseC" + extension))).Should().Contain("Clear");
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task Case16_OneMemberInAFileNotSelected_KeepsTheWholeGroup(string language)
        {
            string extension = language == LanguageNames.CSharp ? ".cs" : ".vb";
            Dictionary<string, string> texts = await RunAsync(language, Hierarchy(language, string.Empty), Options(), "ClaseA" + extension, "ClaseB" + extension, "Programa" + extension);

            texts["ClaseA"].Should().Contain("Clear");
            texts["ClaseB"].Should().Contain("Clear");
        }

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task Case16_OneMemberInAFileWithErrors_KeepsTheWholeGroup(string language)
        {
            bool cs = language == LanguageNames.CSharp;
            (string Name, string Code)[] files = Hierarchy(language, string.Empty);
            files[2].Code = cs
                ? files[2].Code.Replace("    public override void Clear() { Valor = 0; }", "    public override void Clear() { Valor = 0; }\n    public void Roto() { NoExiste(); }")
                : files[2].Code.Replace("    Public Overrides Sub Clear()", "    Public Sub Roto()\n        NoExiste()\n    End Sub\n\n    Public Overrides Sub Clear()");

            using TestSolution test = TestSolution.Create(language, files);
            UnusedCodeResult result = await RemoveAsync(test, Options());
            string extension = cs ? ".cs" : ".vb";

            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("ClaseA" + extension))).Should().Contain("Clear");
            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("ClaseB" + extension))).Should().Contain("Clear");
        }

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task Case17_ParentAndChildrenInDifferentProjects_GoTogether(string language)
        {
            (string Name, string Code)[] files = Hierarchy(language, string.Empty);
            using TestSolution test = new TestSolution();
            ProjectId baseProject = test.AddProject("Base", language, new[] { files[0] });
            test.AddProject("Hijas", language, files.Skip(1).ToArray(), references: new[] { baseProject });

            UnusedCodeResult result = await RemoveAsync(test, Options());
            string extension = language == LanguageNames.CSharp ? ".cs" : ".vb";

            (await ErrorsAsync(result.Solution)).Should().BeEmpty();
            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("ClaseA" + extension))).Should().NotContain("Clear");
            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("ClaseB" + extension))).Should().NotContain("Clear");
            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("ClaseC" + extension))).Should().NotContain("Clear");
        }

        [Fact]
        public async Task Case9_EachRemovedMethodCountsOnce()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp, Hierarchy(LanguageNames.CSharp, string.Empty));
            UnusedCodeResult result = await RemoveAsync(test, Options());

            result.RemovedMethods.Should().Be(3);
            result.UndoneRemovals.Should().Be(0);
        }

        [Fact]
        public async Task GroupThatBreaksTheBuild_IsUndoneAsAWhole_EvenWhenTheErrorNamesOnlyOneMember()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp, Hierarchy(LanguageNames.CSharp, "b.Clear();"));
            UnusedCodeRemover remover = new UnusedCodeRemover(new MarkupIdentifierIndex(), new SolutionNameIndex(), new IUnusedCodeFinder[] { new GroupFinder("Clear", "ClaseB") });

            UnusedCodeResult result = await remover.RemoveAsync(test.Solution, test.Solution.Projects.Single().DocumentIds, Options());

            result.UndoneRemovals.Should().Be(1);
            (await ErrorsAsync(result.Solution)).Should().BeEmpty();
            foreach (string name in new[] { "ClaseA.cs", "ClaseB.cs", "ClaseC.cs" })
            {
                (await TestSolution.TextOfAsync(result.Solution, test.IdOf(name))).Should().Contain("void Clear()", name);
            }
        }

        /// <summary>A wrong finder: proposes every method with the name as one group; only the one in the named class reports the name.</summary>
        private sealed class GroupFinder : IUnusedCodeFinder
        {
            private readonly string _methodName;
            private readonly string _namedClass;

            public GroupFinder(string methodName, string namedClass)
            {
                _methodName = methodName;
                _namedClass = namedClass;
            }

            public bool IsEnabled(SweepOptions options) => true;

            public Task<IReadOnlyList<Removal>> FindAsync(Document document, SemanticModel model, SyntaxNode root, CycleContext context, CancellationToken cancellationToken)
            {
                List<Removal> removals = root.DescendantNodes()
                    .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>()
                    .Where(m => m.Identifier.ValueText == _methodName)
                    .Select(m => new Removal("group|" + _methodName, RemovalKind.Method, m, document.Name.StartsWith(_namedClass, StringComparison.Ordinal) ? new[] { _methodName } : Array.Empty<string>())
                    {
                        ElementKey = "element|" + document.Name
                    })
                    .Where(r => !context.BlockedKeys.Contains(r.Key))
                    .ToList();
                return Task.FromResult<IReadOnlyList<Removal>>(removals);
            }
        }
    }
}
