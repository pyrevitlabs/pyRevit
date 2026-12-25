using System.Linq;
using PyRevitLabs.PyRevit.Runtime.Agent;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    public sealed class AgentTextCutTests {
        [Fact]
        public void TextWithinTheBudgetIsReturnedWhole() {
            Assert.Equal("abc", AgentTextCut.KeepEndsOfChars("abc", 3));
            Assert.Equal("äö", AgentTextCut.KeepEndsOfUtf8("äö", 4));
        }

        /// <summary>
        ///     Regression for #4548: the recorded output keeps the verdict printed last.
        /// </summary>
        [Fact]
        [Trait("Purpose", "Regression")]
        public void LongOutputKeepsItsStartAndItsVerdict() {
            var output = "first error\n" + new string('x', 200_000) + "\nFINAL VERDICT: 3 failures";

            var cut = AgentTextCut.KeepEndsOfChars(output, 64 * 1024);

            Assert.Equal(64 * 1024, cut.Length);
            Assert.StartsWith("first error\n", cut);
            Assert.EndsWith("\nFINAL VERDICT: 3 failures", cut);
            Assert.Contains(AgentTextCut.Marker, cut);
        }

        [Theory]
        [InlineData(100)]
        [InlineData(101)]
        [InlineData(102)]
        [InlineData(103)]
        public void NeitherEndSplitsASurrogatePair(int budget) {
            var output = string.Concat(Enumerable.Repeat("\U0001F600", 200));

            foreach (var cut in new[] { AgentTextCut.KeepEndsOfChars(output, budget), AgentTextCut.KeepEndsOfUtf8(output, budget) }) {
                var strict = new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true);
                Assert.True(strict.GetByteCount(cut) > 0);
                Assert.True(cut.Length <= budget);
            }
        }

        [Fact]
        public void TheUtf8BudgetCountsBytes() {
            var cut = AgentTextCut.KeepEndsOfUtf8(new string('ä', 10_000), 1024);

            Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(cut), 1020, 1024);
        }
    }
}
