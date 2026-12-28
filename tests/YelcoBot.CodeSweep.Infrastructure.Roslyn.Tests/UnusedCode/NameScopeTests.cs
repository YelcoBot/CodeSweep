using FluentAssertions;
using Microsoft.CodeAnalysis;
using Xunit;
using YelcoBot.CodeSweep.Domain.Options;
using YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode;
using static YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode.UnusedCodeTest;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode
{
    /// <summary>
    /// A name protects an element only in the projects that can use it: its own project and the ones that depend on
    /// it (by project or by DLL), plus those that name its type in full. Solution: module A (A.Entidades &lt;- A.Negocio
    /// &lt;- A.Web), module B (B.Web, no reference to A) and Base, referenced by all of them.
    /// </summary>
    public class NameScopeTests
    {
        /// <summary>Where the name of the element is written.</summary>
        public enum Place
        {
            BWebAspx,
            AWebAspx,
            BWebString,
            ANegocioString
        }

        private static SweepOptions Options(bool types = true, bool methods = true, bool members = true) => new SweepOptions
        {
            EnableUnusedCode = true,
            EnableRemoveUnusedTypes = types,
            EnableRemoveUnusedMethods = methods,
            EnableRemoveUnusedMembers = members,
            UnusedMethodsIncludeInternal = true,
            UnusedMethodsIncludePublic = true
        };

        [Theory]
        [InlineData(LanguageNames.CSharp, Place.BWebAspx, false)]
        [InlineData(LanguageNames.CSharp, Place.AWebAspx, true)]
        [InlineData(LanguageNames.CSharp, Place.BWebString, false)]
        [InlineData(LanguageNames.CSharp, Place.ANegocioString, true)]
        [InlineData(LanguageNames.VisualBasic, Place.BWebAspx, false)]
        [InlineData(LanguageNames.VisualBasic, Place.AWebAspx, true)]
        [InlineData(LanguageNames.VisualBasic, Place.BWebString, false)]
        [InlineData(LanguageNames.VisualBasic, Place.ANegocioString, true)]
        public async Task Type_IsKeptOnlyWhenNamedInItsScope(string language, Place place, bool kept)
        {
            using Modules modules = new Modules(language);
            modules.Entidades = Code.Class(language, "A.Entidades", "Auditoria", string.Empty);
            modules.Write(place, "Auditoria");

            string result = await modules.CleanEntidadesAsync(Options());

            if (kept)
                result.Should().Contain("Auditoria");
            else
                result.Should().NotContain("Auditoria");
        }

        [Theory]
        [InlineData(LanguageNames.CSharp, Place.BWebAspx, false)]
        [InlineData(LanguageNames.CSharp, Place.AWebAspx, true)]
        [InlineData(LanguageNames.CSharp, Place.BWebString, false)]
        [InlineData(LanguageNames.CSharp, Place.ANegocioString, true)]
        [InlineData(LanguageNames.VisualBasic, Place.BWebAspx, false)]
        [InlineData(LanguageNames.VisualBasic, Place.AWebAspx, true)]
        [InlineData(LanguageNames.VisualBasic, Place.BWebString, false)]
        [InlineData(LanguageNames.VisualBasic, Place.ANegocioString, true)]
        public async Task MethodAndProperty_AreKeptOnlyWhenNamedInTheirScope(string language, Place place, bool kept)
        {
            using Modules modules = new Modules(language);
            modules.Entidades = Code.Class(language, "A.Entidades", "Servicio", Code.UsedMethodExportarAndTotal(language));
            modules.Negocio = Code.Caller(language, "A.Negocio", "new A.Entidades.Servicio().Usado()");
            modules.Write(place, "Exportar Total");

            string result = await modules.CleanEntidadesAsync(Options());

            result.Should().Contain("Usado");
            if (kept)
                result.Should().Contain("Exportar").And.Contain("Total");
            else
                result.Should().NotContain("Exportar").And.NotContain("Total");
        }

        [Theory]
        [InlineData(LanguageNames.CSharp, "config")]
        [InlineData(LanguageNames.CSharp, "string")]
        [InlineData(LanguageNames.VisualBasic, "config")]
        [InlineData(LanguageNames.VisualBasic, "string")]
        public async Task FullNameInAnotherModule_KeepsTheType(string language, string where)
        {
            using Modules modules = new Modules(language);
            modules.Entidades = Code.Class(language, "A.Entidades", "Auditoria", string.Empty);
            if (where == "config")
                modules.WriteFile("B.Web", "web.config", "<add type=\"A.Entidades.Auditoria, A.Entidades\" />");
            else
                modules.BWeb = Code.StringHolder(language, "B.Web", "A.Entidades.Auditoria");

            string result = await modules.CleanEntidadesAsync(Options());

            result.Should().Contain("Auditoria");
        }

        [Fact]
        public async Task FullNameInAnotherModule_KeepsTheMembersNamedThere()
        {
            using Modules modules = new Modules(LanguageNames.CSharp);
            modules.Entidades = Code.Class(LanguageNames.CSharp, "A.Entidades", "Servicio", Code.UsedMethodExportarAndTotal(LanguageNames.CSharp));
            modules.Negocio = Code.Caller(LanguageNames.CSharp, "A.Negocio", "new A.Entidades.Servicio().Usado()");
            modules.BWeb = Code.StringHolder(LanguageNames.CSharp, "B.Web", "A.Entidades.Servicio.Exportar");

            string result = await modules.CleanEntidadesAsync(Options());

            result.Should().Contain("Exportar").And.NotContain("Total");
        }

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task BaseType_NamedInAnyModule_IsKept(string language)
        {
            using Modules modules = new Modules(language);
            modules.Base = Code.Class(language, "Base", "Helper", string.Empty);
            modules.Write(Place.BWebAspx, "Helper");

            string result = await modules.CleanAsync(Options(), "Base");

            result.Should().Contain("Helper");
        }

        [Theory]
        [InlineData(LanguageNames.CSharp, true)]
        [InlineData(LanguageNames.CSharp, false)]
        [InlineData(LanguageNames.VisualBasic, true)]
        public async Task DllReferenceByPath_CountsAsDependency(string language, bool referenceTheDll)
        {
            using Modules modules = new Modules(language);
            modules.Entidades = Code.Class(language, "A.Entidades", "Auditoria", string.Empty) + "\n" + Code.Class(language, "A.Entidades", "Otra", string.Empty);
            modules.AWebReferencesNegocio = false;
            modules.AWeb = Code.StringHolder(language, "A.Web", "Auditoria");
            modules.ReferenceEntidadesDll = referenceTheDll;

            string result = await modules.CleanEntidadesAsync(Options());

            if (referenceTheDll)
                result.Should().Contain("Auditoria");
            else
                result.Should().NotContain("Auditoria");
        }

        [Theory]
        [InlineData(LanguageNames.CSharp, "B.Web", false)]
        [InlineData(LanguageNames.CSharp, "A.Negocio", true)]
        [InlineData(LanguageNames.VisualBasic, "B.Web", false)]
        [InlineData(LanguageNames.VisualBasic, "A.Negocio", true)]
        public async Task GenericArgument_ProtectsDataTypePropertiesOnlyInScope(string language, string project, bool kept)
        {
            using Modules modules = new Modules(language);
            modules.Entidades = Code.Class(language, "A.Entidades", "Auditoria", Code.UsedMethodAndUsuario(language))
                + "\n" + Code.Caller(language, "A.Entidades", "new Auditoria().Registrar()", "Registro");
            string list = Code.ListOf(language, project == "B.Web" ? "Auditoria" : "A.Entidades.Auditoria");
            if (project == "B.Web")
                modules.BWeb = Code.Class(language, "B.Web", "Auditoria", string.Empty) + "\n" + Code.Caller(language, "B.Web", list);
            else
                modules.Negocio = Code.Caller(language, "A.Negocio", list);

            string result = await modules.CleanEntidadesAsync(Options(types: false, methods: false));

            result.Should().Contain("Registrar");
            if (kept)
                result.Should().Contain("Usuario");
            else
                result.Should().NotContain("Usuario");
        }

        [Theory]
        [InlineData(LanguageNames.CSharp, "B.Web", false)]
        [InlineData(LanguageNames.CSharp, "A.Negocio", true)]
        [InlineData(LanguageNames.VisualBasic, "B.Web", false)]
        [InlineData(LanguageNames.VisualBasic, "A.Negocio", true)]
        public async Task InactiveIfCode_ProtectsOnlyInScope(string language, string project, bool kept)
        {
            using Modules modules = new Modules(language);
            modules.Entidades = Code.Class(language, "A.Entidades", "Auditoria", string.Empty);
            string code = Code.DisabledCode(language, project, "Auditoria");
            if (project == "B.Web")
                modules.BWeb = code;
            else
                modules.Negocio = code;

            string result = await modules.CleanEntidadesAsync(Options());

            if (kept)
                result.Should().Contain("Auditoria");
            else
                result.Should().NotContain("Auditoria");
        }

        [Theory]
        [InlineData(LanguageNames.CSharp, "B.Web", false)]
        [InlineData(LanguageNames.CSharp, "A.Negocio", true)]
        [InlineData(LanguageNames.VisualBasic, "B.Web", false)]
        [InlineData(LanguageNames.VisualBasic, "A.Negocio", true)]
        public async Task Cref_ProtectsOnlyInScope(string language, string project, bool kept)
        {
            using Modules modules = new Modules(language);
            modules.Entidades = Code.Class(language, "A.Entidades", "Auditoria", string.Empty);
            string code = Code.Cref(language, project, "Auditoria");
            if (project == "B.Web")
                modules.BWeb = code;
            else
                modules.Negocio = code;

            string result = await modules.CleanEntidadesAsync(Options());

            if (kept)
                result.Should().Contain("Auditoria");
            else
                result.Should().NotContain("Auditoria");
        }

        [Fact]
        public async Task NestedProjectFolders_MarkupCountsForTheDeepestProject()
        {
            string folder = NewFolder();
            try
            {
                string inner = Path.Combine(folder, "Inner");
                Directory.CreateDirectory(inner);
                File.WriteAllText(Path.Combine(inner, "Page.aspx"), "<asp:Label Text=\"Gadget\" runat=\"server\" />");
                File.WriteAllText(Path.Combine(folder, "Main.aspx"), "<asp:Label Text=\"Widget\" runat=\"server\" />");

                using TestSolution test = new TestSolution();
                test.AddProject("Outer", LanguageNames.CSharp, new[] { ("Outer.cs", "namespace Outer { public class Gadget { } public class Widget { } }") }, folder);
                test.AddProject("Inner", LanguageNames.CSharp, new[] { ("Inner.cs", "namespace Inner { public class Page { } }") }, inner);

                UnusedCodeResult result = await RemoveAsync(test, Options(), "Outer.cs");
                string outer = await TestSolution.TextOfAsync(result.Solution, test.IdOf("Outer.cs"));

                outer.Should().Contain("Widget", "Main.aspx is in the folder of Outer").And.NotContain("Gadget", "Page.aspx belongs to Inner, which does not reference Outer");
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        [Fact]
        public async Task LinkedFile_UsesTheUnionOfTheScopes()
        {
            using TestSolution test = new TestSolution();
            test.AddProject("A.Entidades", LanguageNames.CSharp, new[] { ("Shared.cs", "namespace Shared { public class Linked { } }"), ("Own.cs", "namespace A.Entidades { public class Solo { } }") });
            ProjectId b = test.AddProject("B.Web", LanguageNames.CSharp, new[] { ("Page.cs", "namespace B.Web { public class Page { public string N() => \"Linked Solo\"; } }") });
            string sharedPath = test.PathOf("Shared.cs");
            Solution solution = test.Solution.AddDocument(DocumentId.CreateNewId(b), "Shared.cs", "namespace Shared { public class Linked { } }", filePath: sharedPath);

            List<DocumentId> selected = solution.GetDocumentIdsWithFilePath(sharedPath).Append(test.IdOf("Own.cs")).ToList();
            UnusedCodeResult result = await CreateRemover().RemoveAsync(solution, selected, Options());

            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("Shared.cs"))).Should().Contain("Linked", "the copy in B.Web puts B.Web in its scope");
            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("Own.cs"))).Should().NotContain("Solo");
        }

        private static string NewFolder()
        {
            string folder = Path.Combine(Path.GetTempPath(), "CodeSweepTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            return folder;
        }

        /// <summary>The five projects, each in its own folder on disk (markup files are read from there).</summary>
        private sealed class Modules : IDisposable
        {
            private readonly string _language;
            private readonly string _folder = NewFolder();

            public Modules(string language)
            {
                _language = language;
            }

            public string Base { get; set; } = string.Empty;

            public string Entidades { get; set; } = string.Empty;

            public string Negocio { get; set; } = string.Empty;

            public string AWeb { get; set; } = string.Empty;

            public string BWeb { get; set; } = string.Empty;

            public bool AWebReferencesNegocio { get; set; } = true;

            public bool ReferenceEntidadesDll { get; set; }

            private string Extension => _language == LanguageNames.CSharp ? ".cs" : ".vb";

            public void Write(Place place, string words)
            {
                switch (place)
                {
                    case Place.BWebAspx:
                        WriteFile("B.Web", "Default.aspx", "<asp:Label Text=\"" + words + "\" runat=\"server\" />");
                        break;
                    case Place.AWebAspx:
                        WriteFile("A.Web", "Default.aspx", "<asp:Label Text=\"" + words + "\" runat=\"server\" />");
                        break;
                    case Place.BWebString:
                        BWeb += Code.StringHolder(_language, "B.Web", words);
                        break;
                    case Place.ANegocioString:
                        Negocio += Code.StringHolder(_language, "A.Negocio", words);
                        break;
                }
            }

            public void WriteFile(string project, string name, string content)
            {
                string folder = Path.Combine(_folder, project);
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, name), content);
            }

            public Task<string> CleanEntidadesAsync(SweepOptions options) => CleanAsync(options, "Entidades");

            public async Task<string> CleanAsync(SweepOptions options, string file)
            {
                using TestSolution test = new TestSolution();
                ProjectId baseProject = Add(test, "Base", "Base", Base);
                ProjectId entidades = Add(test, "A.Entidades", "Entidades", Entidades, baseProject);
                ProjectId negocio = Add(test, "A.Negocio", "Negocio", Negocio, baseProject, entidades);
                ProjectId aWeb = AWebReferencesNegocio ? Add(test, "A.Web", "AWeb", AWeb, baseProject, negocio) : Add(test, "A.Web", "AWeb", AWeb, baseProject);
                Add(test, "B.Web", "BWeb", BWeb, baseProject);

                Solution solution = test.Solution;
                if (ReferenceEntidadesDll)
                {
                    string dll = Path.Combine(_folder, "lib", "A.Entidades.dll");
                    Directory.CreateDirectory(Path.GetDirectoryName(dll)!);
                    Compilation compilation = (await solution.GetProject(entidades)!.GetCompilationAsync())!;
                    compilation.Emit(dll).Success.Should().BeTrue();
                    solution = solution.AddMetadataReference(aWeb, MetadataReference.CreateFromFile(dll));
                }

                DocumentId target = solution.Projects.SelectMany(p => p.Documents).First(d => d.Name == file + Extension).Id;
                (await ErrorsAsync(solution)).Should().BeEmpty();
                UnusedCodeResult result = await CreateRemover().RemoveAsync(solution, new[] { target }, options);
                return await TestSolution.TextOfAsync(result.Solution, target);
            }

            public void Dispose() => Directory.Delete(_folder, recursive: true);

            private ProjectId Add(TestSolution test, string project, string file, string code, params ProjectId[] references)
            {
                string folder = Path.Combine(_folder, project);
                Directory.CreateDirectory(folder);
                return test.AddProject(project, _language, new[] { (file, code) }, folder, references: references);
            }
        }

        /// <summary>Small C# / VB snippets.</summary>
        private static class Code
        {
            private static bool IsCSharp(string language) => language == LanguageNames.CSharp;

            public static string Class(string language, string ns, string name, string body) => IsCSharp(language)
                ? $"namespace {ns}\n{{\n    public class {name}\n    {{\n{body}\n    }}\n}}\n"
                : $"Namespace {ns}\n    Public Class {name}\n{body}\n    End Class\nEnd Namespace\n";

            public static string StringHolder(string language, string ns, string text) => IsCSharp(language)
                ? $"namespace {ns}\n{{\n    public class Holder\n    {{\n        public string Text() => \"{text}\";\n    }}\n}}\n"
                : $"Namespace {ns}\n    Public Class Holder\n        Public Function Text() As String\n            Return \"{text}\"\n        End Function\n    End Class\nEnd Namespace\n";

            public static string Caller(string language, string ns, string expression, string name = "Caller") => IsCSharp(language)
                ? $"namespace {ns}\n{{\n    public class {name}\n    {{\n        public object Run() => {expression};\n    }}\n}}\n"
                : $"Namespace {ns}\n    Public Class {name}\n        Public Function Run() As Object\n            Return {ToVb(expression)}\n        End Function\n    End Class\nEnd Namespace\n";

            public static string UsedMethodExportarAndTotal(string language) => IsCSharp(language)
                ? "        public int Usado() => 1;\n        public void Exportar() { }\n        public int Total { get; set; }"
                : "        Public Function Usado() As Integer\n            Return 1\n        End Function\n\n        Public Sub Exportar()\n        End Sub\n\n        Public Property Total As Integer";

            public static string UsedMethodAndUsuario(string language) => IsCSharp(language)
                ? "        public int Registrar() => 1;\n        public string Usuario { get; set; }"
                : "        Public Function Registrar() As Integer\n            Return 1\n        End Function\n\n        Public Property Usuario As String";

            public static string ListOf(string language, string type) => IsCSharp(language)
                ? $"new System.Collections.Generic.List<{type}>()"
                : $"New System.Collections.Generic.List(Of {type})()";

            public static string DisabledCode(string language, string ns, string name) => IsCSharp(language)
                ? $"namespace {ns}\n{{\n    public class Holder\n    {{\n#if NEVER\n        object x = new {name}();\n#endif\n    }}\n}}\n"
                : $"Namespace {ns}\n    Public Class Holder\n#If NEVER Then\n        Dim x = New {name}()\n#End If\n    End Class\nEnd Namespace\n";

            public static string Cref(string language, string ns, string name) => IsCSharp(language)
                ? $"namespace {ns}\n{{\n    /// <summary>See <see cref=\"{name}\"/>.</summary>\n    public class Holder\n    {{\n    }}\n}}\n"
                : $"Namespace {ns}\n    ''' <summary>See <see cref=\"{name}\"/>.</summary>\n    Public Class Holder\n    End Class\nEnd Namespace\n";

            private static string ToVb(string expression) => expression.Replace("new ", "New ");
        }
    }
}
