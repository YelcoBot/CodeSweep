using System.IO;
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
    }
}
