using System.IO;
using Microsoft.VisualStudio.Settings;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Settings;
using Microsoft.VisualStudio.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using YelcoBot.CodeSweep.Domain.Options;

namespace YelcoBot.CodeSweep.Infrastructure.VisualStudio.Settings
{
    /// <summary>
    /// T-SQL formatting options the product (VS / SSMS) already has in Tools → Options.
    /// Nothing is hard-coded: the registered Unified Settings manifests ([$RootKey$\SettingsManifests]) are read
    /// and the properties of a SQL manifest (prefix with "sql", like sqlFormatter.formatting.keywordCasing) whose name
    /// is a ScriptDOM property are taken. Manifests of CodeSweep and same-named options of other editors (like
    /// indentationSize) are ignored. If SSMS adds options in an update, CodeSweep detects them by itself.
    /// Only VS 2026 / SSMS 22+ have Unified Settings; VS 2022 has no SQL formatting options. A malformed collection
    /// means no product options (the CodeSweep ones are used).
    /// </summary>
    internal sealed class HostSqlFormatterSettings
    {
        private const string ManifestsCollection = "SettingsManifests";

        private static readonly JsonLoadSettings LoadSettings = new JsonLoadSettings
        {
            CommentHandling = CommentHandling.Ignore,
            DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Replace
        };

        private static readonly HashSet<string> OptionNames = new HashSet<string>(
            SqlFormatterCatalog.Options.Select(o => o.Name), StringComparer.OrdinalIgnoreCase);

        /// <summary>A single detection per session: used by the options and the package (visibility in Tools → Options).</summary>
        public static readonly HostSqlFormatterSettings Shared = new HostSqlFormatterSettings();

        private readonly AsyncLazy<IReadOnlyDictionary<string, HostSetting>> _settings;

        public HostSqlFormatterSettings()
        {
            _settings = new AsyncLazy<IReadOnlyDictionary<string, HostSetting>>(DiscoverAsync, ThreadHelper.JoinableTaskFactory);
        }

        /// <summary>ScriptDOM property → product option (moniker and default value).</summary>
        public Task<IReadOnlyDictionary<string, HostSetting>> GetAsync() => _settings.GetValueAsync();

        private static async Task<IReadOnlyDictionary<string, HostSetting>> DiscoverAsync()
        {
            Dictionary<string, HostSetting> result = new Dictionary<string, HostSetting>(StringComparer.OrdinalIgnoreCase);

            if (!VsVersion.HasUnifiedSettings)
                return result;

            foreach (string manifestPath in await GetManifestPathsAsync())
            {
                foreach (KeyValuePair<string, HostSetting> setting in ReadSqlSettings(manifestPath))
                {
                    result[setting.Key] = setting.Value;
                }
            }

            return result;
        }

        private static async Task<List<string>> GetManifestPathsAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            List<string> paths = new List<string>();
            try
            {
                SettingsStore store = new ShellSettingsManager(ServiceProvider.GlobalProvider).GetReadOnlySettingsStore(SettingsScope.Configuration);
                if (!store.CollectionExists(ManifestsCollection))
                    return paths;

                foreach (string manifest in store.GetSubCollectionNames(ManifestsCollection))
                {
                    string path = store.GetString(ManifestsCollection + "\\" + manifest, "ManifestPath", string.Empty);
                    if (path.Length > 0 && File.Exists(path))
                    {
                        paths.Add(path);
                    }
                }
            }
            catch (ArgumentException)
            {
            }

            return paths;
        }

        private static IEnumerable<KeyValuePair<string, HostSetting>> ReadSqlSettings(string manifestPath)
        {
            JObject manifest;
            try
            {
                manifest = JObject.Parse(File.ReadAllText(manifestPath), LoadSettings);
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException)
            {
                yield break;
            }

            if (manifest["properties"] is not JObject properties)
                yield break;

            foreach (JProperty property in properties.Properties())
            {
                string moniker = property.Name;
                string prefix = moniker.Split('.')[0];
                string name = moniker.Substring(moniker.LastIndexOf('.') + 1);

                if (prefix.IndexOf("sql", StringComparison.OrdinalIgnoreCase) < 0
                    || prefix.Equals("codeSweep", StringComparison.OrdinalIgnoreCase)
                    || !OptionNames.Contains(name))
                {
                    continue;
                }

                string optionName = OptionNames.First(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
                yield return new KeyValuePair<string, HostSetting>(optionName, new HostSetting(moniker, ToValue(property.Value["default"])));
            }
        }

        /// <summary>true / 4 / "Uppercase" → "true" / "4" / "Uppercase".</summary>
        internal static string? ToValue(JToken? token)
        {
            return token switch
            {
                JValue { Type: JTokenType.Boolean } value => (bool)value ? "true" : "false",
                JValue { Type: JTokenType.Integer } value => ((long)value).ToString(System.Globalization.CultureInfo.InvariantCulture),
                JValue { Type: JTokenType.String } value => (string?)value,
                _ => null
            };
        }
    }

    /// <summary>Product option: its key in settings.json and its default value in the manifest.</summary>
    internal sealed class HostSetting
    {
        public HostSetting(string moniker, string? defaultValue)
        {
            Moniker = moniker;
            DefaultValue = defaultValue;
        }

        public string Moniker { get; }

        public string? DefaultValue { get; }
    }
}
