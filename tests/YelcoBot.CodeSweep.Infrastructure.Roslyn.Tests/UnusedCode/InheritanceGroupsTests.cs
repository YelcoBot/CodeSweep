using FluentAssertions;
using Microsoft.CodeAnalysis;
using Xunit;
using YelcoBot.CodeSweep.Domain.Options;
using YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode;
using static YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode.UnusedCodeTest;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode
{
    /// <summary>
    /// Types are evaluated by hierarchy: a use counts only for the type it binds to, and the types of a hierarchy that
    /// nothing outside them uses go together. Hierarchy: ClaseA (abstract) with the children ClaseB and ClaseC, and
    /// optionally the grandchildren ClaseD (from ClaseB) and ClaseE (from ClaseC). Each type is in its own file.
    /// </summary>
    public class InheritanceGroupsTests
    {
        private static readonly string[] AllClasses = { "ClaseA", "ClaseB", "ClaseC", "ClaseD", "ClaseE" };

        /// <summary>Public types and members, with the inheritance protection off unless given.</summary>
        private static SweepOptions TypeOptions(bool inheriting = false, bool attributed = true) => new SweepOptions
        {
            EnableUnusedCode = true,
            EnableRemoveUnusedTypes = true,
            UnusedMethodsIncludeInternal = true,
            UnusedMethodsIncludePublic = true,
            UnusedMethodsProtectInheritingTypes = inheriting,
            UnusedMethodsProtectAttributed = attributed
        };

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task Case1_NothingUsed_TheWholeHierarchyGoes(string language)
        {
            Hierarchy hierarchy = new Hierarchy(language);

            await hierarchy.AssertAsync(TypeOptions(), kept: new string[0], removed: new[] { "ClaseA", "ClaseB", "ClaseC" });
        }

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task Case1_WithAClassAttribute_GoesOnlyWithTheAttributeProtectionOff(string language)
        {
            Hierarchy hierarchy = new Hierarchy(language) { ChildAttribute = true };

            await hierarchy.AssertAsync(TypeOptions(attributed: false), kept: new string[0], removed: new[] { "ClaseA", "ClaseB", "ClaseC" });
            await hierarchy.AssertAsync(TypeOptions(), kept: new[] { "ClaseA", "ClaseB", "ClaseC" }, removed: new string[0]);
        }

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task Case2_ParentCallsAnAbstractMember_TheWholeHierarchyGoes(string language)
        {
            Hierarchy hierarchy = new Hierarchy(language) { ParentCallsClear = true };

            await hierarchy.AssertAsync(TypeOptions(), kept: new string[0], removed: new[] { "ClaseA", "ClaseB", "ClaseC" });
        }

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task Case3_OneChildUsed_ItAndItsParentStay_TheOtherChildGoes(string language)
        {
            Hierarchy hierarchy = new Hierarchy(language) { MainBody = Hierarchy.Statement(language, "UsesB") };

            await hierarchy.AssertAsync(TypeOptions(), kept: new[] { "ClaseA", "ClaseB" }, removed: new[] { "ClaseC" });
        }

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task Case4_OnlyTheParentUsed_ItStays_TheChildrenGo(string language)
        {
            Hierarchy hierarchy = new Hierarchy(language) { MainBody = Hierarchy.Statement(language, "UsesA") };

            await hierarchy.AssertAsync(TypeOptions(), kept: new[] { "ClaseA" }, removed: new[] { "ClaseB", "ClaseC" });
        }

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task Case5_ParentCreatesAChild_TheWholeHierarchyGoes(string language)
        {
            Hierarchy hierarchy = new Hierarchy(language) { ParentCreatesB = true };

            await hierarchy.AssertAsync(TypeOptions(), kept: new string[0], removed: new[] { "ClaseA", "ClaseB", "ClaseC" });
        }

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task Case6_InterfaceWithTwoImplementations_AllThreeGo(string language)
        {
            Hierarchy hierarchy = new Hierarchy(language) { Interface = true };

            await hierarchy.AssertAsync(TypeOptions(), kept: new string[0], removed: new[] { "ClaseA", "ClaseB", "ClaseC" });
        }

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task Case7_Grandchildren_NothingUsed_AllFiveGo(string language)
        {
            Hierarchy hierarchy = new Hierarchy(language) { Grandchildren = true };

            await hierarchy.AssertAsync(TypeOptions(), kept: new string[0], removed: AllClasses);
        }

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task Case7_Grandchildren_OnlyClaseDUsed_ItsLineStays(string language)
        {
            Hierarchy hierarchy = new Hierarchy(language) { Grandchildren = true, MainBody = Hierarchy.Statement(language, "UsesD") };

            await hierarchy.AssertAsync(TypeOptions(), kept: new[] { "ClaseA", "ClaseB", "ClaseD" }, removed: new[] { "ClaseC", "ClaseE" });
        }

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task Case8_InheritanceProtectionOn_NoChildGoes(string language)
        {
            Hierarchy hierarchy = new Hierarchy(language) { Grandchildren = true };

            await hierarchy.AssertAsync(TypeOptions(inheriting: true), kept: new[] { "ClaseA", "ClaseB", "ClaseC", "ClaseD", "ClaseE" }, removed: new string[0]);
        }

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task SingleChild_GoesAsBefore(string language)
        {
            Hierarchy hierarchy = new Hierarchy(language) { WithoutClaseC = true, MainBody = Hierarchy.Statement(language, "UsesA") };

            await hierarchy.AssertAsync(TypeOptions(), kept: new[] { "ClaseA" }, removed: new[] { "ClaseB" });
        }

        /// <summary>Builds the hierarchy in one project, one file per type plus Programa (it has Main, so it stays).</summary>
        internal sealed class Hierarchy
        {
            private readonly string _language;

            public Hierarchy(string language)
            {
                _language = language;
            }

            public bool ParentCallsClear { get; set; }

            public bool ParentCreatesB { get; set; }

            public bool Interface { get; set; }

            public bool Grandchildren { get; set; }

            public bool ChildAttribute { get; set; }

            public bool WithoutClaseC { get; set; }

            public string MainBody { get; set; } = string.Empty;

            private bool IsCSharp => _language == LanguageNames.CSharp;

            public static string Statement(string language, string what)
            {
                bool cs = language == LanguageNames.CSharp;
                return what switch
                {
                    "UsesA" => cs ? "ClaseA x = null; x.Clear();" : "Dim x As ClaseA = Nothing" + Environment.NewLine + "x.Clear()",
                    "UsesB" => cs ? "ClaseB x = new ClaseB(null); x.Clear();" : "Dim x As New ClaseB(Nothing)" + Environment.NewLine + "x.Clear()",
                    "UsesD" => cs ? "ClaseD x = new ClaseD(); x.Clear();" : "Dim x As New ClaseD()" + Environment.NewLine + "x.Clear()",
                    _ => throw new ArgumentOutOfRangeException(nameof(what))
                };
            }

            public (string Name, string Code)[] Files()
            {
                List<(string, string)> files = new List<(string, string)>
                {
                    ("ClaseA", Parent()),
                    ("ClaseB", Child("ClaseB")),
                    ("Programa", Program())
                };

                if (!WithoutClaseC)
                {
                    files.Add(("ClaseC", Child("ClaseC")));
                }

                if (Grandchildren)
                {
                    files.Add(("ClaseD", Grandchild("ClaseD", "ClaseB")));
                    files.Add(("ClaseE", Grandchild("ClaseE", "ClaseC")));
                }

                return files.ToArray();
            }

            /// <summary>Runs the phase on every file and checks which classes are left; the result must build.</summary>
            public async Task AssertAsync(SweepOptions options, string[] kept, string[] removed)
            {
                using TestSolution test = TestSolution.Create(_language, Files());
                UnusedCodeResult result = await RemoveAsync(test, options);
                string extension = IsCSharp ? ".cs" : ".vb";

                foreach (string name in kept)
                {
                    (await TestSolution.TextOfAsync(result.Solution, test.IdOf(name + extension))).Should().ContainEquivalentOf("class " + name, name + " should stay");
                }

                foreach (string name in removed)
                {
                    (await TestSolution.TextOfAsync(result.Solution, test.IdOf(name + extension))).Should().NotContainEquivalentOf("class " + name, name + " should go");
                }

                (await TestSolution.TextOfAsync(result.Solution, test.IdOf("Programa" + extension))).Should().ContainEquivalentOf("class Programa");
                (await ErrorsAsync(result.Solution)).Should().BeEmpty();
            }

            private string Parent()
            {
                if (IsCSharp)
                {
                    string kind = Interface ? "interface" : "abstract class";
                    string members = Interface
                        ? "    int Valor { get; set; }\n    void Clear();\n"
                        : "    public abstract int Valor { get; set; }\n    public abstract void Clear();\n";
                    string calls = ParentCallsClear ? "    protected ClaseA() { Clear(); }\n" : string.Empty;
                    string creates = ParentCreatesB ? "    public static ClaseA Crear() { return new ClaseB(null); }\n" : string.Empty;
                    return "public " + kind + " ClaseA\n{\n" + members + calls + creates + "}\n";
                }

                if (Interface)
                    return "Public Interface ClaseA\n    Property Valor() As Integer\n    Sub Clear()\nEnd Interface\n";

                string vbCalls = ParentCallsClear ? "    Public Sub New()\n        Clear()\n    End Sub\n" : string.Empty;
                string vbCreates = ParentCreatesB ? "    Public Shared Function Crear() As ClaseA\n        Return New ClaseB(Nothing)\n    End Function\n" : string.Empty;
                return "Public MustInherit Class ClaseA\n    MustOverride Property Valor() As Integer\n    MustOverride Sub Clear()\n" + vbCalls + vbCreates + "End Class\n";
            }

            private string Child(string name)
            {
                if (IsCSharp)
                {
                    string modifier = Interface ? "virtual" : "override";
                    string attribute = ChildAttribute ? "[System.Serializable]\n" : string.Empty;
                    return "using System.Collections;\n" + attribute
                        + "public class " + name + " : ClaseA\n{\n"
                        + "    protected int _valor;\n"
                        + "    public " + modifier + " int Valor { get { return _valor; } set { _valor = value; } }\n"
                        + "    public " + name + "(IDictionary dicc) { Valor = int.Parse(dicc[\"valor\"].ToString()); }\n"
                        + "    public " + modifier + " void Clear() { Valor = 0; }\n"
                        + "}\n";
                }

                string vbAttribute = ChildAttribute ? "<System.Serializable>\n" : string.Empty;
                string relation = Interface ? "    Implements ClaseA\n" : "    Inherits ClaseA\n";
                string propertyModifier = Interface ? "Overridable" : "Overrides";
                string valorImplements = Interface ? " Implements ClaseA.Valor" : string.Empty;
                string clearImplements = Interface ? " Implements ClaseA.Clear" : string.Empty;
                return "Imports System.Collections\n\n" + vbAttribute
                    + "Public Class " + name + "\n" + relation + "\n"
                    + "    Protected _valor As Integer\n"
                    + "    Public " + propertyModifier + " Property Valor() As Integer" + valorImplements + "\n"
                    + "        Get\n            Return _valor\n        End Get\n"
                    + "        Set(ByVal value As Integer)\n            _valor = value\n        End Set\n"
                    + "    End Property\n\n"
                    + "    Public Sub New(ByVal dicc As IDictionary)\n        Valor = Integer.Parse(dicc(\"valor\").ToString)\n    End Sub\n\n"
                    + "    Public " + propertyModifier + " Sub Clear()" + clearImplements + "\n        Valor = Nothing\n    End Sub\n"
                    + "End Class\n";
            }

            private string Grandchild(string name, string parent)
            {
                if (IsCSharp)
                {
                    return "public class " + name + " : " + parent + "\n{\n"
                        + "    public " + name + "() : base(null) { }\n"
                        + "    public override int Valor { get { return 1; } set { } }\n"
                        + "    public override void Clear() { }\n"
                        + "}\n";
                }

                return "Public Class " + name + "\n    Inherits " + parent + "\n\n"
                    + "    Public Sub New()\n        MyBase.New(Nothing)\n    End Sub\n\n"
                    + "    Public Overrides Property Valor() As Integer\n        Get\n            Return 1\n        End Get\n        Set(ByVal value As Integer)\n        End Set\n    End Property\n\n"
                    + "    Public Overrides Sub Clear()\n    End Sub\n"
                    + "End Class\n";
            }

            private string Program()
            {
                if (IsCSharp)
                    return "public class Programa\n{\n    public static void Main()\n    {\n        " + MainBody + "\n    }\n}\n";

                return "Public Class Programa\n    Public Shared Sub Main()\n        " + MainBody.Replace(Environment.NewLine, "\n        ") + "\n    End Sub\nEnd Class\n";
            }
        }
    }
}
