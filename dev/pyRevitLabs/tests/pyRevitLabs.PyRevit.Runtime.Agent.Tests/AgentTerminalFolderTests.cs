using System;
using System.IO;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    public sealed class AgentTerminalFolderTests : IDisposable {
        private readonly string root = Path.Combine(Path.GetTempPath(), "pyrevit-terminal-" + Guid.NewGuid().ToString("N"));

        public void Dispose() {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }

        [Fact]
        public void PyRevitsOwnFolderIsCreated() {
            new AgentTerminalFolder(null, root, isOwned: true).Prepare();

            Assert.True(Directory.Exists(root));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("Families")]
        public void AMissingConfiguredFolderIsReportedAndNotCreated(string name) {
            Assert.Throws<DirectoryNotFoundException>(() => new AgentTerminalFolder(name, root).Prepare());

            Assert.False(Directory.Exists(root));
        }

        [Fact]
        public void AnExistingConfiguredFolderIsAccepted() {
            Directory.CreateDirectory(root);

            new AgentTerminalFolder("Families", root).Prepare();
        }
    }
}
