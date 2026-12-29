using System;
using System.IO;

using PyRevitLabs.PyRevit.Runtime.Agent;
using pyRevitLabs.Json.Linq;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    public sealed class AgentOpenDocumentTests : IDisposable {
        private readonly string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;

        public void Dispose() => Directory.Delete(folder, true);

        private string Existing(string name) {
            var path = Path.Combine(folder, name);
            File.WriteAllText(path, string.Empty);
            return path;
        }

        private static string Refusal(string path) =>
            Assert.Throws<AgentException>(() => AgentOpenDocument.Parse(new JObject { ["path"] = path }).RequireFile()).Message;

        [Fact]
        public void AProjectOrFamilyFileIsAccepted() {
            Assert.Equal(Existing("a.rvt"), AgentOpenDocument.Parse(new JObject { ["path"] = Path.Combine(folder, "a.rvt") }).Path);
            Assert.Equal(Existing("b.RFA"), AgentOpenDocument.Parse(new JObject { ["path"] = Path.Combine(folder, "b.RFA") }).Path);
        }

        [Fact]
        public void APathIsRequiredAbsoluteRevitAndExisting() {
            Assert.Contains("required", Refusal(null));
            Assert.Contains("absolute", Refusal("a.rvt"));
            Assert.Contains(".rvt or .rfa", Refusal(Existing("c.rte")));
            Assert.Contains("does not exist", Refusal(Path.Combine(folder, "missing.rvt")));
        }

        [Theory]
        [InlineData("C:\\Work\\house.rvt\n\n\\other.rvt")]
        [InlineData("C:\\Work\\a\u202Etvr.rvt")]
        [InlineData("C:\\Work\\a\u2028b.rvt")]
        public void APathThatWouldNotReadAsWrittenIsRefused(string path) {
            Assert.Contains("'path' contains a line break", Refusal(path));
        }

        [Theory]
        [InlineData(@"C:\Work\..\Private\other.rvt")]
        [InlineData("C:/Work/./other.rvt")]
        [InlineData(@"C:\Work\.. \other.rvt")]
        public void APathWithADotSegmentIsRefused(string path) {
            Assert.Contains("'path' contains a '.' or '..' folder", Refusal(path));
        }

        [Fact]
        public void APathTooLongForThePromptIsRefused() {
            Assert.StartsWith("'path' is longer than", Refusal("C:\\" + new string('a', AgentNewDocument.MaxPathLength) + ".rvt"));
        }

        [Fact]
        public void DotsInsideNamesAreAccepted() {
            const string path = @"C:\Work\v1..2\.drafts\house.v2.rvt";

            Assert.Equal(path, AgentOpenDocument.Parse(new JObject { ["path"] = path }).Path);
        }

        [Fact]
        public void ParsingNeverTouchesTheFile() {
            var missing = Path.Combine(folder, "missing.rvt");

            Assert.Equal(missing, AgentOpenDocument.Parse(new JObject { ["path"] = missing }).Path);
        }

        [Fact]
        public void PathsAreComparedByFullPathIgnoringCaseAndSeparators() {
            Assert.True(AgentOpenDocument.IsSamePath(Path.Combine(folder, "a.rvt"), Path.Combine(folder, "A.RVT")));
            Assert.True(AgentOpenDocument.IsSamePath(Path.Combine(folder, "sub", "..", "a.rvt"), Path.Combine(folder, "a.rvt")));
            Assert.False(AgentOpenDocument.IsSamePath(Path.Combine(folder, "a.rvt"), Path.Combine(folder, "b.rvt")));
            Assert.False(AgentOpenDocument.IsSamePath(string.Empty, Path.Combine(folder, "a.rvt")));
            Assert.False(AgentOpenDocument.IsSamePath(null, Path.Combine(folder, "a.rvt")));
        }

        [Theory]
        [InlineData(@"C:\Work\house.rvt", @"c:/work/HOUSE.rvt", true)]
        [InlineData(@"C:\Work\house.rvt", @"C:\Work\cottage.rvt", false)]
        [InlineData(@"C:\Work~1\house.rvt", @"c:\WORK~1\house.rvt", true)]
        [InlineData(@"C:\Work~1\house.rvt", @"C:/Work~1/house.rvt", false)]
        [InlineData("", @"C:\Work~1\house.rvt", false)]
        public void AnOpenDocumentIsMatchedWithoutExpandingAShortName(string open, string requested, bool matches) {
            var request = AgentOpenDocument.Parse(new JObject { ["path"] = requested });

            Assert.Equal(matches, request.MatchesWithoutDisk(open));
            Assert.Equal(requested.Contains('~'), request.MayHoldShortName);
        }

        [Fact]
        public void AWorksharedProjectIsRefusedWithAWayToOpenIt() {
            var refusal = AgentOpenDocument.WorksharedRefusal(Path.Combine(folder, "a.rvt"));

            Assert.Equal("invalid_params", refusal.Code);
            Assert.Contains("workshared", refusal.Message);
            Assert.Contains("Create New Local", refusal.Message);
        }
    }
}
