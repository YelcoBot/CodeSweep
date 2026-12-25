using System.IO;
using System.Linq;
using System.Text.Json;
using FluentAssertions;
using Xunit;
using YelcoBot.CodeSweep.Domain.Options;

namespace YelcoBot.CodeSweep.Domain.Tests.Options
{
    /// <summary>
    /// The unused-code menu: a main switch first, the other 22 options enabled only by it (a single condition, which
    /// Visual Studio shows disabled when it is off), the old codeSweep.unusedMethods.* keys and defaults kept so a saved
    /// configuration still applies, and the new removal options off. The two cleanups of what is left empty (empty
    /// namespaces, empty files) come last and start on: they only run with the main switch on.
    /// </summary>
    public class UnusedCodeSettingsTests
    {
        private const string Prefix = "codeSweep.unusedMethods.";
        private const string MainSwitch = Prefix + "enabled";
        private const string EnabledByMainSwitch = "${config:codeSweep.unusedMethods.enabled}=='true'";

        /// <summary>The section in the order of the menu.</summary>
        private static readonly string[] MenuOrder =
        {
            "enabled",
            "removeUnusedMethods", "removeUnusedMembers", "removeUnusedTypes",
            "removeUnreachableCode", "removeUnusedLocalFunctions", "removeUnusedLabels",
            "includePrivate", "includePrivateProtected", "includeInternal", "includeProtected", "includeProtectedInternal", "includePublic",
            "protectMarkupReferences", "markupExtensions", "protectEventHandlers", "protectNamingConventions",
            "protectFrameworkEntryPoints", "protectAttributed", "protectStringReferences", "protectInheritingTypes",
            "removeEmptyNamespaces", "deleteEmptyFiles",
        };

        /// <summary>Old keys with the defaults they had before the menu became "unused code".</summary>
        public static TheoryData<string, object> PreservedKeys => new TheoryData<string, object>
        {
            { Prefix + "removeUnusedMethods", false },
            { Prefix + "includePrivate", true },
            { Prefix + "includePrivateProtected", true },
            { Prefix + "includeInternal", false },
            { Prefix + "includeProtected", false },
            { Prefix + "includeProtectedInternal", false },
            { Prefix + "includePublic", false },
            { Prefix + "protectMarkupReferences", true },
            { Prefix + "markupExtensions", ".aspx;.ascx;.master;.asax;.ashx;.asmx;.skin;.xaml;.axaml;.cshtml;.vbhtml;.razor;.xml" },
            { Prefix + "protectEventHandlers", true },
            { Prefix + "protectNamingConventions", true },
            { Prefix + "protectFrameworkEntryPoints", true },
            { Prefix + "protectAttributed", true },
            { Prefix + "protectStringReferences", true },
        };

        /// <summary>New keys and their defaults.</summary>
        public static TheoryData<string, object> NewKeys => new TheoryData<string, object>
        {
            { MainSwitch, false },
            { Prefix + "removeUnusedMembers", false },
            { Prefix + "removeUnusedTypes", false },
            { Prefix + "removeUnreachableCode", false },
            { Prefix + "removeUnusedLocalFunctions", false },
            { Prefix + "removeUnusedLabels", false },
            { Prefix + "protectInheritingTypes", true },
            { Prefix + "removeEmptyNamespaces", true },
            { Prefix + "deleteEmptyFiles", true },
        };

        [Theory]
        [MemberData(nameof(PreservedKeys))]
        public void OldKey_KeepsItsDefault(string key, object expected)
        {
            DefaultOf(key).Should().Be(expected);
        }

        [Theory]
        [MemberData(nameof(NewKeys))]
        public void NewKey_HasItsDefault(string key, object expected)
        {
            DefaultOf(key).Should().Be(expected);
        }

        [Fact]
        public void OldDeadCodeKey_IsGone()
        {
            Properties().TryGetProperty("codeSweep.rules.removeDeadCode", out _).Should().BeFalse();
        }

        [Fact]
        public void Section_HasTheMenuOrder_WithTheMainSwitchFirst()
        {
            JsonElement properties = Properties();
            string[] section = properties.EnumerateObject()
                .Where(p => p.Name.StartsWith(Prefix, System.StringComparison.Ordinal))
                .OrderBy(p => p.Value.GetProperty("order").GetInt32())
                .Select(p => p.Name.Substring(Prefix.Length))
                .ToArray();

            section.Should().Equal(MenuOrder);
            properties.EnumerateObject().Where(p => p.Name.StartsWith(Prefix, System.StringComparison.Ordinal))
                .Select(p => p.Value.GetProperty("order").GetInt32()).Should().OnlyHaveUniqueItems();
        }

        [Fact]
        public void TheOther22Options_HaveExactlyTheMainSwitchCondition()
        {
            JsonElement properties = Properties();
            properties.GetProperty(MainSwitch).TryGetProperty("enableWhen", out _).Should().BeFalse();

            string[] others = MenuOrder.Skip(1).ToArray();
            MenuOrder.Should().HaveCount(23);
            others.Should().HaveCount(22);
            foreach (string key in others)
            {
                properties.GetProperty(Prefix + key).GetProperty("enableWhen").GetString().Should().Be(EnabledByMainSwitch, key);
            }
        }

        [Fact]
        public void EverySectionOption_StaysHiddenInSsms()
        {
            JsonElement properties = Properties();
            foreach (string key in MenuOrder)
            {
                properties.GetProperty(Prefix + key).GetProperty("visibleWhen").GetString().Should().Contain("uiContext:48de90ae-eb39-443f-8cb2-6cc39c85ad20", key);
            }
        }

        [Fact]
        public void SweepOptions_NewOptionsStartOff()
        {
            SweepOptions options = new SweepOptions();

            options.EnableUnusedCode.Should().BeFalse();
            options.EnableRemoveUnusedMembers.Should().BeFalse();
            options.EnableRemoveUnusedTypes.Should().BeFalse();
            options.EnableRemoveUnreachableCode.Should().BeFalse();
            options.EnableRemoveUnusedLocalFunctions.Should().BeFalse();
            options.EnableRemoveUnusedLabels.Should().BeFalse();
            options.UnusedMethodsProtectInheritingTypes.Should().BeTrue();
            options.EnableRemoveEmptyNamespaces.Should().BeTrue();
            options.EnableDeleteEmptyFiles.Should().BeTrue();
            options.IsUnusedCodePhaseEnabled.Should().BeFalse("the main switch is off");
        }

        [Fact]
        public void SweepOptions_MainSwitchOff_TurnsThePhaseOff_EvenWithEverythingChecked()
        {
            SweepOptions options = AllSix(new SweepOptions { EnableUnusedCode = false });

            options.IsUnusedCodePhaseEnabled.Should().BeFalse();
        }

        [Fact]
        public void SweepOptions_MainSwitchOn_WithNothingChecked_DoesNothing()
        {
            new SweepOptions { EnableUnusedCode = true, EnableRemoveEmptyNamespaces = false, EnableDeleteEmptyFiles = false }.IsUnusedCodePhaseEnabled.Should().BeFalse();
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        [InlineData(5)]
        [InlineData(6)]
        [InlineData(7)]
        public void SweepOptions_MainSwitchOn_AnyCheckAloneEnablesThePhase(int which)
        {
            SweepOptions options = new SweepOptions { EnableUnusedCode = true, EnableRemoveEmptyNamespaces = false, EnableDeleteEmptyFiles = false };
            switch (which)
            {
                case 0: options.EnableRemoveUnusedMethods = true; break;
                case 1: options.EnableRemoveUnusedMembers = true; break;
                case 2: options.EnableRemoveUnusedTypes = true; break;
                case 3: options.EnableRemoveUnreachableCode = true; break;
                case 4: options.EnableRemoveUnusedLocalFunctions = true; break;
                case 6: options.EnableRemoveEmptyNamespaces = true; break;
                case 7: options.EnableDeleteEmptyFiles = true; break;
                default: options.EnableRemoveUnusedLabels = true; break;
            }

            options.IsUnusedCodePhaseEnabled.Should().BeTrue();
        }

        private static SweepOptions AllSix(SweepOptions options)
        {
            options.EnableRemoveUnusedMethods = true;
            options.EnableRemoveUnusedMembers = true;
            options.EnableRemoveUnusedTypes = true;
            options.EnableRemoveUnreachableCode = true;
            options.EnableRemoveUnusedLocalFunctions = true;
            options.EnableRemoveUnusedLabels = true;
            options.EnableRemoveEmptyNamespaces = true;
            options.EnableDeleteEmptyFiles = true;
            return options;
        }

        /// <summary>Default value of a setting in CodeSweep.registration.json, as bool or string.</summary>
        private static object DefaultOf(string key)
        {
            JsonElement value = Properties().GetProperty(key).GetProperty("default");
            return value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetBoolean();
        }

        private static JsonElement Properties()
        {
            string path = Path.Combine(RepositoryRoot(), "src", "YelcoBot.CodeSweep", "CodeSweep.registration.json");
            JsonDocumentOptions options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
            using (JsonDocument document = JsonDocument.Parse(File.ReadAllText(path), options))
            {
                return document.RootElement.GetProperty("properties").Clone();
            }
        }

        private static string RepositoryRoot()
        {
            DirectoryInfo? directory = new DirectoryInfo(System.AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "CodeSweep.slnx")))
            {
                directory = directory.Parent;
            }

            return directory?.FullName ?? throw new DirectoryNotFoundException("CodeSweep.slnx not found.");
        }
    }
}
