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

        /// <summary>
        ///     Regression for #4548: output that lost its middle shows where, though it fits the cap.
        /// </summary>
        [Fact]
        [Trait("Purpose", "Regression")]
        public void OutputThatFitsButHasAGapIsMarkedThere() {
            var marked = AgentTextCut.MarkGapAndKeepEnds("headtail", 4, 64 * 1024);

            Assert.Equal("head" + AgentTextCut.Marker + "tail", marked);
        }

        /// <summary>
        ///     Regression for #4548: a marker that no longer fits is not cut into pieces.
        /// </summary>
        [Theory]
        [InlineData(65_501)]
        [InlineData(65_530)]
        [InlineData(65_536)]
        [InlineData(65_537)]
        [Trait("Purpose", "Regression")]
        public void OutputWithAGapNearTheCapHoldsOneWholeMarker(int length) {
            const int cap = 64 * 1024;
            var gapAt = length - (cap / 2 + 1);
            var output = new string('h', gapAt) + new string('t', length - gapAt);

            var marked = AgentTextCut.MarkGapAndKeepEnds(output, gapAt, cap);

            Assert.True(marked.Length <= cap);
            var parts = marked.Split(new[] { AgentTextCut.Marker }, System.StringSplitOptions.None);
            Assert.Equal(2, parts.Length);
            Assert.All(parts[0], character => Assert.Equal('h', character));
            Assert.All(parts[1], character => Assert.Equal('t', character));
        }

        /// <summary>
        ///     Regression for #4548: text from behind the gap never reads as continuing the start.
        /// </summary>
        [Fact]
        [Trait("Purpose", "Regression")]
        public void AGapFarFromTheMiddleStaysAtTheMarker() {
            const int cap = 64 * 1024;

            var marked = AgentTextCut.MarkGapAndKeepEnds(new string('h', cap) + "t", cap, cap);

            Assert.Equal(cap, marked.Length);
            Assert.EndsWith("h" + AgentTextCut.Marker + "t", marked);
        }

        [Theory]
        [InlineData(100)]
        [InlineData(101)]
        [InlineData(102)]
        [InlineData(103)]
        public void NeitherEndSplitsASurrogatePair(int budget) {
            var output = string.Concat(Enumerable.Repeat("\U0001F600", 200));

            var byChars = AgentTextCut.KeepEndsOfChars(output, budget);
            var byBytes = AgentTextCut.KeepEndsOfUtf8(output, budget);

            var strict = new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true);
            Assert.InRange(byChars.Length, 1, budget);
            Assert.True(strict.GetByteCount(byChars) > 0);
            Assert.InRange(strict.GetByteCount(byBytes), 1, budget);
        }

        /// <summary>
        ///     Regression for #4548: cutting marked output again keeps no piece of the old marker.
        /// </summary>
        [Theory]
        [InlineData(32_768, 4_070)]
        [InlineData(4_070, 32_768)]
        [Trait("Purpose", "Regression")]
        public void ASecondCutDoesNotSplitTheMarker(int headLength, int tailLength) {
            var marked = new string('h', headLength) + AgentTextCut.Marker + new string('t', tailLength);

            var cut = AgentTextCut.KeepEndsOfUtf8(marked, 8 * 1024);

            Assert.True(System.Text.Encoding.UTF8.GetByteCount(cut) <= 8 * 1024);
            var parts = cut.Split(new[] { AgentTextCut.Marker }, System.StringSplitOptions.None);
            Assert.Equal(2, parts.Length);
            Assert.All(parts[0], character => Assert.Equal('h', character));
            Assert.All(parts[1], character => Assert.Equal('t', character));
        }

        [Fact]
        public void TheUtf8BudgetCountsBytes() {
            var cut = AgentTextCut.KeepEndsOfUtf8(new string('ä', 10_000), 1024);

            Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(cut), 1020, 1024);
        }
    }
}
