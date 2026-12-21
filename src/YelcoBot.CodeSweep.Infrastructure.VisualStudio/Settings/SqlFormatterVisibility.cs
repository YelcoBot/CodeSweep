using Microsoft.VisualStudio.Shell;

namespace YelcoBot.CodeSweep.Infrastructure.VisualStudio.Settings
{
    /// <summary>
    /// Which T-SQL formatter options CodeSweep shows in Tools → Options:
    /// only those the product does not have. If the product has all of them, none is shown; if it has none (VS), all of them.
    /// </summary>
    public static class SqlFormatterVisibility
    {
        /// <summary>Activates the UIContext of each option the product already has (CodeSweep.registration.json hides it).</summary>
        public static async Task ApplyAsync()
        {
            IReadOnlyDictionary<string, HostSetting> hostSettings = await HostSqlFormatterSettings.Shared.GetAsync();

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            foreach (string option in hostSettings.Keys)
            {
                if (SqlFormatterUIContexts.ByOption.TryGetValue(option, out Guid context))
                {
                    UIContext.FromUIContextGuid(context).IsActive = true;
                }
            }
        }
    }
}
