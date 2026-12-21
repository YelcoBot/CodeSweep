using System.Diagnostics;
using System.IO;

namespace YelcoBot.CodeSweep.Infrastructure.VisualStudio.Settings
{
    /// <summary>Product the extension runs in: Visual Studio or SQL Server Management Studio (SSMS 22.7+).</summary>
    public static class VsHost
    {
        /// <summary>
        /// UIContext the package activates when it loads in SSMS. CodeSweep.registration.json uses it in "visibleWhen"
        /// to hide in SSMS the options for C#, VB, markup and the other languages SSMS does not use.
        /// </summary>
        public const string SsmsUIContextString = "48de90ae-eb39-443f-8cb2-6cc39c85ad20";
        public static readonly Guid SsmsUIContext = new Guid(SsmsUIContextString);

        private static readonly Lazy<bool> IsSsmsProcess = new Lazy<bool>(() =>
        {
            try
            {
                string? path = Process.GetCurrentProcess().MainModule?.FileName;
                return string.Equals(Path.GetFileNameWithoutExtension(path), "Ssms", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        });

        /// <summary>SSMS: only SQL is cleaned (the universal rules apply too).</summary>
        public static bool IsSsms => IsSsmsProcess.Value;
    }
}
