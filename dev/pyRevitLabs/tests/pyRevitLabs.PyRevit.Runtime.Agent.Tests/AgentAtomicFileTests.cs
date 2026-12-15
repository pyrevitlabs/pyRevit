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

        [Fact]
        public void AFailedWriteLeavesNoFileAtThePathAndNoTemporaryFile() {
            var path = Path.Combine(folder, "result.json");
            Directory.CreateDirectory(path);

            Assert.ThrowsAny<IOException>(() => AgentAtomicFile.WriteAllText(path, "{}", new UTF8Encoding(false)));

            Assert.False(File.Exists(path));
            Assert.False(File.Exists(path + AgentAtomicFile.TempSuffix));
        }
    }
}
