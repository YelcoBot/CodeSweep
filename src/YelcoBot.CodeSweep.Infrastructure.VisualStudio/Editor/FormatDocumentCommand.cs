using System.Diagnostics;
using System.IO;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.TextManager.Interop;
using YelcoBot.CodeSweep.Domain.Options;
using YelcoBot.CodeSweep.Domain.Services.Whitespace;
using TextEdit = YelcoBot.CodeSweep.Domain.Services.Whitespace.TextEdit;

namespace YelcoBot.CodeSweep.Infrastructure.VisualStudio.Editor
{
    /// <summary>
    /// Sends the Format Document command (Ctrl+K, Ctrl+D) straight to a view, without it having to be active.
    /// It first waits for the editor to finish loading (language service / LSP), so it does not format "halfway".
    /// </summary>
    internal static class FormatDocumentCommand
    {
        /// <summary>Real editor (window or already open document): it can take a while to start (Razor/HTML use LSP).</summary>
        public static readonly TimeSpan RealEditorTimeout = TimeSpan.FromSeconds(5);

        /// <summary>Invisible editor: if it is not enabled soon, that editor does not format without a window (cached per extension).</summary>
        public static readonly TimeSpan InvisibleEditorTimeout = TimeSpan.FromSeconds(2);

        private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

        /// <param name="options">
        /// After formatting, the active universal rules (blank lines, trailing spaces, final line break) are applied
        /// to the same buffer, before it is saved.
        /// </param>
        public static async Task<EditorFormatOutcome> ExecuteAsync(
            IVsTextView view,
            IVsEditorAdaptersFactoryService adapters,
            string filePath,
            SweepOptions options,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            ITextBuffer? buffer = adapters.GetWpfTextView(view)?.TextBuffer;
            if (buffer == null || view is not IOleCommandTarget commandTarget)
                return EditorFormatOutcome.NotHandled;

            if (!await WaitUntilReadyAsync(commandTarget, timeout, cancellationToken))
                return EditorFormatOutcome.NotHandled;

            int versionBefore = buffer.CurrentSnapshot.Version.VersionNumber;

            Guid commandGroup = VSConstants.VSStd2K;
            int hr = commandTarget.Exec(ref commandGroup, (uint)VSConstants.VSStd2KCmdID.FORMATDOCUMENT, 0, IntPtr.Zero, IntPtr.Zero);
            if (ErrorHandler.Failed(hr))
                return EditorFormatOutcome.NotHandled;

            string extension = Path.GetExtension(filePath);

            if (MarkupCleaner.Supports(extension) && MarkupCleaner.IsAnyEnabled(options))
            {
                ApplyEdits(buffer, extension, (lines, guard) => MarkupCleaner.FindEdits(lines, guard, options));
            }

            if (WhitespaceCleaner.IsAnyEnabled(options))
            {
                ApplyEdits(buffer, extension, (lines, guard) => WhitespaceCleaner.FindEdits(lines, guard, options));
            }

            return buffer.CurrentSnapshot.Version.VersionNumber != versionBefore
                ? EditorFormatOutcome.Changed
                : EditorFormatOutcome.Unchanged;
        }

        /// <summary>Applies a group of rules in a single edit (a single undo step).</summary>
        private static void ApplyEdits(
            ITextBuffer buffer,
            string extension,
            Func<IReadOnlyList<TextLineInfo>, ITextGuard, IReadOnlyList<TextEdit>> findEdits)
        {
            ITextSnapshot snapshot = buffer.CurrentSnapshot;
            List<TextLineInfo> lines = snapshot.Lines
                .Select(l => new TextLineInfo(l.Start.Position, l.GetText(), l.GetLineBreakText()))
                .ToList();

            EditorTextGuard guard = EditorTextGuard.Create(extension, lines.Select(l => l.Text).ToList());
            IReadOnlyList<TextEdit> edits = findEdits(lines, guard);
            if (edits.Count == 0)
                return;

            using (ITextEdit edit = buffer.CreateEdit())
            {
                foreach (TextEdit change in edits)
                {
                    edit.Replace(new Span(change.Start, change.Length), change.NewText);
                }

                edit.Apply();
            }
        }

        /// <summary>
        /// Waits until the Format Document command is supported and enabled in the view.
        /// If it already is, it returns at once (no cost). While waiting it yields the UI thread so the editor can finish initializing.
        /// </summary>
        private static async Task<bool> WaitUntilReadyAsync(IOleCommandTarget commandTarget, TimeSpan timeout, CancellationToken cancellationToken)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();

            while (true)
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

                if (IsFormatDocumentEnabled(commandTarget))
                    return true;

                if (stopwatch.Elapsed >= timeout)
                    return false;

                await Task.Delay(PollInterval, cancellationToken);
            }
        }

        private static bool IsFormatDocumentEnabled(IOleCommandTarget commandTarget)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            Guid commandGroup = VSConstants.VSStd2K;
            OLECMD[] commands = { new OLECMD { cmdID = (uint)VSConstants.VSStd2KCmdID.FORMATDOCUMENT } };

            int hr = commandTarget.QueryStatus(ref commandGroup, 1, commands, IntPtr.Zero);
            const uint ready = (uint)(OLECMDF.OLECMDF_SUPPORTED | OLECMDF.OLECMDF_ENABLED);

            return ErrorHandler.Succeeded(hr) && (commands[0].cmdf & ready) == ready;
        }
    }
}
