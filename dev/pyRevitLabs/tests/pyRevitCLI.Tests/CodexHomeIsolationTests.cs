using System;
using System.IO;
using System.Linq;

namespace pyRevitCLI.Tests;

/// <summary>Proves ordinary test runs cannot reach a developer's real <c>CODEX_HOME</c>.</summary>
[Collection(CliGlobalState.Name)]
[Trait("Environment", "HostFree")]
[Trait("Level", "Integration")]
public class CodexHomeIsolationTests : IDisposable {
    private readonly string temp = Directory.CreateTempSubdirectory("pyrevit-codex-isolation-").FullName;
    private readonly string previousEnv = Environment.GetEnvironmentVariable("CODEX_HOME");
    private readonly Func<string, bool> previousFound = PyRevitCLIAgentCmds.ClientToolFound;
    private readonly Func<string> previousHome = CodexMcpClient.HomeFolder;

    public void Dispose() {
        Environment.SetEnvironmentVariable("CODEX_HOME", previousEnv);
        PyRevitCLIAgentCmds.ClientToolFound = previousFound;
        CodexMcpClient.HomeFolder = previousHome;
        Directory.Delete(temp, recursive: true);
    }


    [Fact]
    public void TheTestSuiteStartsWithTheCodexHomeSeamCleared() {
        Assert.True(string.IsNullOrWhiteSpace(CodexMcpClient.CodexHomeOverride()));
    }

    [Fact]
    public void AFallbackInstallNeverTouchesAnEnvironmentCodexHome() {
        var sentinel = Directory.CreateDirectory(Path.Combine(temp, "real-codex-home")).FullName;
        var home = Directory.CreateDirectory(Path.Combine(temp, "home")).FullName;
        Environment.SetEnvironmentVariable("CODEX_HOME", sentinel);
        PyRevitCLIAgentCmds.ClientToolFound = tool => false;
        CodexMcpClient.HomeFolder = () => home;

        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Codex, project: false);

        Assert.Empty(Directory.GetFileSystemEntries(sentinel));
        Assert.True(File.Exists(Path.Combine(home, ".codex", "config.toml")));
    }
}
