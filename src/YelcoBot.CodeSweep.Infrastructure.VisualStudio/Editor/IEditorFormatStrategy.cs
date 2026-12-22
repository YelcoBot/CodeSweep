using System.IO;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.TextManager.Interop;
using YelcoBot.CodeSweep.Domain.Options;
using YelcoBot.CodeSweep.Domain.Routing;

namespace YelcoBot.CodeSweep.Infrastructure.VisualStudio.Editor
{
    public enum EditorFormatOutcome
    {
        /// <summary>The strategy does not apply or could not format: the next one is tried.</summary>
        NotHandled,
        Unchanged,
        Changed
    }

    public interface IEditorFormatStrategy
    {
        int Order { get; }

        /// <summary>Runs on the UI thread.</summary>
        Task<EditorFormatOutcome> TryFormatAsync(string filePath, SweepOptions options, CancellationToken cancellationToken);
    }

    internal static class EditorFormatRules
    {
        /// <summary>
        /// Web Forms with a designer and "Regenerate Web Forms designer" on: formatted in the real editor
        /// (window), because saving there makes VS regenerate the .designer.cs. Everything else, only in the invisible editor.
        /// </summary>
        public static bool UsesRealEditor(string filePath, SweepOptions options)
        {
            return options.RegenerateWebFormsDesigner
                && FileTypeGroups.WebFormsWithDesigner.Contains(Path.GetExtension(filePath));
        }

        /// <summary>
        /// Marks the document as modified so the next save always writes it: VS regenerates the .designer.cs
        /// when it saves a Web Forms file, even when the formatting changed nothing.
        /// The dirty state is set on the document buffer (the Web Forms view shows a projection of it),
        /// and through DTE as well.
        /// </summary>
        public static void MarkDirty(IVsWindowFrame frame, IVsTextView view, IVsEditorAdaptersFactoryService adapters)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (view.GetBuffer(out IVsTextLines lines) == VSConstants.S_OK
                && adapters.GetDocumentBuffer(lines) is ITextBuffer documentBuffer
                && documentBuffer.Properties.TryGetProperty(typeof(ITextDocument), out ITextDocument textDocument))
            {
                textDocument.UpdateDirtyState(true, DateTime.UtcNow);
            }

            if (frame.GetProperty((int)__VSFPROPID.VSFPROPID_ExtWindowObject, out object window) == VSConstants.S_OK
                && window is EnvDTE.Window { Document: EnvDTE.Document document })
            {
                document.Saved = false;
            }
        }
    }
}
