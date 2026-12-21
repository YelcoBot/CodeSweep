using YelcoBot.CodeSweep.Domain.Options;

namespace YelcoBot.CodeSweep.Domain.Routing
{
    /// <summary>
    /// Groups of file types formatted with the VS editor (what Roslyn does not support).
    /// </summary>
    public static class FileTypeGroups
    {
        public static readonly string[] WebForms = { ".aspx", ".ascx", ".master", ".asax" };

        /// <summary>Web Forms files that have a .designer.cs (.asax does not).</summary>
        public static readonly HashSet<string> WebFormsWithDesigner = new(StringComparer.OrdinalIgnoreCase) { ".aspx", ".ascx", ".master" };
        public static readonly string[] Razor = { ".cshtml", ".vbhtml", ".razor" };
        public static readonly string[] Html = { ".html", ".htm" };
        public static readonly string[] XmlConfig = { ".xml", ".config", ".webinfo", ".props" };
        public static readonly string[] Xaml = { ".xaml" };
        public static readonly string[] Styles = { ".css", ".less", ".scss" };
        public static readonly string[] Scripts = { ".js", ".ts" };
        public static readonly string[] Json = { ".json" };

        /// <summary>T-SQL: does not go to the editor, it is formatted with ScriptDOM (see CleanupEngine.Sql).</summary>
        public static readonly string[] Sql = { ".sql" };

        /// <summary>Markup (C.2 rules): Web Forms, Razor, HTML, XML / Config and XAML.</summary>
        public static readonly HashSet<string> Markup = new(StringComparer.OrdinalIgnoreCase)
        {
            ".aspx", ".ascx", ".master", ".asax", ".cshtml", ".vbhtml", ".razor", ".html", ".htm", ".xml", ".config", ".webinfo", ".props", ".xaml"
        };

        /// <summary>Extensions of the active groups plus the configured additional ones.</summary>
        public static HashSet<string> GetEditorExtensions(SweepOptions options)
        {
            HashSet<string> extensions = new(StringComparer.OrdinalIgnoreCase);

            if (options.IncludeWebForms) extensions.UnionWith(WebForms);
            if (options.IncludeRazor) extensions.UnionWith(Razor);
            if (options.IncludeHtml) extensions.UnionWith(Html);
            if (options.IncludeXmlConfig) extensions.UnionWith(XmlConfig);
            if (options.IncludeXaml) extensions.UnionWith(Xaml);
            if (options.IncludeStyles) extensions.UnionWith(Styles);
            if (options.IncludeScripts) extensions.UnionWith(Scripts);
            if (options.IncludeJson) extensions.UnionWith(Json);

            extensions.UnionWith(DocumentRouter.ParseExtensions(options.AdditionalFileExtensions));
            return extensions;
        }
    }
}
