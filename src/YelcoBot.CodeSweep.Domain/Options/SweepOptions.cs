namespace YelcoBot.CodeSweep.Domain.Options
{
    public class SweepOptions
    {
        public const string DefaultExcludePatterns = @"\.Designer\.cs$;\.Designer\.vb$;\.resx$;\.min\.css$;\.min\.js$";

        public bool EnableRemoveUnusedUsings { get; set; } = true;

        public bool EnableSortUsings { get; set; } = true;

        public bool EnableRemoveUnusedLocalVariables { get; set; } = true;

        public bool EnableFormatDocument { get; set; } = true;

        public const string DefaultUnusedMethodsMarkupExtensions = ".aspx;.ascx;.master;.asax;.ashx;.asmx;.skin;.xaml;.axaml;.cshtml;.vbhtml;.razor;.xml";

        /// <summary>Main switch of the unused-code section: when off, nothing in the section runs, whatever else is checked.</summary>
        public bool EnableUnusedCode { get; set; } = false;

        public bool EnableRemoveUnusedMethods { get; set; } = false;

        /// <summary>Fields, constants, properties, indexers and events. Shares the accessibility levels and protections of the methods.</summary>
        public bool EnableRemoveUnusedMembers { get; set; } = false;

        /// <summary>Classes, structs, records, VB modules, interfaces, enums and delegates. Shares the accessibility levels and protections of the methods.</summary>
        public bool EnableRemoveUnusedTypes { get; set; } = false;

        /// <summary>Statements that can never run (after return, throw, break, continue...). Own rules, no levels or protections.</summary>
        public bool EnableRemoveUnreachableCode { get; set; } = false;

        /// <summary>C# local functions that nothing in the member references.</summary>
        public bool EnableRemoveUnusedLocalFunctions { get; set; } = false;

        /// <summary>Labels that no goto targets.</summary>
        public bool EnableRemoveUnusedLabels { get; set; } = false;

        /// <summary>Keeps types with a base type or an implemented interface (they may be created by reflection, DI or a plug-in scan).</summary>
        public bool UnusedMethodsProtectInheritingTypes { get; set; } = true;

        /// <summary>Namespace declarations left with nothing inside, by this cleanup or before it.</summary>
        public bool EnableRemoveEmptyNamespaces { get; set; } = true;

        /// <summary>Offers to delete the selected files left with nothing useful: always after a confirmation, never on save.</summary>
        public bool EnableDeleteEmptyFiles { get; set; } = true;

        /// <summary>True when the global unused-code phase has something to do.</summary>
        public bool IsUnusedCodePhaseEnabled => EnableUnusedCode && (EnableRemoveUnusedMethods || EnableRemoveUnusedMembers || EnableRemoveUnusedTypes || IsDeadCodeEnabled || EnableRemoveEmptyNamespaces || EnableDeleteEmptyFiles);

        /// <summary>True when the cleanup looks for empty files to offer for deletion.</summary>
        public bool IsEmptyFileDeletionEnabled => EnableUnusedCode && EnableDeleteEmptyFiles;

        /// <summary>True when any of the three dead-code checks is on (the main switch is checked apart).</summary>
        public bool IsDeadCodeEnabled => EnableRemoveUnreachableCode || EnableRemoveUnusedLocalFunctions || EnableRemoveUnusedLabels;

        /// <summary>Accessibility levels are effective: a public method inside a private nested class counts as private.</summary>
        public bool UnusedMethodsIncludePrivate { get; set; } = true;

        public bool UnusedMethodsIncludePrivateProtected { get; set; } = true;

        public bool UnusedMethodsIncludeInternal { get; set; } = false;

        public bool UnusedMethodsIncludeProtected { get; set; } = false;

        public bool UnusedMethodsIncludeProtectedInternal { get; set; } = false;

        public bool UnusedMethodsIncludePublic { get; set; } = false;

        /// <summary>Keeps methods whose name appears in a markup file of any project (XAML, Web Forms, Razor, Ribbon XML…).</summary>
        public bool UnusedMethodsProtectMarkupReferences { get; set; } = true;

        /// <summary>Markup extensions scanned for method names, separated by ';'.</summary>
        public string UnusedMethodsMarkupExtensions { get; set; } = DefaultUnusedMethodsMarkupExtensions;

        /// <summary>Keeps (object sender, EventArgs e) methods and VB methods with a Handles clause.</summary>
        public bool UnusedMethodsProtectEventHandlers { get; set; } = true;

        /// <summary>Keeps Page_*, Application_*, Session_*, OnGet*/OnPost*, ShouldSerializeX / ResetX.</summary>
        public bool UnusedMethodsProtectNamingConventions { get; set; } = true;

        /// <summary>Keeps non-private methods of controllers, hubs, Razor pages, components, Web Forms pages and Unity messages.</summary>
        public bool UnusedMethodsProtectFrameworkEntryPoints { get; set; } = true;

        /// <summary>Keeps methods with attributes ([TestMethod], [HttpGet], [WebMethod]…), except purely informative ones.</summary>
        public bool UnusedMethodsProtectAttributed { get; set; } = true;

        /// <summary>Keeps methods whose name appears inside a string literal (reflection, ObjectDataSource, Invoke("Name")).</summary>
        public bool UnusedMethodsProtectStringReferences { get; set; } = true;

        public bool EnableRemoveConsecutiveBlankLines { get; set; } = true;

        /// <summary>Maximum consecutive blank lines kept by rule 1.1.</summary>
        public int MaxConsecutiveBlankLines { get; set; } = 1;

        public bool EnableRemoveLeadingBlankLines { get; set; } = true;

        public bool EnableRemoveTrailingBlankLines { get; set; } = true;

        public bool EnableTrimTrailingWhitespace { get; set; } = true;

        public bool EnableSingleFinalNewline { get; set; } = true;

        public bool EnableRemoveBlankLinesAfterOpenBlock { get; set; } = true;

        public bool EnableRemoveBlankLinesBeforeCloseBlock { get; set; } = true;

        public bool EnableRemoveBlankLinesAfterAttributes { get; set; } = true;

        public bool EnableRemoveBlankLinesBetweenChainedCalls { get; set; } = true;

        public bool EnableBlankLineBetweenMembers { get; set; } = true;

        /// <summary>Member kinds that get a blank line between them (see <see cref="MemberKinds"/>), separated by ';'.</summary>
        public string BlankLineBetweenMemberKinds { get; set; } = MemberKinds.DefaultBlankLineKinds;

        public bool EnableBlankLineAroundRegions { get; set; } = false;

        public bool EnableBlankLineBeforeCase { get; set; } = false;

        public bool EnableBlankLineBeforeSingleLineComments { get; set; } = true;

        public bool EnableBlankLineAfterUsings { get; set; } = true;

        public bool EnableRemoveAllRegions { get; set; } = false;

        public bool EnableUpdateEndRegionText { get; set; } = false;

        public bool EnableRemoveEmptyRegions { get; set; } = true;

        public bool EnableReorganizeMembers { get; set; } = false;

        /// <summary>Order of the member kinds when reorganizing (see <see cref="MemberKinds"/>), separated by ';'.</summary>
        public string MemberKindOrder { get; set; } = MemberKinds.DefaultOrder;

        /// <summary>Order of the accessibilities when reorganizing, separated by ';'.</summary>
        public string AccessOrder { get; set; } = MemberKinds.DefaultAccessOrder;

        public bool EnableUniformAccessors { get; set; } = false;

        public bool EnableWrapComments { get; set; } = false;

        public int CommentWrapColumn { get; set; } = 120;

        public bool EnableSpaceAfterCommentPrefix { get; set; } = false;

        public bool EnableRemoveBlankLinesInsideTags { get; set; } = true;

        public bool EnableRemoveEmptyComments { get; set; } = true;

        public bool IncludeCSharp { get; set; } = true;

        public bool IncludeVisualBasic { get; set; } = true;

        public bool IncludeSql { get; set; } = true;

        /// <summary>Format T-SQL with ScriptDOM, the same engine as the SSMS formatter (.editorconfig [*.sql] options). Off: universal rules only.</summary>
        public bool EnableFormatSql { get; set; } = true;

        /// <summary>
        /// Resolved T-SQL formatter options (ScriptDOM property → value): the product ones (VS / SSMS)
        /// for those it has, and the CodeSweep ones for the rest. Each file's .editorconfig wins over these.
        /// </summary>
        public Dictionary<string, string> SqlFormatter { get; set; } = SqlFormatterCatalog.Options
            .ToDictionary(o => o.Name, o => o.DefaultValue, StringComparer.OrdinalIgnoreCase);

        public bool IncludeWebForms { get; set; } = true;

        /// <summary>
        /// After formatting .aspx/.ascx/.master, regenerate their .designer.cs with "Convert to Web Application".
        /// On by default: the team works with classic Web Forms (Web Application) and wants the designer up to date.
        /// </summary>
        public bool RegenerateWebFormsDesigner { get; set; } = true;

        public bool IncludeRazor { get; set; } = true;

        public bool IncludeHtml { get; set; } = true;

        public bool IncludeXmlConfig { get; set; } = true;

        public bool IncludeXaml { get; set; } = true;

        public bool IncludeStyles { get; set; } = true;

        public bool IncludeScripts { get; set; } = true;

        public bool IncludeJson { get; set; } = true;

        /// <summary>Extra extensions sent to the VS editor, separated by ';' (e.g. ".skin;.sitemap").</summary>
        public string AdditionalFileExtensions { get; set; } = string.Empty;

        public bool IgnoreGeneratedCode { get; set; } = true;

        public bool ExcludeT4GeneratedCode { get; set; } = true;

        /// <summary>Regular expressions on the full path, separated by ';'.</summary>
        public string ExcludePatterns { get; set; } = DefaultExcludePatterns;

        public bool CleanupOnSave { get; set; } = false;

        /// <summary>Master switch of the editor phase (all non-Roslyn groups).</summary>
        public bool FormatEditorFiles { get; set; } = true;

        /// <summary>
        /// SSMS: SQL only. The other languages are not processed even if they are on in settings.json
        /// (VS and SSMS can share values; in SSMS those options are not even shown).
        /// </summary>
        public SweepOptions RestrictToSql()
        {
            IncludeCSharp = false;
            IncludeVisualBasic = false;
            IncludeWebForms = false;
            RegenerateWebFormsDesigner = false;
            IncludeRazor = false;
            IncludeHtml = false;
            IncludeXmlConfig = false;
            IncludeXaml = false;
            IncludeStyles = false;
            IncludeScripts = false;
            IncludeJson = false;
            AdditionalFileExtensions = string.Empty;
            FormatEditorFiles = false;
            return this;
        }

        /// <summary>
        /// Returns a copy without the rules that need a compilation: a loose file (no project, no references)
        /// cannot tell which usings or variables are really unused.
        /// </summary>
        public SweepOptions WithoutSemanticRules()
        {
            SweepOptions copy = (SweepOptions)MemberwiseClone();
            copy.EnableRemoveUnusedUsings = false;
            copy.EnableRemoveUnusedLocalVariables = false;
            copy.EnableRemoveUnusedMethods = false;
            copy.EnableRemoveUnusedMembers = false;
            copy.EnableRemoveUnusedTypes = false;
            copy.EnableUnusedCode = false;
            copy.EnableRemoveUnreachableCode = false;
            copy.EnableRemoveUnusedLocalFunctions = false;
            copy.EnableRemoveUnusedLabels = false;
            copy.EnableRemoveEmptyNamespaces = false;
            copy.EnableDeleteEmptyFiles = false;
            return copy;
        }

        /// <summary>Returns a copy that never looks for files to delete (the cleanup on save).</summary>
        public SweepOptions WithoutFileDeletion()
        {
            SweepOptions copy = (SweepOptions)MemberwiseClone();
            copy.EnableDeleteEmptyFiles = false;
            return copy;
        }
    }
}
