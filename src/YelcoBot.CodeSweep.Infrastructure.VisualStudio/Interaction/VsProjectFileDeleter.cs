using System.IO;
using Community.VisualStudio.Toolkit;
using EnvDTE;
using EnvDTE80;
using Project = EnvDTE.Project;
using Microsoft.VisualBasic.FileIO;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using YelcoBot.CodeSweep.Application.Abstractions;
using YelcoBot.CodeSweep.Application.Localization;
using YelcoBot.CodeSweep.Domain.Results;

namespace YelcoBot.CodeSweep.Infrastructure.VisualStudio.Interaction
{
    /// <summary>
    /// Deletes files through the Visual Studio project system. The file goes to the Recycle Bin and then leaves its
    /// project: a classic .csproj / .vbproj loses its &lt;Compile Include&gt; (ProjectItem.Remove) and is saved right away,
    /// so the project file on disk no longer lists it. An SDK-style project
    /// (CPS) drops a file of its globs on its own; it is only removed from the project when the project file names it.
    /// An open editor of the file is closed without saving first.
    /// </summary>
    public class VsProjectFileDeleter : IProjectFileDeleter
    {
        private const string PhysicalFileKind = "{6BB5F8EE-4483-11D3-8BCF-00C04F8EC28C}";

        public async Task<IReadOnlyCollection<string>> GetUnsavedFilesAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            List<string> unsaved = new List<string>();
            IVsRunningDocumentTable4? table = await VS.GetServiceAsync<SVsRunningDocumentTable, IVsRunningDocumentTable4>();
            if (table == null)
                return unsaved;

            foreach (RunningDocumentInfo document in new RunningDocumentTable(ServiceProvider.GlobalProvider))
            {
                if (!string.IsNullOrEmpty(document.Moniker) && table.IsDocumentDirty(document.DocCookie))
                {
                    unsaved.Add(document.Moniker);
                }
            }

            return unsaved;
        }

        public async Task<IReadOnlyList<string>> FilterDeletableAsync(IReadOnlyList<string> filePaths)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            DTE2? dte = await VS.GetServiceAsync<DTE, DTE2>();
            List<string> deletable = new List<string>();
            if (dte == null)
                return deletable;

            foreach (string path in filePaths)
            {
                try
                {
                    if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0)
                        continue;

                    ProjectItem? item = dte.Solution.FindProjectItem(path);
                    if (item?.ContainingProject == null || HasDependents(item) || IsDependent(item) || IsLink(item))
                        continue;

                    deletable.Add(path);
                }
                catch (Exception ex)
                {
                    await ex.LogAsync();
                }
            }

            return deletable;
        }

        public async Task<IReadOnlyList<SweepFailure>> DeleteAsync(IReadOnlyList<string> filePaths)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            DTE2 dte = await VS.GetRequiredServiceAsync<DTE, DTE2>();
            IVsSolution solution = await VS.GetRequiredServiceAsync<SVsSolution, IVsSolution>();
            List<SweepFailure> failures = new List<SweepFailure>();
            Dictionary<string, (Project Project, string FirstFile)> changedProjects = new Dictionary<string, (Project, string)>(StringComparer.OrdinalIgnoreCase);

            foreach (string path in filePaths)
            {
                try
                {
                    ProjectItem? item = dte.Solution.FindProjectItem(path);
                    Project? project = item?.ContainingProject;
                    if (item == null || project == null)
                    {
                        failures.Add(new SweepFailure(path, Strings.FailureDeleteNotInProject));
                        continue;
                    }

                    bool isCps = IsCps(solution, project);
                    bool namedInProjectFile = !isCps || IsNamedInProjectFile(project, path);

                    CloseWithoutSaving(path);
                    FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);

                    if (namedInProjectFile)
                    {
                        item.Remove();
                        if (!changedProjects.ContainsKey(project.UniqueName))
                        {
                            changedProjects[project.UniqueName] = (project, path);
                        }
                    }
                }
                catch (Exception ex)
                {
                    failures.Add(new SweepFailure(path, Strings.Format(Strings.FailureDelete, ex.Message)));
                }
            }

            foreach ((Project project, string firstFile) in changedProjects.Values)
            {
                try
                {
                    project.Save();
                }
                catch (Exception ex)
                {
                    failures.Add(new SweepFailure(project.FullName ?? firstFile, Strings.Format(Strings.FailureDelete, ex.Message)));
                }
            }

            return failures;
        }

        private static bool HasDependents(ProjectItem item)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return item.ProjectItems != null && item.ProjectItems.Count > 0;
        }

        /// <summary>A file nested under another file (DependentUpon): Form1.Designer.vb under Form1.vb.</summary>
        private static bool IsDependent(ProjectItem item)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return item.Collection?.Parent is ProjectItem parent && string.Equals(parent.Kind, PhysicalFileKind, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsLink(ProjectItem item)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                return item.Properties?.Item("IsLink")?.Value is true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        private static bool IsCps(IVsSolution solution, Project project)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return solution.GetProjectOfUniqueName(project.UniqueName, out IVsHierarchy hierarchy) == VSConstants.S_OK
                && hierarchy != null
                && PackageUtilities.IsCapabilityMatch(hierarchy, "CPS");
        }

        /// <summary>An SDK-style project that lists the file itself (Include="…"), not only through its globs.</summary>
        private static bool IsNamedInProjectFile(Project project, string path)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string projectFile = project.FullName;
            if (string.IsNullOrEmpty(projectFile) || !File.Exists(projectFile))
                return false;

            string relative = MakeRelative(Path.GetDirectoryName(projectFile)!, path);
            string text = File.ReadAllText(projectFile);
            return text.IndexOf("Include=\"" + relative + "\"", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("Include=\"" + relative.Replace('\\', '/') + "\"", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string MakeRelative(string folder, string path)
        {
            string prefix = folder.TrimEnd('\\') + "\\";
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? path.Substring(prefix.Length) : path;
        }

        private static void CloseWithoutSaving(string path)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (VsShellUtilities.IsDocumentOpen(ServiceProvider.GlobalProvider, path, Guid.Empty, out _, out _, out IVsWindowFrame? frame) && frame != null)
            {
                frame.CloseFrame((uint)__FRAMECLOSE.FRAMECLOSE_NoSave);
            }
        }
    }
}
