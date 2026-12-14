using System;
using System.IO;

using PyRevitLabs.PyRevit.Runtime.Agent;
using pyRevitLabs.Json.Linq;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    public sealed class AgentNewProjectTests : IDisposable {
        private readonly string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;
        private readonly string template;

        public AgentNewProjectTests() {
            template = Path.Combine(folder, "default.rte");
            File.WriteAllText(template, string.Empty);
        }

        public void Dispose() => Directory.Delete(folder, true);

        private static string Refusal(string json, string defaultTemplate) =>
            Assert.Throws<AgentException>(() => AgentNewProject.Parse(JObject.Parse(json), defaultTemplate)).Message;

        [Fact]
        public void TheTemplateDefaultsToRevitsDefault() {
            var parameters = new JObject { ["path"] = Path.Combine(folder, "cottage.rvt") };

            var project = AgentNewProject.Parse(parameters, template);

            Assert.Equal(template, project.Template);
            Assert.Equal(parameters.Value<string>("path"), project.Path);
        }

        [Fact]
        public void AnExplicitTemplateWins() {
            var other = Path.Combine(folder, "other.rte");
            File.WriteAllText(other, string.Empty);
            var parameters = new JObject { ["path"] = Path.Combine(folder, "a.rvt"), ["template"] = other };

            Assert.Equal(other, AgentNewProject.Parse(parameters, template).Template);
        }

        [Fact]
        public void ARelativeOrNonRvtPathIsRefused() {
            Assert.Contains("absolute", Refusal("{\"path\":\"a.rvt\"}", template));
            Assert.Contains("absolute", Refusal(new JObject { ["path"] = Path.Combine(folder, "a.rfa") }.ToString(), template));
        }

        [Fact]
        public void AMissingFolderIsRefused() {
            Assert.Contains("does not exist", Refusal(new JObject { ["path"] = Path.Combine(folder, "nope", "a.rvt") }.ToString(), template));
        }

        [Fact]
        public void AnExistingFileIsNeverOverwritten() {
            var existing = Path.Combine(folder, "a.rvt");
            File.WriteAllText(existing, string.Empty);

            Assert.Contains("already exists", Refusal(new JObject { ["path"] = existing }.ToString(), template));
        }

        [Fact]
        public void AMissingTemplateIsRefused() {
            var path = Path.Combine(folder, "a.rvt");

            Assert.Contains("no default project template", Refusal(new JObject { ["path"] = path }.ToString(), null));
            Assert.Contains("does not exist", Refusal(new JObject { ["path"] = path, ["template"] = Path.Combine(folder, "x.rte") }.ToString(), template));
        }
    }
}
