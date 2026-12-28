using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

using PyRevitLabs.PyRevit.Runtime.Agent;
using pyRevitLabs.Json.Linq;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    public sealed class AgentNewDocumentTests : IDisposable {
        private readonly string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;
        private readonly string template;

        public AgentNewDocumentTests() {
            template = Path.Combine(folder, "default.rte");
            File.WriteAllText(template, string.Empty);
        }

        public void Dispose() => Directory.Delete(folder, true);

        private static string Refusal(string json) =>
            Assert.Throws<AgentException>(() => AgentNewDocument.ParseProject(JObject.Parse(json)).RequireFiles()).Message;

        private static string Refusal(JObject parameters) => Refusal(parameters.ToString());

        private static string FamilyRefusal(JObject parameters) =>
            Assert.Throws<AgentException>(() => AgentNewDocument.ParseFamily(parameters).RequireFiles()).Message;

        private string FamilyTemplateFolder(params string[] relativeFiles) {
            var root = Directory.CreateDirectory(Path.Combine(folder, "Family Templates")).FullName;
            foreach (var file in relativeFiles) {
                var full = Path.Combine(root, file);
                Directory.CreateDirectory(Path.GetDirectoryName(full));
                File.WriteAllText(full, string.Empty);
            }
            return root;
        }

        [Fact]
        public void TheTemplateDefaultsToRevitsDefault() {
            var parameters = new JObject { ["path"] = Path.Combine(folder, "cottage.rvt") };

            var project = AgentNewDocument.ParseProject(parameters);

            Assert.Null(project.Template);
            Assert.Equal(template, project.ResolveTemplate(template));
            Assert.Equal(parameters.Value<string>("path"), project.Path);
        }

        [Fact]
        public void AnExplicitTemplateWins() {
            var other = Path.Combine(folder, "other.rte");
            File.WriteAllText(other, string.Empty);
            var parameters = new JObject { ["path"] = Path.Combine(folder, "a.rvt"), ["template"] = other };

            Assert.Equal(other, AgentNewDocument.ParseProject(parameters).ResolveTemplate(template));
        }

        [Fact]
        public void ANonRvtOrNotFullyQualifiedPathIsRefused() {
            Assert.Contains("absolute", Refusal(new JObject { ["path"] = Path.Combine(folder, "a.rfa") }));
            foreach (var path in new[] { "a.rvt", "C:a.rvt", "\\a.rvt", "/a.rvt", "sub\\a.rvt" })
                Assert.Contains("absolute", Refusal(new JObject { ["path"] = path }));
        }

        [Fact]
        public void AMissingFolderIsRefused() {
            Assert.Contains("does not exist", Refusal(new JObject { ["path"] = Path.Combine(folder, "nope", "a.rvt") }));
        }

        [Fact]
        public void AnExistingFileIsNeverOverwritten() {
            var existing = Path.Combine(folder, "a.rvt");
            File.WriteAllText(existing, string.Empty);

            Assert.Contains("already exists", Refusal(new JObject { ["path"] = existing }));
        }

        [Fact]
        public void AMissingTemplateIsRefused() {
            var path = Path.Combine(folder, "a.rvt");
            var project = AgentNewDocument.ParseProject(new JObject { ["path"] = path });

            Assert.Contains("no default project template", Assert.Throws<AgentException>(() => project.ResolveTemplate(null)).Message);
            Assert.Contains("does not exist", Assert.Throws<AgentException>(() => project.ResolveTemplate(Path.Combine(folder, "x.rte"))).Message);
            Assert.Contains("does not exist", Refusal(new JObject { ["path"] = path, ["template"] = Path.Combine(folder, "x.rte") }));
        }

        [Fact]
        public void AFamilyPathMustBeAnAbsoluteNewRfa() {
            Assert.Contains(".rfa", FamilyRefusal(new JObject { ["path"] = Path.Combine(folder, "a.rvt") }));
            Assert.Contains("absolute", FamilyRefusal(new JObject { ["path"] = "a.rfa" }));
            Assert.Contains("does not exist", FamilyRefusal(new JObject { ["path"] = Path.Combine(folder, "nope", "a.rfa") }));
            var existing = Path.Combine(folder, "a.rfa");
            File.WriteAllText(existing, string.Empty);
            Assert.Contains("already exists", FamilyRefusal(new JObject { ["path"] = existing }));
        }

        [Fact]
        public void AProjectPathIsRefusedForAProjectWithAFamilyExtension() {
            Assert.Contains(".rvt", Refusal(new JObject { ["path"] = Path.Combine(folder, "a.rfa") }));
        }

        [Fact]
        public void AFamilyTemplateMustExistAndBeAnRft() {
            var path = Path.Combine(folder, "a.rfa");
            Assert.Contains("does not exist", FamilyRefusal(new JObject { ["path"] = path, ["template"] = Path.Combine(folder, "x.rft") }));
            Assert.Contains(".rft", FamilyRefusal(new JObject { ["path"] = path, ["template"] = template }));
            var rft = Path.Combine(folder, "t.rft");
            File.WriteAllText(rft, string.Empty);

            var family = AgentNewDocument.ParseFamily(new JObject { ["path"] = path, ["template"] = rft });

            Assert.Equal(rft, family.ResolveFamilyTemplate(null));
            Assert.Equal(path, family.Path);
        }

        [Fact]
        public void TheDefaultFamilyTemplateIsGenericModelInTheTemplateFolder() {
            var root = FamilyTemplateFolder("Generic Model.rft", "Other.rft");

            Assert.Equal(Path.Combine(root, "Generic Model.rft"), AgentNewDocument.FindDefaultFamilyTemplate(root));
        }

        [Fact]
        public void TheDefaultFamilyTemplateIsFoundInALanguageFolder() {
            var root = FamilyTemplateFolder(Path.Combine("English", "Generic Model.rft"));

            Assert.Equal(Path.Combine(root, "English", "Generic Model.rft"), AgentNewDocument.FindDefaultFamilyTemplate(root));
        }

        [Fact]
        public void TheMetricGenericModelTemplateIsTheFallback() {
            var root = FamilyTemplateFolder(Path.Combine("English", "Metric Generic Model.rft"));

            Assert.Equal(Path.Combine(root, "English", "Metric Generic Model.rft"), AgentNewDocument.FindDefaultFamilyTemplate(root));
        }

        [Fact]
        public void TheImperialTemplateWinsOverAMetricOneInAnEarlierFolder() {
            var root = FamilyTemplateFolder(
                Path.Combine("English", "Metric Generic Model.rft"), Path.Combine("English-Imperial", "Generic Model.rft"));

            Assert.Equal(Path.Combine(root, "English-Imperial", "Generic Model.rft"), AgentNewDocument.FindDefaultFamilyTemplate(root));
        }

        [Fact]
        public void TheTitleIsCleanedForThePrompt() {
            var parameters = new JObject { ["path"] = Path.Combine(folder, "a.rvt"), ["title"] = "New\r\nhouse" };

            Assert.Equal("New house", AgentNewDocument.ParseProject(parameters).Title);
            parameters.Remove("title");
            Assert.Null(AgentNewDocument.ParseProject(parameters).Title);
        }

        [Theory]
        [InlineData("x\n\n", "line break")]
        [InlineData("x\u202E", "line break")]
        [InlineData("..", "'.' or '..' folder")]
        [InlineData(".", "'.' or '..' folder")]
        public void APathOrTemplateThatWouldNotReadAsWrittenIsRefused(string segment, string reason) {
            string Named(string extension) => folder + "\\" + segment + "\\a" + extension;
            var project = new JObject { ["path"] = Path.Combine(folder, "a.rvt") };
            var family = new JObject { ["path"] = Path.Combine(folder, "a.rfa") };

            Assert.Contains(reason, Refusal(new JObject { ["path"] = Named(".rvt") }));
            Assert.Contains(reason, FamilyRefusal(new JObject { ["path"] = Named(".rfa") }));
            project["template"] = Named(".rte");
            family["template"] = Named(".rft");
            Assert.StartsWith("'template'", Refusal(project));
            Assert.Contains(reason, Refusal(project));
            Assert.Contains(reason, FamilyRefusal(family));
        }

        [Fact]
        public void APathOrTemplateTooLongForThePromptIsRefused() {
            string Named(int length, string extension) => "C:\\" + new string(' ', length - 3 - extension.Length) + extension;
            var longest = Named(AgentNewDocument.MaxPathLength, ".rvt");
            var tooLong = AgentNewDocument.MaxPathLength + 1;

            Assert.Equal(longest, AgentNewDocument.ParseProject(new JObject { ["path"] = longest }).Path);
            Assert.StartsWith("'path' is longer than", Refusal(new JObject { ["path"] = Named(tooLong, ".rvt") }));
            Assert.StartsWith("'template' is longer than", Refusal(new JObject { ["path"] = longest, ["template"] = Named(tooLong, ".rte") }));
        }

        [Fact]
        public void ParsingNeverTouchesTheNamedFiles() {
            var missing = Path.Combine(folder, "nope", "a.rvt");

            var project = AgentNewDocument.ParseProject(new JObject { ["path"] = missing, ["template"] = Path.Combine(folder, "x.rte") });

            Assert.Equal(missing, project.Path);
            Assert.Equal(project.Template, project.ResolveTemplate(null));
        }

        [Fact]
        public void AnUnreadableFamilyTemplateFolderAsksForATemplate() {
            var root = new DirectoryInfo(FamilyTemplateFolder("Generic Model.rft"));
            var denied = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.ListDirectory, AccessControlType.Deny);
            var security = root.GetAccessControl();
            security.AddAccessRule(denied);
            root.SetAccessControl(security);
            try {
                var refusal = Assert.Throws<AgentException>(() => AgentNewDocument.FindDefaultFamilyTemplate(root.FullName));

                Assert.Equal("invalid_params", refusal.Code);
                Assert.Contains("Pass 'template'", refusal.Message);
            }
            finally {
                security.RemoveAccessRule(denied);
                root.SetAccessControl(security);
            }
        }

        [Fact]
        public void AMissingDefaultFamilyTemplateNamesWhatWasSearchedAndAsksForOne() {
            var root = FamilyTemplateFolder(Path.Combine("English", "Other.rft"));

            var message = Assert.Throws<AgentException>(() => AgentNewDocument.FindDefaultFamilyTemplate(root)).Message;

            Assert.Contains("Generic Model.rft", message);
            Assert.Contains(root, message);
            Assert.Contains(Path.Combine(root, "English"), message);
            Assert.Contains("Pass 'template'", message);
            Assert.Contains("no family template folder", Assert.Throws<AgentException>(() => AgentNewDocument.FindDefaultFamilyTemplate(null)).Message);
            Assert.Contains("no family template folder", Assert.Throws<AgentException>(() => AgentNewDocument.FindDefaultFamilyTemplate(Path.Combine(folder, "nope"))).Message);
        }
    }
}
