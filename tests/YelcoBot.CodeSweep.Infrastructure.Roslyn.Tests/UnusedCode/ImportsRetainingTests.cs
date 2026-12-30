using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.VisualBasic;
using Xunit;
using YelcoBot.CodeSweep.Domain.Options;
using YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode;
using static YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode.UnusedCodeTest;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode
{
    /// <summary>
    /// The only type of a namespace is kept while something imports that namespace. An import in a selected file that no
    /// longer uses the namespace (its users are removed in the same cycle) does not keep it: it goes with the type.
    /// Imports in files that are not selected and VB project imports still keep it.
    /// </summary>
    public class ImportsRetainingTests
    {
        private static SweepOptions Options() => new SweepOptions
        {
            EnableUnusedCode = true,
            EnableRemoveUnusedTypes = true,
            UnusedMethodsIncludeInternal = true,
            UnusedMethodsIncludePublic = true,
            UnusedMethodsProtectInheritingTypes = false
        };

        private static (string, string)[] Files(string language)
        {
            return language == LanguageNames.CSharp
                ? new[]
                {
                    ("ClaseA", "namespace Modelo\n{\n    public abstract class ClaseA\n    {\n        public abstract void Clear();\n    }\n}\n"),
                    ("ClaseB", "// Hija de ClaseA\nusing System;\nusing Modelo;\n\nnamespace Hijas\n{\n    public class ClaseB : ClaseA\n    {\n        public override void Clear() { GC.KeepAlive(this); }\n    }\n}\n"),
                    ("Programa", "public class Programa\n{\n    public static void Main() { }\n}\n")
                }
                : new[]
                {
                    ("ClaseA", "Namespace Modelo\n    Public MustInherit Class ClaseA\n        MustOverride Sub Clear()\n    End Class\nEnd Namespace\n"),
                    ("ClaseB", "' Hija de ClaseA\nImports System\nImports Modelo\n\nNamespace Hijas\n    Public Class ClaseB\n        Inherits ClaseA\n\n        Public Overrides Sub Clear()\n            GC.KeepAlive(Me)\n        End Sub\n    End Class\nEnd Namespace\n"),
                    ("Programa", "Public Class Programa\n    Public Shared Sub Main()\n    End Sub\nEnd Class\n")
                };
        }

        private static string Ext(string language) => language == LanguageNames.CSharp ? ".cs" : ".vb";

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task Case18_ImportedOnlyByTheRemovedChild_ParentAndImportGo(string language)
        {
            using TestSolution test = TestSolution.Create(language, Files(language));
            UnusedCodeResult result = await RemoveAsync(test, Options());

            string parent = await TestSolution.TextOfAsync(result.Solution, test.IdOf("ClaseA" + Ext(language)));
            string child = await TestSolution.TextOfAsync(result.Solution, test.IdOf("ClaseB" + Ext(language)));

            parent.Should().NotContainEquivalentOf("class ClaseA");
            child.Should().NotContainEquivalentOf("class ClaseB").And.NotContain("Modelo").And.Contain("Hija de ClaseA").And.Contain("System");
            (await ErrorsAsync(result.Solution)).Should().BeEmpty();
        }

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task Case18_ChildAlreadyGone_TheLeftoverImportDoesNotKeepTheParent(string language)
        {
            (string Name, string Code)[] files = Files(language);
            files[1].Code = language == LanguageNames.CSharp
                ? "using Modelo;\n\nnamespace Hijas\n{\n    public class Otra { public static void Main() { } }\n}\n"
                : "Imports Modelo\n\nNamespace Hijas\n    Public Class Otra\n        Public Shared Sub Main()\n        End Sub\n    End Class\nEnd Namespace\n";
            using TestSolution test = TestSolution.Create(language, files);
            UnusedCodeResult result = await RemoveAsync(test, Options());

            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("ClaseA" + Ext(language)))).Should().NotContainEquivalentOf("class ClaseA");
            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("ClaseB" + Ext(language)))).Should().NotContain("Modelo").And.Contain("Otra");
            (await ErrorsAsync(result.Solution)).Should().BeEmpty();
        }

        [Theory]
        [InlineData(LanguageNames.CSharp)]
        [InlineData(LanguageNames.VisualBasic)]
        public async Task Case19_ImportedByAFileNotSelected_TheParentStays(string language)
        {
            (string Name, string Code)[] files = Files(language)
                .Append(("Otro", language == LanguageNames.CSharp ? "using Modelo;\npublic class Otro { }\n" : "Imports Modelo\nPublic Class Otro\nEnd Class\n"))
                .ToArray();
            using TestSolution test = TestSolution.Create(language, files);
            UnusedCodeResult result = await RemoveAsync(test, Options(), "ClaseA" + Ext(language), "ClaseB" + Ext(language), "Programa" + Ext(language));

            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("ClaseA" + Ext(language)))).Should().ContainEquivalentOf("class ClaseA");
            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("Otro" + Ext(language)))).Should().Contain("Modelo");
            (await ErrorsAsync(result.Solution)).Should().BeEmpty();
        }

        [Fact]
        public async Task Case19_ImportedByTheVisualBasicProject_TheParentStays()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.VisualBasic, Files(LanguageNames.VisualBasic));
            Project project = test.Solution.Projects.Single();
            VisualBasicCompilationOptions options = ((VisualBasicCompilationOptions)project.CompilationOptions!).WithGlobalImports(GlobalImport.Parse("Modelo"));
            Solution solution = test.Solution.WithProjectCompilationOptions(project.Id, options);

            UnusedCodeResult result = await CreateRemover().RemoveAsync(solution, project.DocumentIds, Options());

            (await TestSolution.TextOfAsync(result.Solution, test.IdOf("ClaseA.vb"))).Should().Contain("Class ClaseA");
            (await ErrorsAsync(result.Solution)).Should().BeEmpty();
        }
    }
}
