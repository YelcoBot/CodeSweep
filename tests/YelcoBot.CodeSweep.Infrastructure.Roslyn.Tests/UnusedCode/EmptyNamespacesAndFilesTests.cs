using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Microsoft.CodeAnalysis.VisualBasic;
using Xunit;
using YelcoBot.CodeSweep.Domain.Options;
using YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode;
using static YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode.UnusedCodeTest;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode
{
    /// <summary>
    /// "Cleanup of what is left empty": empty namespaces are removed and the selected files left with nothing useful
    /// are listed for deletion (the phase never deletes them). Both options are on by default and only run with the
    /// main switch on.
    /// </summary>
    public class EmptyNamespacesAndFilesTests
    {
        private const string Folder = @"C:\CodeSweepTests\App";

        private const string RNCargo = @"Namespace General
    ''' <summary>
    ''' Cargo
    ''' </summary>
    ''' <remarks></remarks>
    Public Class RNCargo
    End Class
End Namespace
";

        /// <summary>The main switch on and only the two new options, as given.</summary>
        private static SweepOptions Only(bool namespaces, bool files) => new SweepOptions
        {
            EnableUnusedCode = true,
            EnableRemoveEmptyNamespaces = namespaces,
            EnableDeleteEmptyFiles = files
        };

        private static SweepOptions PublicTypes(bool namespaces = true, bool files = true)
        {
            SweepOptions options = Only(namespaces, files);
            options.EnableRemoveUnusedTypes = true;
            options.UnusedMethodsIncludePublic = true;
            return options;
        }

        private static TestSolution Create(string language, params (string Name, string Code)[] files)
        {
            TestSolution test = new TestSolution();
            test.AddProject("App", language, files, Folder);
            return test;
        }

        private static async Task<string> TextAsync(UnusedCodeResult result, TestSolution test, string name) => await TestSolution.TextOfAsync(result.Solution, test.IdOf(name));

        [Fact]
        public void BothOptions_AreOnByDefault_AndRunOnlyWithTheMainSwitch()
        {
            SweepOptions defaults = new SweepOptions();

            defaults.EnableRemoveEmptyNamespaces.Should().BeTrue();
            defaults.EnableDeleteEmptyFiles.Should().BeTrue();
            defaults.IsUnusedCodePhaseEnabled.Should().BeFalse();
            defaults.IsEmptyFileDeletionEnabled.Should().BeFalse();
            new SweepOptions { EnableUnusedCode = true }.IsUnusedCodePhaseEnabled.Should().BeTrue();
            new SweepOptions { EnableUnusedCode = true }.WithoutFileDeletion().IsEmptyFileDeletionEnabled.Should().BeFalse();
        }

        [Fact]
        public async Task RNCargo_RemovesTheClass_ThenTheNamespace_AndListsTheFile()
        {
            using TestSolution test = Create(LanguageNames.VisualBasic, ("RNCargo.vb", RNCargo));

            UnusedCodeResult result = await RemoveAsync(test, PublicTypes());

            (await TextAsync(result, test, "RNCargo.vb")).Trim().Should().BeEmpty();
            result.RemovedTypes.Should().Be(1);
            result.RemovedNamespaces.Should().Be(1);
            result.FilesWithoutTypes.Should().Equal(test.PathOf("RNCargo.vb"));
            result.EmptyFiles.Should().Equal(test.PathOf("RNCargo.vb"));
            (await ErrorsAsync(result.Solution)).Should().BeEmpty();
        }

        [Fact]
        public async Task RNCargo_WithBothOptionsOff_LeavesTheEmptyNamespace_AsBefore()
        {
            using TestSolution test = Create(LanguageNames.VisualBasic, ("RNCargo.vb", RNCargo));

            UnusedCodeResult result = await RemoveAsync(test, PublicTypes(namespaces: false, files: false));

            (await TextAsync(result, test, "RNCargo.vb")).Should().Be("Namespace General\nEnd Namespace\n");
            result.RemovedNamespaces.Should().Be(0);
            result.EmptyFiles.Should().BeEmpty();
            result.FilesWithoutTypes.Should().Equal(test.PathOf("RNCargo.vb"));
        }

        [Fact]
        public async Task MainSwitchOff_WithBothOptionsOn_ChangesNothing()
        {
            using TestSolution test = Create(LanguageNames.CSharp, ("Empty.cs", "using System;\n\nnamespace A\n{\n}\n"));
            SweepOptions options = Only(true, true);
            options.EnableUnusedCode = false;

            UnusedCodeResult result = await RemoveAsync(test, options);

            (await TextAsync(result, test, "Empty.cs")).Should().Be("using System;\n\nnamespace A\n{\n}\n");
            result.EmptyFiles.Should().BeEmpty();
        }

        [Theory]
        [InlineData(LanguageNames.CSharp, "Empty.cs", "using System;\n\nnamespace A\n{\n}\n", "using System;\n")]
        [InlineData(LanguageNames.VisualBasic, "Empty.vb", "Imports System\n\nNamespace A\nEnd Namespace\n", "Imports System\n")]
        public async Task AlreadyEmptyNamespace_IsRemoved_WithOnlyItsOptionOn(string language, string file, string code, string expected)
        {
            using TestSolution test = Create(language, (file, code));

            UnusedCodeResult result = await RemoveAsync(test, Only(namespaces: true, files: false));

            (await TextAsync(result, test, file)).Should().Be(expected);
            result.RemovedNamespaces.Should().Be(1);
            result.EmptyFiles.Should().BeEmpty("the file option is off");
        }

        [Theory]
        [InlineData(LanguageNames.CSharp, "Usings.cs", "using System;\nusing System.Text;\n")]
        [InlineData(LanguageNames.VisualBasic, "Imports.vb", "Option Strict On\nImports System\n")]
        public async Task AlreadyEmptyFile_IsListed_WithOnlyItsOptionOn(string language, string file, string code)
        {
            using TestSolution test = Create(language, (file, code));

            UnusedCodeResult result = await RemoveAsync(test, Only(namespaces: false, files: true));

            result.EmptyFiles.Should().Equal(test.PathOf(file));
            (await TextAsync(result, test, file)).Should().Be(code);
        }

        [Theory]
        [InlineData(LanguageNames.CSharp, "Nested.cs", "namespace A\n{\n    namespace B\n    {\n    }\n}\n")]
        [InlineData(LanguageNames.CSharp, "Dotted.cs", "namespace A.B\n{\n}\n")]
        [InlineData(LanguageNames.VisualBasic, "Nested.vb", "Namespace A\n    Namespace B\n    End Namespace\nEnd Namespace\n")]
        public async Task NestedEmptyNamespaces_GoTogether(string language, string file, string code)
        {
            using TestSolution test = Create(language, (file, code));

            UnusedCodeResult result = await RemoveAsync(test, Only(true, true));

            (await TextAsync(result, test, file)).Trim().Should().BeEmpty();
            result.RemovedNamespaces.Should().Be(code.Contains("A.B") ? 1 : 2);
            result.EmptyFiles.Should().Equal(test.PathOf(file));
        }

        [Fact]
        public async Task OuterNamespace_StaysWhenAnInnerOneHasContent()
        {
            const string Code = "namespace A\n{\n    namespace Empty\n    {\n    }\n\n    namespace B\n    {\n        public class C { }\n    }\n}\n";
            using TestSolution test = Create(LanguageNames.CSharp, ("Mixed.cs", Code));

            UnusedCodeResult result = await RemoveAsync(test, Only(true, true));

            string text = await TextAsync(result, test, "Mixed.cs");
            text.Should().NotContain("Empty").And.Contain("namespace A").And.Contain("public class C");
            result.RemovedNamespaces.Should().Be(1);
            result.EmptyFiles.Should().BeEmpty();
        }

        [Theory]
        [InlineData(LanguageNames.CSharp, "If.cs", "namespace A\n{\n#if NEVER\n    public class Hidden { }\n#endif\n}\n")]
        [InlineData(LanguageNames.CSharp, "Comment.cs", "namespace A\n{\n    // TODO: the A types go here\n}\n")]
        [InlineData(LanguageNames.CSharp, "Region.cs", "namespace A\n{\n    #region Types\n    #endregion\n}\n")]
        [InlineData(LanguageNames.CSharp, "Extern.cs", "namespace A\n{\n    extern alias Other;\n}\n")]
        [InlineData(LanguageNames.VisualBasic, "If.vb", "Namespace A\n#If NEVER Then\n    Public Class Hidden\n    End Class\n#End If\nEnd Namespace\n")]
        [InlineData(LanguageNames.VisualBasic, "Comment.vb", "Namespace A\n    ' The A types go here\nEnd Namespace\n")]
        public async Task NamespaceWithDirectivesOrComments_IsKept_AndTheFileToo(string language, string file, string code)
        {
            using TestSolution test = Create(language, (file, code));

            UnusedCodeResult result = await RemoveAsync(test, Only(true, true));

            (await TextAsync(result, test, file)).Should().Be(code);
            result.RemovedNamespaces.Should().Be(0);
            result.EmptyFiles.Should().BeEmpty();
        }

        [Theory]
        [InlineData(LanguageNames.CSharp, "Empty.cs", "namespace A\n{\n}\n", "User.cs", "using A;\n\npublic class User { }\n")]
        [InlineData(LanguageNames.VisualBasic, "Empty.vb", "Namespace A\nEnd Namespace\n", "User.vb", "Imports A\n\nPublic Class User\nEnd Class\n")]
        public async Task LastDeclaration_OfAnImportedNamespace_IsKept(string language, string file, string code, string userFile, string userCode)
        {
            using TestSolution test = Create(language, (file, code), (userFile, userCode));

            UnusedCodeResult result = await RemoveAsync(test, Only(true, true));

            (await TextAsync(result, test, file)).Should().Be(code);
            result.EmptyFiles.Should().BeEmpty();
        }

        [Fact]
        public async Task VbProjectImport_KeepsTheLastDeclaration()
        {
            using TestSolution test = Create(LanguageNames.VisualBasic, ("Empty.vb", "Namespace A\nEnd Namespace\n"));
            Project project = test.Solution.Projects.Single();
            VisualBasicCompilationOptions options = ((VisualBasicCompilationOptions)project.CompilationOptions!).WithGlobalImports(GlobalImport.Parse("A"));
            test.Workspace.TryApplyChanges(project.WithCompilationOptions(options).Solution).Should().BeTrue();

            UnusedCodeResult result = await RemoveAsync(test, Only(true, true));

            (await TextAsync(result, test, "Empty.vb")).Should().Be("Namespace A\nEnd Namespace\n");
        }

        [Theory]
        [InlineData(LanguageNames.CSharp, "Empty.cs", "namespace A\n{\n}\n", "Types.cs", "namespace A\n{\n    public class X { }\n}\n", "User.cs", "using A;\n\npublic class User { X x; }\n")]
        [InlineData(LanguageNames.VisualBasic, "Empty.vb", "Namespace A\nEnd Namespace\n", "Types.vb", "Namespace A\n    Public Class X\n    End Class\nEnd Namespace\n", "User.vb", "Imports A\n\nPublic Class User\n    Public F As X\nEnd Class\n")]
        public async Task EmptyBlock_OfANamespaceWithTypesInAnotherFile_IsRemoved(string language, string file, string code, string typesFile, string typesCode, string userFile, string userCode)
        {
            using TestSolution test = Create(language, (file, code), (typesFile, typesCode), (userFile, userCode));

            UnusedCodeResult result = await RemoveAsync(test, Only(true, true));

            (await TextAsync(result, test, file)).Trim().Should().BeEmpty();
            (await TextAsync(result, test, typesFile)).Should().Be(typesCode);
            result.EmptyFiles.Should().Equal(test.PathOf(file));
            (await ErrorsAsync(result.Solution)).Should().BeEmpty();
        }

        [Fact]
        public async Task FileScopedNamespace_IsRemoved()
        {
            using TestSolution test = Create(LanguageNames.CSharp, ("Scoped.cs", "using System;\n\nnamespace A;\n"));

            UnusedCodeResult result = await RemoveAsync(test, Only(true, true));

            (await TextAsync(result, test, "Scoped.cs")).Should().Be("using System;\n");
            result.EmptyFiles.Should().Equal(test.PathOf("Scoped.cs"));
        }

        [Fact]
        public async Task LicenseHeader_BeforeTheNamespace_Stays_AndTheFileIsStillEmpty()
        {
            using TestSolution test = Create(LanguageNames.CSharp, ("Header.cs", "// Copyright (c) Contoso.\n// Licensed under the MIT license.\n\nnamespace A\n{\n}\n"));

            UnusedCodeResult result = await RemoveAsync(test, Only(true, true));

            string text = await TextAsync(result, test, "Header.cs");
            text.Should().Contain("// Copyright (c) Contoso.").And.Contain("// Licensed under the MIT license.").And.NotContain("namespace");
            result.EmptyFiles.Should().Equal(test.PathOf("Header.cs"));
        }

        [Fact]
        public async Task EmptyNamespacesAllowed_WhenTheirOptionIsOff_ButOnlyIfTheBuildDoesNotNeedThem()
        {
            using TestSolution test = Create(LanguageNames.CSharp,
                ("Free.cs", "namespace Free\n{\n}\n"),
                ("Needed.cs", "namespace Needed\n{\n}\n"),
                ("User.cs", "using Needed;\n\npublic class User { }\n"));

            UnusedCodeResult result = await RemoveAsync(test, Only(namespaces: false, files: true));

            result.EmptyFiles.Should().Equal(test.PathOf("Free.cs"));
            (await TextAsync(result, test, "Free.cs")).Should().Be("namespace Free\n{\n}\n");
        }

        [Theory]
        [InlineData("class C { }")]
        [InlineData("System.Console.WriteLine(1);")]
        [InlineData("global using System;")]
        [InlineData("extern alias Other;")]
        [InlineData("[assembly: System.Reflection.AssemblyTitle(\"App\")]")]
        [InlineData("using System;\n#if DEBUG\n#endif\n")]
        [InlineData("using System;\n#region Empty\n#endregion\n")]
        [InlineData("#nullable enable\n")]
        [InlineData("using System;\n// class Old { }\n")]
        [InlineData("using System; // why\n")]
        [InlineData("using System;\n#if NEVER\nclass Old { }\n#endif\n")]
        [InlineData("/// <summary>Doc</summary>\nusing System;\n")]
        public void CSharpFile_WithSomethingUseful_IsNotEmpty(string code)
        {
            EmptyFiles.IsEmpty(CSharpSyntaxTree.ParseText(code).GetRoot(), allowEmptyNamespaces: true).Should().BeFalse();
        }

        [Theory]
        [InlineData("")]
        [InlineData("\n\n")]
        [InlineData("using System;\nusing Alias = System.Text.StringBuilder;\n")]
        [InlineData("// Copyright (c) Contoso.\n/* MIT */\nusing System;\n")]
        public void CSharpFile_WithOnlyUsingsOrHeader_IsEmpty(string code)
        {
            EmptyFiles.IsEmpty(CSharpSyntaxTree.ParseText(code).GetRoot(), allowEmptyNamespaces: false).Should().BeTrue();
        }

        [Theory]
        [InlineData("Public Class C\nEnd Class\n")]
        [InlineData("<Assembly: System.Reflection.AssemblyTitle(\"App\")>\n")]
        [InlineData("<Module: System.CLSCompliant(True)>\n")]
        [InlineData("Imports System\n#If DEBUG Then\n#End If\n")]
        [InlineData("Imports System\n' Public Class Old\n")]
        [InlineData("Namespace A\nEnd Namespace\n")]
        public void VbFile_WithSomethingUseful_IsNotEmpty(string code)
        {
            EmptyFiles.IsEmpty(VisualBasicSyntaxTree.ParseText(code).GetRoot(), allowEmptyNamespaces: false).Should().BeFalse();
        }

        [Theory]
        [InlineData("' Copyright (c) Contoso.\nOption Strict On\nOption Explicit On\nImports System\n")]
        [InlineData("Imports System\n")]
        public void VbFile_WithOnlyOptionsImportsOrHeader_IsEmpty(string code)
        {
            EmptyFiles.IsEmpty(VisualBasicSyntaxTree.ParseText(code).GetRoot(), allowEmptyNamespaces: false).Should().BeTrue();
        }

        [Theory]
        [InlineData(LanguageNames.CSharp, "Form1.Designer.cs")]
        [InlineData(LanguageNames.CSharp, "App.xaml.cs")]
        [InlineData(LanguageNames.CSharp, "Model.g.cs")]
        [InlineData(LanguageNames.VisualBasic, "Default.aspx.vb")]
        [InlineData(LanguageNames.VisualBasic, "Menu.ascx.vb")]
        [InlineData(LanguageNames.VisualBasic, "Resources.Designer.vb")]
        public async Task DesignerGeneratedOrCodeBehind_IsNeverListed(string language, string file)
        {
            string code = language == LanguageNames.CSharp ? "using System;\n" : "Imports System\n";
            using TestSolution test = Create(language, (file, code));

            UnusedCodeResult result = await RemoveAsync(test, Only(true, true));

            result.EmptyFiles.Should().BeEmpty();
        }

        [Fact]
        public async Task NotSelectedFile_IsNeverChangedNorListed()
        {
            using TestSolution test = Create(LanguageNames.CSharp,
                ("Selected.cs", "namespace A\n{\n}\n"),
                ("NotSelected.cs", "namespace B\n{\n}\n"));

            UnusedCodeResult result = await RemoveAsync(test, Only(true, true), "Selected.cs");

            (await TextAsync(result, test, "NotSelected.cs")).Should().Be("namespace B\n{\n}\n");
            result.EmptyFiles.Should().Equal(test.PathOf("Selected.cs"));
        }

        [Fact]
        public async Task FileLinkedFromOutsideTheProject_IsNeverListed()
        {
            using TestSolution test = Create(LanguageNames.CSharp, ("Inside.cs", "using System;\n"));
            ProjectId project = test.Solution.Projects.Single().Id;
            test.Workspace.AddDocument(DocumentInfo.Create(
                DocumentId.CreateNewId(project),
                "Shared.cs",
                loader: TextLoader.From(TextAndVersion.Create(SourceText.From("using System;\n"), VersionStamp.Default)),
                filePath: @"C:\CodeSweepTests\Shared\Shared.cs"));

            UnusedCodeResult result = await RemoveAsync(test, Only(true, true));

            result.EmptyFiles.Should().Equal(test.PathOf("Inside.cs"));
        }

        [Fact]
        public async Task FileOfAProjectWithoutPath_IsNeverListed()
        {
            using TestSolution test = TestSolution.Create(LanguageNames.CSharp, ("Loose.cs", "using System;\n"));

            UnusedCodeResult result = await RemoveAsync(test, Only(true, true));

            result.EmptyFiles.Should().BeEmpty();
        }

        [Fact]
        public async Task UnreferencedConstructors_AreKept()
        {
            const string Code = "namespace A\n{\n    public class Service\n    {\n        public Service() { }\n\n        internal Service(int value) { }\n    }\n\n    public class User\n    {\n        public Service Get() => null;\n    }\n}\n";
            using TestSolution test = Create(LanguageNames.CSharp, ("Service.cs", Code));
            SweepOptions options = Everything();
            options.EnableRemoveUnusedTypes = false;

            UnusedCodeResult result = await RemoveAsync(test, options);

            string text = await TextAsync(result, test, "Service.cs");
            text.Should().Contain("public Service() { }").And.Contain("internal Service(int value) { }");
        }

        [Fact]
        public async Task SecondRun_ChangesNothingElse()
        {
            using TestSolution test = Create(LanguageNames.VisualBasic, ("RNCargo.vb", RNCargo), ("Other.vb", "Namespace B\nEnd Namespace\n"));

            UnusedCodeResult first = await RemoveAsync(test, PublicTypes());
            test.Workspace.TryApplyChanges(first.Solution).Should().BeTrue();
            UnusedCodeResult second = await RemoveAsync(test, PublicTypes());

            (await TextAsync(second, test, "RNCargo.vb")).Should().Be(await TextAsync(first, test, "RNCargo.vb"));
            (await TextAsync(second, test, "Other.vb")).Should().Be(await TextAsync(first, test, "Other.vb"));
            second.RemovedTypes.Should().Be(0);
            second.RemovedNamespaces.Should().Be(0);
        }
    }
}
