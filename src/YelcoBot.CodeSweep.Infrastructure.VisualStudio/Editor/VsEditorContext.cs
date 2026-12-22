using Community.VisualStudio.Toolkit;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell.Interop;
using YelcoBot.CodeSweep.Application.Abstractions;

using ThreadHelper = Microsoft.VisualStudio.Shell.ThreadHelper;

namespace YelcoBot.CodeSweep.Infrastructure.VisualStudio.Editor
{
    public class VsEditorContext : IEditorContext
    {
        /// <summary>
        /// Returns the moniker of the active document frame. The path is not taken from the text view, because
        /// the Web Forms editor shows a projection buffer that has no ITextDocument, so its file path is empty.
        /// </summary>
        public async Task<string?> GetActiveDocumentPathAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            IVsMonitorSelection selection = await VS.GetRequiredServiceAsync<SVsShellMonitorSelection, IVsMonitorSelection>();
            if (ErrorHandler.Succeeded(selection.GetCurrentElementValue((uint)VSConstants.VSSELELEMID.SEID_DocumentFrame, out object value))
                && value is IVsWindowFrame frame
                && ErrorHandler.Succeeded(frame.GetProperty((int)__VSFPROPID.VSFPROPID_pszMkDocument, out object moniker))
                && moniker is string path
                && !string.IsNullOrWhiteSpace(path))
            {
                return path;
            }

            DocumentView? docView = await VS.Documents.GetActiveDocumentViewAsync();
            return docView?.FilePath;
        }
    }
}
