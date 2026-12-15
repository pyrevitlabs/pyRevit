using System;
using System.IO;
using System.Text;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    public sealed class AgentAtomicFileTests : IDisposable {
        private readonly string folder = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "agent-atomic-" + Guid.NewGuid().ToString("N"))).FullName;

        public void Dispose() {
            Directory.Delete(folder, true);
        }

        [Fact]
        public void AWrittenFileHoldsAllOfTheTextAndNoTemporaryFileIsLeft() {
            var path = Path.Combine(folder, "result.json");

            AgentAtomicFile.WriteAllText(path, "{\"rows\":[1,2,3]}", new UTF8Encoding(false));

            Assert.Equal("{\"rows\":[1,2,3]}", File.ReadAllText(path));
            Assert.False(File.Exists(path + AgentAtomicFile.TempSuffix));
        }

        /// <summary>
        /// Regression for pyrevitlabs/pyRevit#4476: a rename that fails after the text was written
        /// leaves no result file and no temporary file.
        /// </summary>
        [Fact]
        [Trait("Purpose", "Regression")]
        public void AFailedWriteLeavesNoFileAtThePathAndNoTemporaryFile() {
            var path = Path.Combine(folder, "result.json");
            Directory.CreateDirectory(path);

            Assert.ThrowsAny<IOException>(() => AgentAtomicFile.WriteAllText(path, "{}", new UTF8Encoding(false)));

            Assert.False(File.Exists(path));
            Assert.False(File.Exists(path + AgentAtomicFile.TempSuffix));
        }

        /// <summary>
        /// Regression for pyrevitlabs/pyRevit#4476: a write that fails after part of the text
        /// reached the disk leaves no result file and no partial temporary file.
        /// </summary>
        [Fact]
        [Trait("Purpose", "Regression")]
        public void AWriteThatFailsPartwayLeavesNoPartialFile() {
            var path = Path.Combine(folder, "result.json");

            Assert.Throws<IOException>(() => AgentAtomicFile.Write(path, temp => {
                File.WriteAllText(temp, "{\"rows\":[1,2,");
                throw new IOException("There is not enough space on the disk.");
            }));

            Assert.False(File.Exists(path));
            Assert.False(File.Exists(path + AgentAtomicFile.TempSuffix));
        }
    }
}
