using FluentAssertions;
using Microsoft.CodeAnalysis;
using Xunit;
using YelcoBot.CodeSweep.Domain.Options;
using static YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode.UnusedCodeTest;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.Tests.UnusedCode
{
    /// <summary>
    /// The main switch of the section and its six removal checks: off removes nothing whatever is checked; on removes
    /// only what is checked.
    /// </summary>
    public class UnusedCodeSwitchTests
    {
        /// <summary>One unused element of each kind; the markers identify them in the result.</summary>
        private const string Code = @"internal class Spare
{
}

public class Sample
{
    private int _field;

    public int Run()
    {
        void Local() { }
        Label: ;
        return 1;
        Run();
    }

    private void Method() { }
}";

        /// <summary>Marker of each kind, in the order of the six checks.</summary>
        private static readonly string[] Markers = { "Method()", "_field", "class Spare", "Run();", "Local()", "Label:" };

        [Fact]
        public async Task MainSwitchOff_WithTheSixChecked_RemovesNothing()
        {
            SweepOptions options = Checked(new SweepOptions { EnableUnusedCode = false }, 0, 1, 2, 3, 4, 5);

            string result = await CleanAsync(Code, LanguageNames.CSharp, options);

            result.Should().Be(Code);
        }

        [Fact]
        public async Task MainSwitchOn_WithNothingChecked_RemovesNothing()
        {
            string result = await CleanAsync(Code, LanguageNames.CSharp, new SweepOptions { EnableUnusedCode = true, UnusedMethodsIncludeInternal = true, EnableRemoveEmptyNamespaces = false, EnableDeleteEmptyFiles = false });

            result.Should().Be(Code);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        [InlineData(5)]
        public async Task MainSwitchOn_RemovesOnlyTheCheckedKind(int which)
        {
            SweepOptions options = Checked(new SweepOptions { EnableUnusedCode = true }, which);

            string result = await CleanAsync(Code, LanguageNames.CSharp, options);

            for (int i = 0; i < Markers.Length; i++)
            {
                if (i == which)
                {
                    result.Should().NotContain(Markers[i], "check {0} is on", i);
                }
                else
                {
                    result.Should().Contain(Markers[i], "check {0} is off", i);
                }
            }
        }

        /// <summary>Turns on the given checks: methods, members, types, unreachable code, local functions, labels.</summary>
        private static SweepOptions Checked(SweepOptions options, params int[] which)
        {
            options.UnusedMethodsIncludeInternal = true;
            foreach (int i in which)
            {
                switch (i)
                {
                    case 0: options.EnableRemoveUnusedMethods = true; break;
                    case 1: options.EnableRemoveUnusedMembers = true; break;
                    case 2: options.EnableRemoveUnusedTypes = true; break;
                    case 3: options.EnableRemoveUnreachableCode = true; break;
                    case 4: options.EnableRemoveUnusedLocalFunctions = true; break;
                    default: options.EnableRemoveUnusedLabels = true; break;
                }
            }

            return options;
        }
    }
}
