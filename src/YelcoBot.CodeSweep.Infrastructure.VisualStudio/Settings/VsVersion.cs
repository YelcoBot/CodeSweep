using System.Diagnostics;

namespace YelcoBot.CodeSweep.Infrastructure.VisualStudio.Settings
{
    /// <summary>Visual Studio version the extension runs in.</summary>
    public static class VsVersion
    {
        private static readonly Lazy<int> Major = new Lazy<int>(() =>
        {
            try
            {
                return Process.GetCurrentProcess().MainModule?.FileVersionInfo.FileMajorPart ?? 0;
            }
            catch
            {
                return 0;
            }
        });

        /// <summary>
        /// VS 2026 (18.x) or later: modern Tools → Options (Unified Settings, settings.json).
        /// VS 2022 (17.x): classic Tools → Options (property page).
        /// </summary>
        public static bool HasUnifiedSettings => Major.Value >= 18;
    }
}
