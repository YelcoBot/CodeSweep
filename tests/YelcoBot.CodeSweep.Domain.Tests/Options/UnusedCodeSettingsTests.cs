using System.IO;
using System.Linq;
using System.Text.Json;
using FluentAssertions;
using Xunit;
using YelcoBot.CodeSweep.Domain.Options;

namespace YelcoBot.CodeSweep.Domain.Tests.Options
{
    /// <summary>
    /// The unused-code menu keeps the old codeSweep.unusedMethods.* keys and defaults, so a saved configuration still applies,
    /// and the new options start off.
    /// </summary>
    public class UnusedCodeSettingsTests
    {
        /// <summary>Old keys with the defaults they had before the menu became "unused code".</summary>
        public static TheoryData<string, object> PreservedKeys => new TheoryData<string, object>
        {
            { "codeSweep.unusedMethods.removeUnusedMethods", false },
            { "codeSweep.unusedMethods.includePrivate", true },
            { "codeSweep.unusedMethods.includePrivateProtected", true },
            { "codeSweep.unusedMethods.includeInternal", false },
            { "codeSweep.unusedMethods.includeProtected", false },
            { "codeSweep.unusedMethods.includeProtectedInternal", false },
            { "codeSweep.unusedMethods.includePublic", false },
            { "codeSweep.unusedMethods.protectMarkupReferences", true },
            { "codeSweep.unusedMethods.markupExtensions", ".aspx;.ascx;.master;.asax;.ashx;.asmx;.skin;.xaml;.axaml;.cshtml;.vbhtml;.razor;.xml" },
            { "codeSweep.unusedMethods.protectEventHandlers", true },
            { "codeSweep.unusedMethods.protectNamingConventions", true },
            { "codeSweep.unusedMethods.protectFrameworkEntryPoints", true },
            { "codeSweep.unusedMethods.protectAttributed", true },
            { "codeSweep.unusedMethods.protectStringReferences", true },
        };

        /// <summary>New keys and their defaults.</summary>
        public static TheoryData<string, object> NewKeys => new TheoryData<string, object>
        {
            { "codeSweep.unusedMethods.removeUnusedMembers", false },
            { "codeSweep.unusedMethods.removeUnusedTypes", false },
            { "codeSweep.unusedMethods.protectInheritingTypes", true },
            { "codeSweep.rules.removeDeadCode", false },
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
        public void SweepOptions_NewOptionsStartOff()
        {
            SweepOptions options = new SweepOptions();

            options.EnableRemoveDeadCode.Should().BeFalse();
            options.EnableRemoveUnusedMembers.Should().BeFalse();
            options.EnableRemoveUnusedTypes.Should().BeFalse();
            options.UnusedMethodsProtectInheritingTypes.Should().BeTrue();
            options.IsUnusedCodePhaseEnabled.Should().BeFalse();
        }

        [Theory]
        [InlineData(true, false, false)]
        [InlineData(false, true, false)]
        [InlineData(false, false, true)]
        public void SweepOptions_AnyOfTheThreeEnablesThePhase(bool methods, bool members, bool types)
        {
            SweepOptions options = new SweepOptions
            {
                EnableRemoveUnusedMethods = methods,
                EnableRemoveUnusedMembers = members,
                EnableRemoveUnusedTypes = types,
            };

            options.IsUnusedCodePhaseEnabled.Should().BeTrue();
        }

        [Fact]
        public void SharedLevelsAndProtections_AreEnabledByAnyOfTheThree()
        {
            JsonElement properties = Properties();
            string[] shared = PreservedKeys.Select(row => (string)row[0])
                .Where(k => k != "codeSweep.unusedMethods.removeUnusedMethods" && k != "codeSweep.unusedMethods.markupExtensions")
                .Concat(new[] { "codeSweep.unusedMethods.protectInheritingTypes" })
                .ToArray();

            foreach (string key in shared)
            {
                string enableWhen = properties.GetProperty(key).GetProperty("enableWhen").GetString()!;
                enableWhen.Should().Contain("removeUnusedMethods", key).And.Contain("removeUnusedMembers", key).And.Contain("removeUnusedTypes", key);
            }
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
