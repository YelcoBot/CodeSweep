using Community.VisualStudio.Toolkit;
using EnvDTE;
using EnvDTE80;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using YelcoBot.CodeSweep.Application.Abstractions;
using YelcoBot.CodeSweep.Application.Localization;
using YelcoBot.CodeSweep.Domain.Results;

namespace YelcoBot.CodeSweep.Infrastructure.VisualStudio.Editor
{
    /// <summary>
    /// Regenerates the Web Forms .designer.cs files with the VS "Convert to Web Application" command
    /// (right click on an .aspx of a Web Application project). There is no public API for this:
    /// the files are selected in Solution Explorer and the command runs once per project.
    /// </summary>
    public class VsWebFormsDesignerGenerator : IWebFormsDesignerGenerator
    {
        private const string ConvertToWebApplicationCommand = "Project.ConverttoWebApplication";

        public async Task<IReadOnlyList<SweepFailure>> RegenerateAsync(IReadOnlyList<string> filePaths, CancellationToken cancellationToken = default)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            List<SweepFailure> failures = new List<SweepFailure>();
            DTE2 dte = await VS.GetRequiredServiceAsync<DTE, DTE2>();
            IVsUIHierarchyWindow? solutionExplorer = VsShellUtilities.GetUIHierarchyWindow(
                ServiceProvider.GlobalProvider, VSConstants.StandardToolWindows.SolutionExplorer);

            if (solutionExplorer == null)
            {
                failures.Add(new SweepFailure("(designer)", Strings.DesignerNoSolutionExplorer));
                return failures;
            }

            List<(string Path, IVsUIHierarchy Hierarchy, uint ItemId)> items = new();
            foreach (string filePath in filePaths)
            {
                PhysicalFile? file = await PhysicalFile.FromFileAsync(filePath);
                if (file == null)
                {
                    failures.Add(new SweepFailure(filePath, Strings.DesignerNotInSolution));
                    continue;
                }

                file.GetItemInfo(out IVsHierarchy hierarchy, out uint itemId, out _);
                if (hierarchy is IVsUIHierarchy uiHierarchy)
                {
                    items.Add((filePath, uiHierarchy, itemId));
                }
            }

            foreach (IGrouping<IVsUIHierarchy, (string Path, IVsUIHierarchy Hierarchy, uint ItemId)> project in items.GroupBy(i => i.Hierarchy))
            {
                cancellationToken.ThrowIfCancellationRequested();

                bool first = true;
                foreach ((string _, IVsUIHierarchy hierarchy, uint itemId) in project)
                {
                    EXPANDFLAGS flag = first ? EXPANDFLAGS.EXPF_SelectItem : EXPANDFLAGS.EXPF_AddSelectItem;
                    solutionExplorer.ExpandItem(hierarchy, itemId, flag);
                    first = false;
                }

                try
                {
                    Command command = dte.Commands.Item(ConvertToWebApplicationCommand);
                    if (!command.IsAvailable)
                    {
                        AddFailures(failures, project, Strings.DesignerCommandNotAvailable);
                        continue;
                    }

                    dte.ExecuteCommand(ConvertToWebApplicationCommand);
                }
                catch (Exception ex)
                {
                    AddFailures(failures, project, Strings.Format(Strings.DesignerFailed, ex.Message));
                }
            }

            return failures;
        }

        private static void AddFailures(List<SweepFailure> failures, IEnumerable<(string Path, IVsUIHierarchy Hierarchy, uint ItemId)> items, string message)
        {
            failures.AddRange(items.Select(i => new SweepFailure(i.Path, message)));
        }
    }
}
