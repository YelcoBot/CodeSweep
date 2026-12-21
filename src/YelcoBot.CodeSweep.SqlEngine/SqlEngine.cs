using System.Reflection;
using EditorConfig.Core;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace YelcoBot.CodeSweep.SqlEngine
{
    /// <summary>Formatting result (it travels between AppDomains: serializable types only).</summary>
    [Serializable]
    public sealed class SqlFormatResult
    {
        public bool Success { get; set; }

        public string Text { get; set; } = string.Empty;

        /// <summary>Syntax error (line, column, ScriptDOM message in the UI language).</summary>
        public int ErrorLine { get; set; }

        public int ErrorColumn { get; set; }

        public string? ErrorMessage { get; set; }

        /// <summary>The result was discarded: it would lose comments or would not be valid T-SQL.</summary>
        public bool Discarded { get; set; }
    }

    /// <summary>
    /// What the main AppDomain sees: simple types only. That way that domain never loads ScriptDOM or EditorConfig
    /// (in SSMS it would load the SSMS ScriptDOM, which has the same identity).
    /// </summary>
    public interface ISqlEngine
    {
        SqlFormatResult Format(string text, string filePath, Dictionary<string, string> settings);
    }

    /// <summary>
    /// T-SQL formatting engine: ScriptDOM (the same engine as the SSMS "Format SQL") plus .editorconfig.
    /// It is created in a separate AppDomain (see SqlEngineDomain in Infrastructure.Sql).
    /// Priority of each option: .editorconfig [*.sql] → <c>settings</c> (product or CodeSweep options, already resolved).
    /// </summary>
    public sealed class SqlEngine : MarshalByRefObject, ISqlEngine
    {
        private const SqlVersion DefaultVersion = SqlVersion.Sql170;

        /// <summary>Normalized key (no "_", lowercase) → property: keyword_casing / KeywordCasing → "keywordcasing".</summary>
        private static readonly Dictionary<string, PropertyInfo> Properties = typeof(SqlScriptGeneratorOptions)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanWrite)
            .ToDictionary(p => Normalize(p.Name));

        /// <summary>Lives as long as the AppDomain (without this, the remote proxy expires after 5 minutes without use).</summary>
        public override object? InitializeLifetimeService() => null;

        /// <summary>
        /// Formats the script. The .editorconfig wins over everything else. For safety, the result must be valid T-SQL
        /// and keep every comment; otherwise it is discarded.
        /// </summary>
        /// <param name="settings">ScriptDOM property → value ("KeywordCasing" → "Uppercase"), already resolved by CodeSweep.</param>
        public SqlFormatResult Format(string text, string filePath, Dictionary<string, string> settings)
        {
            Dictionary<string, string> values = settings.ToDictionary(s => Normalize(s.Key), s => s.Value);

            foreach (KeyValuePair<string, string> property in ReadEditorConfig(filePath))
            {
                values[Normalize(property.Key)] = property.Value;
            }

            SqlScriptGeneratorOptions options = new SqlScriptGeneratorOptions();
            foreach (KeyValuePair<string, string> value in values)
            {
                Set(options, value.Key, value.Value);
            }

            SqlVersion version = options.SqlVersion;
            TSqlFragment fragment = TSqlParser.CreateParser(version, true).Parse(new StringReader(text), out IList<ParseError> errors);

            if (errors.Count > 0)
            {
                return new SqlFormatResult { ErrorLine = errors[0].Line, ErrorColumn = errors[0].Column, ErrorMessage = errors[0].Message };
            }

            CreateGenerator(version, options).GenerateScript(fragment, out string script);

            TSqlFragment check = TSqlParser.CreateParser(version, true).Parse(new StringReader(script), out IList<ParseError> checkErrors);
            if (checkErrors.Count > 0 || CountComments(check) != CountComments(fragment))
            {
                return new SqlFormatResult { Discarded = true };
            }

            return new SqlFormatResult { Success = true, Text = NormalizeLineBreaks(script, DetectLineBreak(text)) };
        }

        /// <summary>
        /// An unsaved SSMS query window may have no full path: then there is no .editorconfig to read.
        /// One parser per file, so its cache does not hide an .editorconfig created or changed during the session.
        /// </summary>
        private IReadOnlyDictionary<string, string> ReadEditorConfig(string filePath)
        {
            try
            {
                if (!Path.IsPathRooted(filePath))
                    return new Dictionary<string, string>();

                return new EditorConfigParser().Parse(new[] { filePath }).FirstOrDefault()?.Properties ?? new Dictionary<string, string>();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                return new Dictionary<string, string>();
            }
        }

        /// <summary>Sets the option if it exists and the value is valid; otherwise ignores it (the value from the previous source stays).</summary>
        private static void Set(SqlScriptGeneratorOptions options, string key, string value)
        {
            if (!Properties.TryGetValue(key, out PropertyInfo? property))
                return;

            value = value.Trim();

            if (property.PropertyType == typeof(bool) && bool.TryParse(value, out bool boolValue))
            {
                property.SetValue(options, boolValue);
            }
            else if (property.PropertyType == typeof(int) && int.TryParse(value, out int intValue))
            {
                property.SetValue(options, intValue);
            }
            else if (property.PropertyType.IsEnum && TryParseEnum(property.PropertyType, value, out object? enumValue))
            {
                property.SetValue(options, enumValue);
            }
        }

        private static bool TryParseEnum(Type enumType, string value, out object? result)
        {
            string? name = Enum.GetNames(enumType).FirstOrDefault(n => Normalize(n) == Normalize(value));
            result = name == null ? null : Enum.Parse(enumType, name);
            return result != null;
        }

        /// <summary>Sql170 → Sql170ScriptGenerator (the generator of the same version as the parser).</summary>
        private static SqlScriptGenerator CreateGenerator(SqlVersion version, SqlScriptGeneratorOptions options)
        {
            Type? generatorType = typeof(SqlScriptGenerator).Assembly.GetType($"Microsoft.SqlServer.TransactSql.ScriptDom.{version}ScriptGenerator");
            if (generatorType != null && Activator.CreateInstance(generatorType, options) is SqlScriptGenerator generator)
                return generator;

            options.SqlVersion = DefaultVersion;
            return new Sql170ScriptGenerator(options);
        }

        private static int CountComments(TSqlFragment fragment)
        {
            return fragment.ScriptTokenStream?.Count(t => t.TokenType is TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment) ?? 0;
        }

        private static string Normalize(string key) => key.Replace("_", string.Empty).ToLowerInvariant();

        private static string DetectLineBreak(string text)
        {
            int index = text.IndexOf('\n');
            return index > 0 && text[index - 1] == '\r' ? "\r\n" : index >= 0 ? "\n" : "\r\n";
        }

        private static string NormalizeLineBreaks(string text, string lineBreak)
        {
            return text.Replace("\r\n", "\n").Replace("\n", lineBreak);
        }
    }
}
