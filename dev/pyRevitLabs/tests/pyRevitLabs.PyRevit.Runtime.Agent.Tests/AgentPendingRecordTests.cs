using System;
using System.IO;

using pyRevitLabs.Json.Linq;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    /// <summary>
    /// Covers the provisional record written while a run waits for approval.
    /// </summary>
    public sealed class AgentPendingRecordTests {
        private static AgentRunRequest Request() {
            var request = AgentRunRequest.FromJson(new JObject {
                ["script"] = "pass",
                ["engine"] = "ironpython",
                ["title"] = "Rename template",
            });
            request.RequestId = "req-0123456789ab";
            return request;
        }

        /// <summary>
        /// The provisional record names the run and request and marks it as awaiting approval.
        /// </summary>
        [Fact]
        public void TheRecordSaysTheRunAwaitsApprovalAndNamesTheRequest() {
            var record = AgentPendingRecord.Build(Request(), "abc123", "C:\\runs\\abc123");

            Assert.Equal("pending", record.Value<string>("status"));
            Assert.Equal("awaiting_approval", record.Value<string>("decision"));
            Assert.Equal("abc123", record.Value<string>("run_id"));
            Assert.Equal("req-0123456789ab", record.Value<string>("request_id"));
            Assert.Equal("Rename template", record.Value<string>("title"));
        }

        /// <summary>
        /// The provisional record carries the same caller fields as the request record, so an
        /// interrupted run still says who asked for it and when.
        /// </summary>
        [Fact]
        public void TheRecordSaysWhoSentTheRunAndWhen() {
            var request = Request();

            var record = AgentPendingRecord.Build(request, "abc123", "C:\\runs\\abc123");

            Assert.Equal(request.ToJson().Value<string>("received_utc"), record.Value<string>("received_utc"));
            Assert.Equal(Environment.UserName, record.Value<string>("os_user"));
        }

        /// <summary>
        /// The provisional record carries the reason, session id and document title the final record
        /// carries, so an interrupted run can still be traced to its session and model.
        /// </summary>
        [Fact]
        public void TheRecordNamesTheSessionAndDocumentLikeTheFinalRecord() {
            var request = AgentRunRequest.FromJson(new JObject {
                ["script"] = "pass",
                ["engine"] = "ironpython",
                ["title"] = "Rename template",
                ["reason"] = "The user asked for consistent names",
            });

            var record = AgentPendingRecord.Build(request, "abc123", "C:\\runs\\abc123", "session-1", "Tower.rvt");

            Assert.Equal("The user asked for consistent names", record.Value<string>("reason"));
            Assert.Equal("session-1", record.Value<string>("session_id"));
            Assert.Equal("Tower.rvt", record.Value<string>("document"));
        }

        /// <summary>
        /// Writing leaves a readable response.json in the run folder.
        /// </summary>
        [Fact]
        public void WritingLeavesResponseJsonInTheRunFolder() {
            var runDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(runDir);
            try {
                AgentPendingRecord.Write(Request(), "abc123", runDir);

                var written = JObject.Parse(File.ReadAllText(Path.Combine(runDir, "response.json")));
                Assert.Equal("awaiting_approval", written.Value<string>("decision"));
            }
            finally {
                Directory.Delete(runDir, true);
            }
        }

        /// <summary>
        /// A missing run folder is tolerated because the record is best effort.
        /// </summary>
        [Fact]
        public void AMissingRunFolderDoesNotThrow() {
            var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

            AgentPendingRecord.Write(Request(), "abc123", missing);
        }

        /// <summary>
        /// A read-only response.json is tolerated and left unchanged because the record is best effort.
        /// </summary>
        [Fact]
        public void AReadOnlyExistingRecordDoesNotThrow() {
            var runDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(runDir);
            var path = Path.Combine(runDir, "response.json");
            File.WriteAllText(path, "{}");
            File.SetAttributes(path, FileAttributes.ReadOnly);
            try {
                AgentPendingRecord.Write(Request(), "abc123", runDir);

                Assert.Equal("{}", File.ReadAllText(path));
            }
            finally {
                File.SetAttributes(path, FileAttributes.Normal);
                Directory.Delete(runDir, true);
            }
        }
    }
}
