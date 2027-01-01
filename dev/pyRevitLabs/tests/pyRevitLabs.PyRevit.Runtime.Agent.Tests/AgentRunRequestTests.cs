using System;
using System.Diagnostics;
using System.IO;
using PyRevitLabs.PyRevit.Runtime.Agent;
using pyRevitLabs.Json.Linq;
using pyRevitLabs.PyRevit;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    public sealed class AgentRunRequestTests {
        private static JObject Run(string title = null, string workspace = null) {
            var parameters = new JObject { ["script"] = "pass", ["engine"] = "ironpython" };
            if (title != null)
                parameters["title"] = title;
            if (workspace != null)
                parameters["workspace"] = workspace;
            return parameters;
        }

        /// <summary>Regression for #4517: a run refused while queued left no record for a caller that was gone.</summary>
        [Theory]
        [Trait("Purpose", "Regression")]
        [InlineData(false, false, null, null)]
        [InlineData(true, false, null, "not_run")]
        [InlineData(true, false, "unknown", "unknown")]
        [InlineData(true, true, null, null)]
        [InlineData(false, false, "not_run", "not_run")]
        public void ARefusalSaysNotRunOnlyBetweenArrivalAndTheStart(bool queued, bool admitted, string outcome, string expected) {
            var request = AgentRunRequest.FromJson(Run());
            request.Queued = queued;
            request.Admitted = admitted;
            var refusal = new AgentException("engine_locked", "Locked.");
            if (outcome != null)
                refusal.Details["outcome"] = outcome;

            Assert.Equal(expected == "not_run", request.MarkIfNotRun(refusal));

            Assert.Equal(expected, refusal.Details.Value<string>("outcome"));
            Assert.Equal("engine_locked", refusal.Code);
        }

        [Fact]
        public void AnEnginePinnedAfterTheRequestArrivedRefusesTheOtherEngine() {
            var pinned = AgentRunRequest.FromJson(Run());
            var parameters = Run();
            parameters["engine"] = "cpython";
            var other = AgentRunRequest.FromJson(parameters);

            PyRevitConfigs.ManagedKey = PyRevitConsts.ConfigsAgentEngineKey;
            try {
                AgentRunRequest.RequireEngineAllowed(pinned.Engine);
                var refused = Assert.Throws<AgentException>(() => AgentRunRequest.RequireEngineAllowed(other.Engine));

                Assert.Equal("engine_locked", refused.Code);
            }
            finally {
                PyRevitConfigs.ManagedKey = null;
            }
        }

        [Theory]
        [InlineData(@"\\server\share")]
        [InlineData("//server/share")]
        [InlineData(@"\/server/share")]
        [InlineData(@"/\server\share")]
        [InlineData(@"\\?\C:\Windows")]
        public void NetworkAndDeviceWorkspacesAreRefused(string workspace) {
            var refused = Assert.Throws<AgentException>(() => AgentRunRequest.FromJson(Run(workspace: workspace)));

            Assert.Equal("invalid_params", refused.Code);
        }

        [Fact]
        public void ALocalFolderIsAcceptedAsTheWorkspace() {
            var folder = Path.GetTempPath();

            Assert.Equal(Path.GetFullPath(folder), AgentRunRequest.FromJson(Run(workspace: folder)).Workspace);
        }

        [Fact]
        public void AWorkspaceThatIsOrIsBehindAJunctionIsRefused() {
            var root = Path.Combine(Path.GetTempPath(), "agent-workspace-" + Guid.NewGuid().ToString("N"));
            var real = Path.Combine(root, "real");
            var link = Path.Combine(root, "link");
            Directory.CreateDirectory(Path.Combine(real, "inner"));
            try {
                Assert.True(TryCreateJunction(link, real, out var error), "mklink /J failed: " + error);

                var linked = Assert.Throws<AgentException>(() => AgentRunRequest.FromJson(Run(workspace: link)));
                var behind = Assert.Throws<AgentException>(() => AgentRunRequest.FromJson(Run(workspace: Path.Combine(link, "inner"))));

                Assert.Equal("invalid_params", linked.Code);
                Assert.Contains(link, linked.Message);
                Assert.Equal("invalid_params", behind.Code);
                Assert.Contains(link, behind.Message);
                if (!TempRootIsBehindALink())
                    Assert.Equal(real, AgentRunRequest.FromJson(Run(workspace: real)).Workspace);
            }
            finally {
                if (Directory.Exists(link))
                    Directory.Delete(link);
                Directory.Delete(root, true);
            }
        }

        private static bool TempRootIsBehindALink() {
            for (var folder = new DirectoryInfo(Path.GetFullPath(Path.GetTempPath())); folder != null; folder = folder.Parent)
                if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    return true;
            return false;
        }

        private static bool TryCreateJunction(string link, string target, out string error) {
            var start = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using (var process = Process.Start(start)) {
                error = process.StandardError.ReadToEnd();
                process.WaitForExit();
                return process.ExitCode == 0;
            }
        }

        [Fact]
        public void TheRequestRecordSaysWhoSentItAndWhenItArrived() {
            var parameters = Run(title: "Count doors");
            parameters["client"] = "claude-code\r\nAdded: 0";
            var request = AgentRunRequest.FromJson(parameters);
            request.RevitUser = "jdoe";

            var record = request.ToJson();

            Assert.Equal("claude-code Added: 0", record.Value<string>("client"));
            Assert.Equal(Environment.UserName, record.Value<string>("os_user"));
            Assert.Equal("jdoe", record.Value<string>("revit_user"));
            var received = record["received_utc"];
            Assert.Equal(JTokenType.String, received.Type);
            Assert.EndsWith("Z", received.Value<string>());
            Assert.Equal(AgentRunRequest.UtcText(request.ReceivedUtc), received.Value<string>());
        }

        [Fact]
        public void ALongClientNameIsCutWithoutSplittingACharacter() {
            var parameters = Run();
            parameters["client"] = new string('a', AgentActivity.MaxClientLength - 1) + "\U0001F6AA" + "b";

            Assert.Equal(new string('a', AgentActivity.MaxClientLength - 1), AgentRunRequest.FromJson(parameters).Client);
        }

        [Fact]
        public void ARequestFromACallerThatNamesNoClientRecordsNone() {
            var parameters = Run();
            parameters["client"] = 42;

            Assert.Null(AgentRunRequest.FromJson(parameters).ToJson().Value<string>("client"));
            Assert.Null(AgentRunRequest.FromJson(Run()).ToJson().Value<string>("client"));
        }

        [Fact]
        public void TitlesLoseLineBreaksAndFormatCharactersButKeepEmoji() {
            var request = AgentRunRequest.FromJson(Run(title: "Door \U0001F6AA fix\r\nAdded: 0\t\u2028x\u200By\u202Ez"));

            Assert.Equal("Door \U0001F6AA fix Added: 0 x y z", request.Title);
        }

        [Fact]
        public void LongTitlesAreCutWithoutSplittingACharacter() {
            var request = AgentRunRequest.FromJson(Run(title: new string('a', 198) + "\U0001F6AA" + new string('b', 500)));

            Assert.Equal(new string('a', 198) + "…", request.Title);
        }
    }
}
