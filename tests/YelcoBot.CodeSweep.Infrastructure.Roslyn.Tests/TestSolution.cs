using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Microsoft.CodeAnalysis.VisualBasic;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests
{
    /// <summary>
    /// An in-memory solution for the tests: projects with C# or VB files that have a full path
    /// (under a fake folder, nothing is written to disk) so they behave like the files of a real solution.
    /// </summary>
    internal sealed class TestSolution : IDisposable
    {
        public const string Root = @"C:\CodeSweepTests\";

        public TestSolution()
        {
            Workspace = new AdhocWorkspace();
        }

        public AdhocWorkspace Workspace { get; }

        public Solution Solution => Workspace.CurrentSolution;

        public static TestSolution Create(string language, params (string Name, string Code)[] files)
        {
            TestSolution test = new TestSolution();
            test.AddProject("TestProject", language, files);
            return test;
        }

        /// <summary>Adds a project; <paramref name="defines"/> are its preprocessor symbols, <paramref name="references"/> the projects it uses.</summary>
        public ProjectId AddProject(
            string name,
            string language,
            (string Name, string Code)[] files,
            string? projectFolder = null,
            string[]? defines = null,
            ProjectId[]? references = null)
        {
            string extension = language == LanguageNames.CSharp ? ".cs" : ".vb";
            string? projectPath = projectFolder == null ? null : Path.Combine(projectFolder, name + (language == LanguageNames.CSharp ? ".csproj" : ".vbproj"));

            ParseOptions parseOptions = language == LanguageNames.CSharp
                ? new CSharpParseOptions(preprocessorSymbols: defines)
                : new VisualBasicParseOptions(preprocessorSymbols: (defines ?? Array.Empty<string>()).Select(d => new KeyValuePair<string, object>(d, true)));

            CompilationOptions compilationOptions = language == LanguageNames.CSharp
                ? new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
                : new VisualBasicCompilationOptions(OutputKind.DynamicallyLinkedLibrary);

            ProjectInfo info = ProjectInfo.Create(ProjectId.CreateNewId(), VersionStamp.Default, name, name, language, filePath: projectPath)
                .WithMetadataReferences(GetMetadataReferences())
                .WithParseOptions(parseOptions)
                .WithCompilationOptions(compilationOptions)
                .WithProjectReferences((references ?? Array.Empty<ProjectId>()).Select(r => new ProjectReference(r)));

            Project project = Workspace.AddProject(info);
            foreach ((string fileName, string code) in files)
            {
                string fullName = Path.HasExtension(fileName) ? fileName : fileName + extension;
                DocumentInfo document = DocumentInfo.Create(
                    DocumentId.CreateNewId(project.Id),
                    fullName,
                    loader: TextLoader.From(TextAndVersion.Create(SourceText.From(code), VersionStamp.Default)),
                    filePath: Path.Combine(projectFolder ?? Root, fullName));
                Workspace.AddDocument(document);
            }

            return project.Id;
        }

        public string PathOf(string fileName) => Solution.Projects.SelectMany(p => p.Documents).First(d => d.Name == fileName).FilePath!;

        public DocumentId IdOf(string fileName) => Solution.Projects.SelectMany(p => p.Documents).First(d => d.Name == fileName).Id;

        public static async Task<string> TextOfAsync(Solution solution, DocumentId id) => (await solution.GetDocument(id)!.GetTextAsync()).ToString();

        public void Dispose() => Workspace.Dispose();

        private static MetadataReference[] GetMetadataReferences()
        {
            string coreDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
            return new MetadataReference[]
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(Path.Combine(coreDir, "System.Runtime.dll")),
                MetadataReference.CreateFromFile(typeof(Microsoft.VisualBasic.CompilerServices.StandardModuleAttribute).Assembly.Location)
            };
        }
    }
}
