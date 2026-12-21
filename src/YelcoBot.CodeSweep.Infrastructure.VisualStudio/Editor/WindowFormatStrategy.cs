using Community.VisualStudio.Toolkit;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.TextManager.Interop;
using YelcoBot.CodeSweep.Domain.Options;

namespace YelcoBot.CodeSweep.Infrastructure.VisualStudio.Editor
{
    /// <summary>
    /// Strategy 3: open in the real editor → format → save → close.
    /// Automatic ONLY for Web Forms with "Regenerate Web Forms designer" on (saving in the real editor makes VS regenerate the designer);
    /// those are always saved, even when the formatting changed nothing.
    /// For the rest, only if the user accepts it when the invisible editor could not (see VsEditorFormatter).
    /// </summary>
    public class WindowFormatStrategy : IEditorFormatStrategy
    {
        public int Order => 3;

        public Task<EditorFormatOutcome> TryFormatAsync(string filePath, SweepOptions options, CancellationToken cancellationToken)
        {
            return EditorFormatRules.UsesRealEditor(filePath, options)
                ? FormatInEditorAsync(filePath, options, cancellationToken)
                : Task.FromResult(EditorFormatOutcome.NotHandled);
        }

        /// <summary>
        /// Formats in the real editor whatever the file type (the user asked for it). A document the user already had open
        /// is never closed. The text view is created when the frame is shown.
        /// </summary>
        public async Task<EditorFormatOutcome> FormatInEditorAsync(string filePath, SweepOptions options, CancellationToken cancellationToken)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            if (VsShellUtilities.IsDocumentOpen(ServiceProvider.GlobalProvider, filePath, Guid.Empty, out _, out _, out _))
                return EditorFormatOutcome.NotHandled;

            VsShellUtilities.OpenDocument(
                ServiceProvider.GlobalProvider,
                filePath,
                VSConstants.LOGVIEWID_TextView,
                out _,
                out _,
                out IVsWindowFrame? frame);

            if (frame == null)
                return EditorFormatOutcome.NotHandled;

            try
            {
                frame.Show();

                IVsTextView? view = VsShellUtilities.GetTextView(frame);
                if (view == null)
                    return EditorFormatOutcome.NotHandled;

                IVsEditorAdaptersFactoryService adapters = await VS.GetMefServiceAsync<IVsEditorAdaptersFactoryService>();
                EditorFormatOutcome outcome = await FormatDocumentCommand.ExecuteAsync(view, adapters, filePath, options, FormatDocumentCommand.RealEditorTimeout, cancellationToken);

                if (outcome != EditorFormatOutcome.NotHandled && EditorFormatRules.UsesRealEditor(filePath, options))
                {
                    MarkDirty(frame);
                }

                return outcome;
            }
            finally
            {
                frame.CloseFrame((uint)__FRAMECLOSE.FRAMECLOSE_SaveIfDirty);
            }
        }

        /// <summary>
        /// Marks the document as modified so closing the frame always saves it: VS regenerates the .designer.cs
        /// when it saves a Web Forms file, even when the formatting changed nothing.
        /// </summary>
        private static void MarkDirty(IVsWindowFrame frame)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (frame.GetProperty((int)__VSFPROPID.VSFPROPID_ExtWindowObject, out object window) == VSConstants.S_OK
                && window is EnvDTE.Window { Document: EnvDTE.Document document })
            {
                document.Saved = false;
            }
        }
    }
}
