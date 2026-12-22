using System.Linq;
using System;
using System.IO;

using pyRevitLabs.Json.Linq;

namespace pyRevitCLI.Tests;

[Collection(CliGlobalState.Name)]
[Trait("Environment", "HostFree")]
[Trait("Level", "Integration")]
public class AgentSetupDetectionTests : IDisposable {
    private readonly Func<string, bool> previousFound = PyRevitCLIAgentCmds.ClientToolFound;
    private readonly Func<string> previousCodexHome = CodexMcpClient.CodexHomeOverride;
    private readonly Func<string> previousCopilotHome = CopilotMcpClient.CopilotHomeOverride;
    private readonly string home = Directory.CreateTempSubdirectory("pyrevit-setup-home-").FullName;
    private readonly string appData;

    public AgentSetupDetectionTests() {
        appData = Path.Combine(home, "AppData");
        Directory.CreateDirectory(appData);
        PyRevitCLIAgentCmds.ClientToolFound = tool => false;
        CodexMcpClient.CodexHomeOverride = () => null;
        CopilotMcpClient.CopilotHomeOverride = () => null;
    }

    public void Dispose() {
        CodexMcpClient.CodexHomeOverride = previousCodexHome;
        CopilotMcpClient.CopilotHomeOverride = previousCopilotHome;
        PyRevitCLIAgentCmds.ClientToolFound = previousFound;
        Directory.Delete(home, recursive: true);
    }

    private string Write(string text, params string[] parts) {
        var path = Path.Combine(new[] { home }.Concat(parts).ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text);
        return path;
    }

    private static string Quoted(string value) => pyRevitLabs.Json.JsonConvert.ToString(value);

    private static McpClient Client(string kind) => McpClient.For(Enum.Parse<McpClientKind>(kind));

    [Theory]
    [InlineData("Claude", "claude")]
    [InlineData("Codex", "codex")]
    [InlineData("OpenCode", "opencode")]
    [InlineData("Copilot", "copilot")]
    public void ToolClientsAreDetectedThroughTheirExecutable(string kind, string tool) {
        PyRevitCLIAgentCmds.ClientToolFound = name => name == tool;

        Assert.True(Client(kind).IsDetected(home, appData));
    }

    [Theory]
    [InlineData("Claude", ".claude")]
    [InlineData("Codex", ".codex")]
    [InlineData("OpenCode", ".config/opencode")]
    [InlineData("Copilot", ".copilot")]
    public void ToolClientsAreNotDetectedFromAConfigFolderAlone(string kind, string folder) {
        Directory.CreateDirectory(Path.Combine(home, folder));

        Assert.False(Client(kind).IsDetected(home, appData));
    }

    [Fact]
    public void CursorIsDetectedFromItsConfigFolder() {
        Assert.False(Client("Cursor").IsDetected(home, appData));
        Directory.CreateDirectory(Path.Combine(home, ".cursor"));

        Assert.True(Client("Cursor").IsDetected(home, appData));
    }

    [Fact]
    public void VSCodeIsDetectedFromItsUserFolderUnderAppData() {
        Assert.False(Client("VSCode").IsDetected(home, appData));
        Directory.CreateDirectory(Path.Combine(appData, "Code", "User"));

        Assert.True(Client("VSCode").IsDetected(home, appData));
    }

    [Fact]
    public void DetectionDoesNotCreateFolders() {
        foreach (var client in McpClient.All)
            client.IsDetected(home, appData);

        Assert.Empty(Directory.GetFileSystemEntries(appData));
        Assert.Equal(new[] { appData }, Directory.GetFileSystemEntries(home));
    }

    [Theory]
    [InlineData("Claude")]
    [InlineData("Codex")]
    [InlineData("Cursor")]
    [InlineData("VSCode")]
    [InlineData("OpenCode")]
    [InlineData("Copilot")]
    public void NoConfigMeansNotRegistered(string kind) {
        Assert.Equal(RegistrationState.NotRegistered, Client(kind).GetRegistration(home, appData));
    }

    [Theory]
    [InlineData("Claude", ".claude.json", "mcpServers")]
    [InlineData("Cursor", ".cursor/mcp.json", "mcpServers")]
    [InlineData("VSCode", "AppData/Code/User/mcp.json", "servers")]
    [InlineData("Copilot", ".copilot/mcp-config.json", "mcpServers")]
    public void JsonRegistrationStateFollowsTheCommand(string kind, string file, string key) {
        var client = Client(kind);
        string Config(string entry) => "{\"" + key + "\":{" + entry + "}}";

        Write(Config("\"pyrevit\":{\"command\":" + Quoted(Environment.ProcessPath) + ",\"args\":[\"mcp\"]}"), file);
        Assert.Equal(RegistrationState.RegisteredHere, client.GetRegistration(home, appData));

        Write(Config("\"pyrevit\":{\"command\":\"C:\\\\other\\\\pyrevit.exe\"}"), file);
        Assert.Equal(RegistrationState.RegisteredElsewhere, client.GetRegistration(home, appData));

        Write(Config("\"other\":{\"command\":\"x\"}"), file);
        Assert.Equal(RegistrationState.NotRegistered, client.GetRegistration(home, appData));

        Write(Config("\"pyrevit\":{}"), file);
        Assert.Equal(RegistrationState.RegisteredElsewhere, client.GetRegistration(home, appData));
    }

    [Fact]
    public void OpenCodeReadsTheFirstElementOfItsCommandArray() {
        var client = Client("OpenCode");
        var file = ".config/opencode/opencode.json";

        Write("{\"mcp\":{\"pyrevit\":{\"command\":[" + Quoted(Environment.ProcessPath) + ",\"mcp\"]}}}", file);
        Assert.Equal(RegistrationState.RegisteredHere, client.GetRegistration(home, appData));

        Write("{\"mcp\":{\"pyrevit\":{\"command\":[\"C:\\\\other\\\\pyrevit.exe\",\"mcp\"]}}}", file);
        Assert.Equal(RegistrationState.RegisteredElsewhere, client.GetRegistration(home, appData));
    }

    [Fact]
    public void CodexRegistrationStateFollowsTheTomlCommand() {
        var client = Client("Codex");
        var file = ".codex/config.toml";

        Write("[mcp_servers.pyrevit]\ncommand = " + Quoted(Environment.ProcessPath) + "\n", file);
        Assert.Equal(RegistrationState.RegisteredHere, client.GetRegistration(home, appData));

        Write("[mcp_servers.pyrevit]\ncommand = 'C:\\other\\pyrevit.exe'\n", file);
        Assert.Equal(RegistrationState.RegisteredElsewhere, client.GetRegistration(home, appData));

        Write("[mcp_servers.other]\ncommand = 'x'\n", file);
        Assert.Equal(RegistrationState.NotRegistered, client.GetRegistration(home, appData));
    }

    [Theory]
    [InlineData("Claude", ".claude.json")]
    [InlineData("Cursor", ".cursor/mcp.json")]
    [InlineData("OpenCode", ".config/opencode/opencode.json")]
    [InlineData("Codex", ".codex/config.toml")]
    [InlineData("Copilot", ".copilot/mcp-config.json")]
    public void AnUnparsableConfigIsNotRegisteredAndIsLeftAlone(string kind, string file) {
        var path = Write("{ not json [mcp_servers.pyrevit", file);

        Assert.Equal(RegistrationState.NotRegistered, Client(kind).GetRegistration(home, appData));
        Assert.Equal("{ not json [mcp_servers.pyrevit", File.ReadAllText(path));
    }

    [Fact]
    public void ACommandWithSurroundingSpacesInAPathWithSpacesIsStillThisInstall() {
        var spaced = Path.Combine(home, "Program Files", "pyRevit CLI", "pyrevit.exe");
        Write("{\"mcpServers\":{\"pyrevit\":{\"command\":" + Quoted("  " + Environment.ProcessPath + "  ") + "}}}", ".cursor/mcp.json");
        Assert.Equal(RegistrationState.RegisteredHere, Client("Cursor").GetRegistration(home, appData));

        Write("{\"mcpServers\":{\"pyrevit\":{\"command\":" + Quoted(spaced) + "}}}", ".cursor/mcp.json");
        Assert.Equal(RegistrationState.RegisteredElsewhere, Client("Cursor").GetRegistration(home, appData));
    }

    [Fact]
    public void OpenCodeReadsARegistrationFromAJsoncFileWithComments() {
        Write("// user config\n{\n  /* servers */\n  \"mcp\": {\"pyrevit\": {\"command\": [" + Quoted(Environment.ProcessPath) + ", \"mcp\"]}}\n}\n", ".config/opencode/opencode.jsonc");

        Assert.Equal(RegistrationState.RegisteredHere, Client("OpenCode").GetRegistration(home, appData));
    }

    [Theory]
    [InlineData("\"command\" = 'C:\\other\\pyrevit.exe'")]
    [InlineData("'command' = 'C:\\other\\pyrevit.exe'")]
    [InlineData("\"command\" = \"C:\\\\other\\\\pyrevit.exe\"")]
    [InlineData("command.extra = 1")]
    [InlineData("args = [\"mcp\"]")]
    public void ACodexTableWithAQuotedOrUnreadableCommandIsAnotherInstall(string commandLine) {
        Write("[mcp_servers.pyrevit]\n" + commandLine + "\nargs = [\"mcp\"]\n", ".codex/config.toml");

        Assert.Equal(RegistrationState.RegisteredElsewhere, Client("Codex").GetRegistration(home, appData));
    }

    [Theory]
    [InlineData("\"command\" = ")]
    [InlineData("'command' = ")]
    public void ACodexTableWithAQuotedCommandKeyForThisInstallIsRegisteredHere(string key) {
        Write("[mcp_servers.pyrevit]\n" + key + Quoted(Environment.ProcessPath) + "\n", ".codex/config.toml");

        Assert.Equal(RegistrationState.RegisteredHere, Client("Codex").GetRegistration(home, appData));
    }

    [Theory]
    [InlineData("Microsoft VS Code/bin/copilot-shim")]
    [InlineData("Code/User/globalStorage/github.copilot-chat/copilotCli")]
    public void TheCopilotLauncherVSCodePutsOnPathIsNotCopilotCli(string folder) {
        var shim = Path.GetDirectoryName(Write("", folder, "copilot.exe"));
        var real = Path.GetDirectoryName(Write("", "GitHubCopilotCLI", "copilot.exe"));

        Assert.Null(PyRevitCLIAgentCmds.FindTool("copilot", new[] { shim, shim + Path.DirectorySeparatorChar }));
        Assert.Equal(Path.Combine(real, "copilot.exe"), PyRevitCLIAgentCmds.FindTool("copilot", new[] { shim, real }));
    }

    [Theory]
    [InlineData("AppData/Local/Programs")]
    [InlineData("ProgramFiles")]
    public void TheCopilotDesktopAppIsDetectedWithoutACopilotCommand(string folder) {
        var previous = CopilotMcpClient.ProgramFilesFolder;
        CopilotMcpClient.ProgramFilesFolder = () => Path.Combine(home, "ProgramFiles");
        try {
            Write("", folder, "GitHub Copilot", "github.exe");

            Assert.True(Client("Copilot").IsDetected(home, appData));
        }
        finally {
            CopilotMcpClient.ProgramFilesFolder = previous;
        }
    }

    [Fact]
    public void CopilotRegistrationIsReadFromCopilotHomeWhenItIsSet() {
        var copilotHome = Path.Combine(home, "elsewhere");
        Write("{\"mcpServers\":{\"pyrevit\":{\"command\":" + Quoted(Environment.ProcessPath) + "}}}", "elsewhere", "mcp-config.json");
        CopilotMcpClient.CopilotHomeOverride = () => copilotHome;

        Assert.Equal(RegistrationState.RegisteredHere, Client("Copilot").GetRegistration(home, appData));
    }

    [Theory]
    [InlineData("some-relative-folder")]
    [InlineData("C:.copilot")]
    public void ARelativeCopilotHomeIsReadAsAnotherInstallSoNothingIsReplacedOnAGuess(string configured) {
        CopilotMcpClient.CopilotHomeOverride = () => configured;

        Assert.Equal(RegistrationState.RegisteredElsewhere, Client("Copilot").GetRegistration(home, appData));
    }

    [Fact]
    public void CodexRegistrationIsReadFromCodexHomeWhenItIsSet() {
        var codexHome = Path.Combine(home, "elsewhere");
        Directory.CreateDirectory(codexHome);
        File.WriteAllText(Path.Combine(codexHome, "config.toml"), "[mcp_servers.pyrevit]\ncommand = 'C:\\other\\pyrevit.exe'\n");
        CodexMcpClient.CodexHomeOverride = () => codexHome;

        Assert.Equal(RegistrationState.RegisteredElsewhere, Client("Codex").GetRegistration(home, appData));
    }

    [Fact]
    public void WithoutCodexHomeTheDefaultFileIsStillTheOneRead() {
        Write("[mcp_servers.pyrevit]\ncommand = 'C:\\other\\pyrevit.exe'\n", ".codex/config.toml");
        CodexMcpClient.CodexHomeOverride = () => "";

        Assert.Equal(RegistrationState.RegisteredElsewhere, Client("Codex").GetRegistration(home, appData));
    }

    [Theory]
    [InlineData("command = '''D:\\other\\pyrevit.exe'''")]
    [InlineData("command = \"\"\"D:\\\\other\\\\pyrevit.exe\"\"\"")]
    [InlineData("command = ''")]
    [InlineData("command = \"\"")]
    [InlineData("command = 5")]
    public void ACodexCommandThatIsTripleQuotedEmptyOrNotAStringIsAnotherInstall(string commandLine) {
        Write("[mcp_servers.pyrevit]\n" + commandLine + "\n", ".codex/config.toml");

        Assert.Equal(RegistrationState.RegisteredElsewhere, Client("Codex").GetRegistration(home, appData));
    }

    [Fact]
    public void ThisInstallsPathInTripleQuotesIsTreatedAsUnreadableNotAsHere() {
        Write("[mcp_servers.pyrevit]\ncommand = '''" + Environment.ProcessPath + "'''\n", ".codex/config.toml");

        Assert.Equal(RegistrationState.RegisteredElsewhere, Client("Codex").GetRegistration(home, appData));
    }

    [Fact]
    public void ACommandFollowedByACommentIsStillRead() {
        Write("[mcp_servers.pyrevit]\ncommand = " + Quoted(Environment.ProcessPath) + " # mine\n", ".codex/config.toml");

        Assert.Equal(RegistrationState.RegisteredHere, Client("Codex").GetRegistration(home, appData));
    }

    [Theory]
    [InlineData("Cursor", ".cursor/mcp.json", "{\"mcpServers\":{\"pyrevit\":{\"url\":\"https://example.test/mcp\"}}}")]
    [InlineData("Cursor", ".cursor/mcp.json", "{\"mcpServers\":{\"pyrevit\":{}}}")]
    [InlineData("OpenCode", ".config/opencode/opencode.json", "{\"mcp\":{\"pyrevit\":{\"type\":\"remote\",\"url\":\"https://example.test/mcp\"}}}")]
    [InlineData("Claude", ".claude.json", "{\"mcpServers\":{\"pyrevit\":{\"type\":\"http\",\"url\":\"https://example.test/mcp\"}}}")]
    public void AnEntryWithoutALocalCommandHasUnknownOwnershipSoItIsAnotherInstall(string kind, string file, string json) {
        Write(json, file);

        Assert.Equal(RegistrationState.RegisteredElsewhere, Client(kind).GetRegistration(home, appData));
    }

    [Fact]
    public void NoEntryAtAllIsStillNotRegistered() {
        Write("{\"mcpServers\":{\"other\":{\"url\":\"x\"}}}", ".cursor/mcp.json");

        Assert.Equal(RegistrationState.NotRegistered, Client("Cursor").GetRegistration(home, appData));
    }

    [Fact]
    public void ARelativeCodexHomeIsReadAsAnotherInstallSoNothingIsReplacedOnAGuess() {
        CodexMcpClient.CodexHomeOverride = () => "some-relative-folder";

        Assert.Equal(RegistrationState.RegisteredElsewhere, Client("Codex").GetRegistration(home, appData));
    }
}
