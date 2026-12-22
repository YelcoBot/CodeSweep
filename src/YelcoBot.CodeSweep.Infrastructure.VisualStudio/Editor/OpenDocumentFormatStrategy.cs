using Community.VisualStudio.Toolkit;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.TextManager.Interop;
using YelcoBot.CodeSweep.Domain.Options;

namespace YelcoBot.CodeSweep.Infrastructure.VisualStudio.Editor
{
    /// <summary>
    /// Strategy 1: the document is already open → format its view. It is not saved (it is the user's document).
    /// Web Forms with "Regenerate Web Forms designer" on are left modified, so the user's next save regenerates the designer
    /// even when the formatting changed nothing.
    /// </summary>
    public class OpenDocumentFormatStrategy : IEditorFormatStrategy
    {
        public int Order => 1;

        public async Task<EditorFormatOutcome> TryFormatAsync(string filePath, SweepOptions options, CancellationToken cancellationToken)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            if (!VsShellUtilities.IsDocumentOpen(ServiceProvider.GlobalProvider, filePath, Guid.Empty, out _, out _, out IVsWindowFrame? frame)
                || frame == null)
            {
                return EditorFormatOutcome.NotHandled;
            }

            IVsTextView? view = VsShellUtilities.GetTextView(frame);
            if (view == null)
                return EditorFormatOutcome.NotHandled;

            IVsEditorAdaptersFactoryService adapters = await VS.GetMefServiceAsync<IVsEditorAdaptersFactoryService>();
            EditorFormatOutcome outcome = await FormatDocumentCommand.ExecuteAsync(view, adapters, filePath, options, FormatDocumentCommand.RealEditorTimeout, cancellationToken);

            if (outcome != EditorFormatOutcome.NotHandled && EditorFormatRules.UsesRealEditor(filePath, options))
            {
                EditorFormatRules.MarkDirty(frame, view, adapters);
            }

            return outcome;
        }
    }
}
