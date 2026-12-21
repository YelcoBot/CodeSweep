namespace YelcoBot.CodeSweep.Domain.Selection
{
    /// <summary>Container selected in Solution Explorer (solution, project, folder).</summary>
    public sealed class SelectedContainer
    {
        public string Kind { get; }

        public string Name { get; }

        public IReadOnlyList<string> FilePaths { get; }

        public SelectedContainer(string kind, string name, IReadOnlyList<string> filePaths)
        {
            Kind = kind;
            Name = name;
            FilePaths = filePaths;
        }
    }

    /// <summary>What the Solution Explorer selection contains: loose files and containers.</summary>
    public sealed class SolutionExplorerSelectionInfo
    {
        /// <summary>Files selected directly (includes their children, e.g. Default.aspx → .aspx.cs / .designer.cs).</summary>
        public IReadOnlyList<string> SelectedFilePaths { get; }

        public IReadOnlyList<SelectedContainer> Containers { get; }

        public int SelectedFileCount => SelectedFilePaths.Count;

        /// <summary>There is at least one container (solution, solution folder, project or folder): confirmation is asked.</summary>
        public bool HasContainers => Containers.Count > 0;

        public SolutionExplorerSelectionInfo(IReadOnlyList<string> selectedFilePaths, IReadOnlyList<SelectedContainer> containers)
        {
            SelectedFilePaths = selectedFilePaths;
            Containers = containers;
        }
    }
}
