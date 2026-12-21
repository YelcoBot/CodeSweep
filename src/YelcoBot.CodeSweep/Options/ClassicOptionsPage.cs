using System.Runtime.InteropServices;
using Community.VisualStudio.Toolkit;
using YelcoBot.CodeSweep.Infrastructure.VisualStudio.Settings;

namespace YelcoBot.CodeSweep.Options
{
    /// <summary>
    /// Classic Tools → Options page for VS 2022.
    /// In VS 2026 the modern page replaces it: CodeSweep.registration.json declares
    /// "legacyOptionPageId" with this same GUID.
    /// </summary>
    [ComVisible(true)]
    [Guid(PageGuid)]
    public class ClassicOptionsPage : BaseOptionPage<ClassicOptions>
    {
        public const string PageGuid = "c7d4e2a1-5b3f-4e8a-9c6d-2f1a0b3e4d5c";
    }
}
