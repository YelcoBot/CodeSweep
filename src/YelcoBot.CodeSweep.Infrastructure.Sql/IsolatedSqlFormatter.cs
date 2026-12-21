using YelcoBot.CodeSweep.Application.Abstractions;
using YelcoBot.CodeSweep.Application.Localization;
using YelcoBot.CodeSweep.SqlEngine;

namespace YelcoBot.CodeSweep.Infrastructure.Sql
{
    /// <summary>
    /// Formats T-SQL with the CodeSweep engine (YelcoBot.CodeSweep.SqlEngine) in a separate AppDomain,
    /// loaded from the extension's SqlEngine\ subfolder:
    /// - Our ScriptDOM (the latest version) is always used, also in SSMS, which ships another one with the same identity.
    /// - EditorConfig and its dependencies do not clash with the product's (that domain does not use SSMS.exe.config or devenv.exe.config).
    /// The domain is created once and reused. The engine is created by type name, so its type (which uses ScriptDOM)
    /// is never loaded in this domain.
    /// </summary>
    public sealed class IsolatedSqlFormatter : ISqlFormatter, IDisposable
    {
        private const string EngineFolder = "SqlEngine";
        private const string EngineTypeName = "YelcoBot.CodeSweep.SqlEngine.SqlEngine";

        private readonly object _gate = new object();
        private AppDomain? _domain;
        private ISqlEngine? _engine;

        public bool TryFormat(string text, string filePath, IReadOnlyDictionary<string, string> settings, out string formatted, out string? reason)
        {
            formatted = text;

            ISqlEngine engine = GetEngine();
            SqlFormatResult result = engine.Format(text, filePath, settings.ToDictionary(s => s.Key, s => s.Value));

            if (result.Success)
            {
                formatted = result.Text;
                reason = null;
                return true;
            }

            reason = result.Discarded
                ? Strings.Get(Strings.SqlResultDiscarded)
                : Strings.Format(Strings.SqlParseError, result.ErrorLine, result.ErrorColumn, result.ErrorMessage ?? string.Empty);
            return false;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_domain != null)
                {
                    AppDomain.Unload(_domain);
                    _domain = null;
                    _engine = null;
                }
            }
        }

        private ISqlEngine GetEngine()
        {
            lock (_gate)
            {
                if (_engine != null)
                    return _engine;

                string extensionFolder = Path.GetDirectoryName(typeof(IsolatedSqlFormatter).Assembly.Location)!;
                string engineFolder = Path.Combine(extensionFolder, EngineFolder);

                AppDomainSetup setup = new AppDomainSetup
                {
                    ApplicationBase = engineFolder,
                    ApplicationName = "CodeSweep.SqlEngine",
                    DisallowBindingRedirects = false
                };

                _domain = AppDomain.CreateDomain("CodeSweep.SqlEngine", null, setup);

                _engine = (ISqlEngine)_domain.CreateInstanceAndUnwrap(typeof(ISqlEngine).Assembly.FullName, EngineTypeName);

                return _engine;
            }
        }
    }
}
