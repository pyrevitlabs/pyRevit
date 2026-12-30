using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using pyRevitLabs.Common;

namespace pyRevitCLI.Tests;

/// <summary>Runs the real setup wiring against a temp home, so nothing touches the real profile.</summary>
[Collection(CliGlobalState.Name)]
[Trait("Environment", "HostFree")]
[Trait("Level", "Integration")]
public class AgentSetupWiringTests : IDisposable {
    private readonly string temp = Directory.CreateTempSubdirectory("pyrevit-setup-wiring-").FullName;
    private readonly string home;
    private readonly string appData;
    private readonly string shipped;
    private readonly ClientCliRecorder cli = new ClientCliRecorder();
    private readonly Func<string> previousCodexHome = CodexMcpClient.CodexHomeOverride;
    private readonly Func<string> previousClaudeDir = ClaudeMcpClient.ConfigDirOverride;
    private readonly Func<string> previousCopilotHome = CopilotMcpClient.CopilotHomeOverride;
    private readonly Func<bool> previousElevated = McpClient.Elevated;

    public AgentSetupWiringTests() {
        home = Directory.CreateDirectory(Path.Combine(temp, "home")).FullName;
        appData = Directory.CreateDirectory(Path.Combine(temp, "appdata")).FullName;
        shipped = Directory.CreateDirectory(Path.Combine(temp, "shipped", "alpha")).Parent.FullName;
        File.WriteAllText(Path.Combine(shipped, "alpha", "SKILL.md"), "---\nname: alpha\ndescription: Use when testing alpha.\n---\nbody\n");
        PyRevitCLIAgentCmds.ClientToolFound = tool => false;
        McpClient.Elevated = () => false;
        CodexMcpClient.CodexHomeOverride = () => null;
        CopilotMcpClient.CopilotHomeOverride = () => null;
    }

    public void Dispose() {
        CodexMcpClient.CodexHomeOverride = previousCodexHome;
        CopilotMcpClient.CopilotHomeOverride = previousCopilotHome;
        ClaudeMcpClient.ConfigDirOverride = previousClaudeDir;
        McpClient.Elevated = previousElevated;
        cli.Dispose();
        Directory.Delete(temp, recursive: true);
    }

    private IReadOnlyList<SetupResult> Run(string client = null, bool force = false) =>
        PyRevitAgentSetup.Run(PyRevitCLIAgentCmds.BuildSetupContext(client, force, home, appData, shipped));

    private string Cursor => Path.Combine(home, ".cursor", "mcp.json");

    private string Write(string path, string text) {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void NothingDetectedWritesNothing() {
        var results = Run();

        Assert.All(results, r => Assert.Equal(SetupOutcome.SkippedNotFound, r.Outcome));
        Assert.Empty(Directory.GetFileSystemEntries(home));
        Assert.Empty(Directory.GetFileSystemEntries(appData));
        Assert.Empty(cli.Calls);
    }

    [Fact]
    public void AnExplicitClientWritesOnlyThatClientAndItsSkills() {
        var results = Run("cursor");

        Assert.Equal(SetupOutcome.Connected, results.Single().Outcome);
        Assert.True(results.Single().SkillsInstalled);
        Assert.Contains("pyrevit", File.ReadAllText(Cursor));
        Assert.True(File.Exists(Path.Combine(home, ".agents", "skills", "alpha", "SKILL.md")));
        Assert.False(Directory.Exists(Path.Combine(home, ".claude")));
        Assert.False(Directory.Exists(Path.Combine(home, ".codex")));
        Assert.Empty(cli.Calls);
    }

    [Fact]
    public void ClaudeIsRegisteredThroughItsCliAndGetsClaudeSkills() {
        PyRevitCLIAgentCmds.ClientToolFound = tool => tool == "claude";

        var results = Run();

        Assert.Equal(SetupOutcome.Connected, results.Single(r => r.Client == "claude").Outcome);
        Assert.Contains(cli.Calls, call => call.StartsWith("claude mcp add"));
        Assert.True(File.Exists(Path.Combine(home, ".claude", "skills", "alpha", "SKILL.md")));
        Assert.All(results.Where(r => r.Client != "claude"), r => Assert.Equal(SetupOutcome.SkippedNotFound, r.Outcome));
    }

    [Fact]
    public void ExplicitCodexWithoutItsToolWritesTheTomlUnderTheTempHome() {
        var results = Run("codex");

        Assert.Equal(SetupOutcome.Connected, results.Single().Outcome);
        Assert.Contains("[mcp_servers.pyrevit]", File.ReadAllText(Path.Combine(home, ".codex", "config.toml")));
    }

    [Fact]
    public void AnotherInstallIsLeftByteIdenticalUnlessForced() {
        var other = "{\"mcpServers\":{\"pyrevit\":{\"command\":\"C:\\\\other\\\\pyrevit.exe\"}}}";
        Write(Cursor, other);
        var before = File.ReadAllBytes(Cursor);

        Assert.Equal(SetupOutcome.SkippedOtherInstall, Run("cursor").Single().Outcome);
        Assert.Equal(before, File.ReadAllBytes(Cursor));

        Assert.Equal(SetupOutcome.Connected, Run("cursor", force: true).Single().Outcome);
        Assert.Contains(Path.GetFileName(Environment.ProcessPath), File.ReadAllText(Cursor));
        Assert.DoesNotContain("other", File.ReadAllText(Cursor));
    }

    [Fact]
    public void OneClientFailingDoesNotStopTheNext() {
        Write(Cursor, "{ not json");
        Directory.CreateDirectory(Path.Combine(appData, "Code", "User"));

        var results = Run();

        Assert.Equal(SetupOutcome.Failed, results.Single(r => r.Client == "cursor").Outcome);
        Assert.Equal(SetupOutcome.Connected, results.Single(r => r.Client == "vscode").Outcome);
        Assert.Equal("{ not json", File.ReadAllText(Cursor));
    }

    [Fact]
    public void RerunStillInstallsSkillsAndReportsEditedOnesHonestly() {
        Run("cursor");
        var skill = Path.Combine(home, ".agents", "skills", "alpha", "SKILL.md");
        File.WriteAllText(skill, "edited by hand\n");

        var second = Run("cursor").Single();

        Assert.Equal(SetupOutcome.AlreadySetUp, second.Outcome);
        Assert.False(second.SkillsInstalled);
        Assert.Contains("alpha", second.Detail);
        Assert.Contains("pyrevit agent skills install --scope=user --target=agents --force", second.Detail);
        Assert.DoesNotContain("Use --force to replace it", second.Detail);
        Assert.Equal("edited by hand\n", File.ReadAllText(skill));
    }

    [Fact]
    public void OneEditedSkillIsNamedWhileTheOthersStayInstalled() {
        var beta = Directory.CreateDirectory(Path.Combine(shipped, "beta")).FullName;
        File.WriteAllText(Path.Combine(beta, "SKILL.md"), "---\nname: beta\ndescription: Use when testing beta.\n---\nbody\n");
        Run("cursor");
        File.WriteAllText(Path.Combine(home, ".agents", "skills", "alpha", "SKILL.md"), "edited by hand\n");

        var second = Run("cursor").Single();

        Assert.Equal(SetupOutcome.AlreadySetUp, second.Outcome);
        Assert.True(second.SkillsInstalled);
        Assert.Contains("skills installed except alpha (edited)", second.Detail);
        Assert.DoesNotContain("beta (", second.Detail);
        Assert.Contains("--target=agents --force", second.Detail);
        Assert.DoesNotContain("Use --force to replace it", second.Detail);
    }

    [Fact]
    public void RerunWithEverythingInPlaceReportsSkillsInstalled() {
        Run("cursor");

        var second = Run("cursor").Single();

        Assert.Equal(SetupOutcome.AlreadySetUp, second.Outcome);
        Assert.True(second.SkillsInstalled);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("relative\\home")]
    public void AnUnusableHomeOrAppDataIsRefusedBeforeAnythingIsDetected(string folder) {
        Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.BuildSetupContext(null, false, folder, appData, shipped));
        Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.BuildSetupContext(null, false, home, folder, shipped));
        Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.BuildSetupContext(null, false, null, appData, shipped));
    }

    [Fact]
    public void ElevatedShellsSkipTheCliBackedClientsAndStillWriteJsonClients() {
        PyRevitCLIAgentCmds.ClientToolFound = tool => tool == "claude" || tool == "codex";
        McpClient.Elevated = () => true;
        Directory.CreateDirectory(Path.Combine(home, ".cursor"));

        var results = Run();

        Assert.Equal(SetupOutcome.SkippedBlocked, results.Single(r => r.Client == "claude").Outcome);
        Assert.Equal(SetupOutcome.SkippedBlocked, results.Single(r => r.Client == "codex").Outcome);
        Assert.Equal(SetupOutcome.Connected, results.Single(r => r.Client == "cursor").Outcome);
        Assert.Empty(cli.Calls);
    }

    [Fact]
    public void ElevatedShellsStillWriteCodexTomlDirectlyWhenItsToolIsMissing() {
        McpClient.Elevated = () => true;

        Assert.Equal(SetupOutcome.Connected, Run("codex").Single().Outcome);
    }

    [Fact]
    public void ASkillSkippedForANameMismatchIsReportedWhileTheOthersInstall() {
        var gamma = Directory.CreateDirectory(Path.Combine(shipped, "gamma")).FullName;
        File.WriteAllText(Path.Combine(gamma, "SKILL.md"), "---\nname: other\ndescription: Use when testing gamma.\n---\nbody\n");

        var result = Run("cursor").Single();

        Assert.Equal(SetupOutcome.Connected, result.Outcome);
        Assert.True(result.SkillsInstalled);
        Assert.Contains("skills installed, but 1 warning(s)", result.Detail);
        Assert.Contains("differs from its folder name", result.Detail);
        Assert.True(File.Exists(Path.Combine(home, ".agents", "skills", "alpha", "SKILL.md")));
        Assert.False(Directory.Exists(Path.Combine(home, ".agents", "skills", "gamma")));
    }

    [Fact]
    public void CodexHomeDecidesWhereTheTomlFallbackWritesAndWhatCountsAsRegistered() {
        var codexHome = Path.Combine(home, "codex-data");
        Directory.CreateDirectory(codexHome);
        File.WriteAllText(Path.Combine(codexHome, "config.toml"), "[mcp_servers.pyrevit]\ncommand = 'C:\\other\\pyrevit.exe'\n");
        CodexMcpClient.CodexHomeOverride = () => codexHome;
        var before = File.ReadAllBytes(Path.Combine(codexHome, "config.toml"));

        Assert.Equal(SetupOutcome.SkippedOtherInstall, Run("codex").Single().Outcome);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(codexHome, "config.toml")));

        Assert.Equal(SetupOutcome.Connected, Run("codex", force: true).Single().Outcome);
        Assert.Contains(Path.GetFileName(Environment.ProcessPath), File.ReadAllText(Path.Combine(codexHome, "config.toml")));
        Assert.False(Directory.Exists(Path.Combine(home, ".codex")));
    }

    [Fact]
    public void AnInlineMcpServersTableWithoutPyrevitIsNotAnotherInstallButTheWriterStillRefuses() {
        var config = Path.Combine(home, ".codex", "config.toml");
        Directory.CreateDirectory(Path.GetDirectoryName(config));
        File.WriteAllText(config, "mcp_servers = { other = { command = 'other.exe' } }\n");
        var before = File.ReadAllBytes(config);

        var result = Run("codex").Single();

        Assert.Equal(SetupOutcome.Failed, result.Outcome);
        Assert.Contains("inline table", result.Detail);
        Assert.Equal(before, File.ReadAllBytes(config));
    }

    [Fact]
    public void CopilotSetupWritesItsUserConfigAndTheSharedSkillsThenCleanupRemovesTheEntry() {
        var config = Path.Combine(home, ".copilot", "mcp-config.json");

        var result = Run("copilot").Single();

        Assert.Equal(SetupOutcome.Connected, result.Outcome);
        Assert.True(File.Exists(Path.Combine(home, ".agents", "skills", "alpha", "SKILL.md")));
        Assert.Contains("\"pyrevit\"", File.ReadAllText(config));
        PyRevitCLIAgentCmds.UninstallMcpFromAllClients(ownedOnly: true, home, appData);
        Assert.DoesNotContain("\"pyrevit\"", File.ReadAllText(config));
        Assert.Empty(cli.Calls);
    }

    private string CopilotSkills(params string[] parts) => Path.Combine(new[] { home, ".copilot", "skills" }.Concat(parts).ToArray());

    private void InstallCopilotTargetSkills() =>
        PyRevitAgentSkillInstaller.Install(SkillContext.Create("copilot", "user", null, temp, home, shipped), new SkillOptions());

    private void ShipNewerSkills() {
        File.AppendAllText(Path.Combine(shipped, "alpha", "SKILL.md"), "newer\n");
        var beta = Directory.CreateDirectory(Path.Combine(shipped, "beta")).FullName;
        File.WriteAllText(Path.Combine(beta, "SKILL.md"), "---\nname: beta\ndescription: Use when testing beta.\n---\nbody\n");
    }

    [Fact]
    [Trait("Purpose", "Regression")]
    public void CopilotSetupRefreshesTheCopiesItEarlierInstalledForTheCopilotTarget() {
        InstallCopilotTargetSkills();
        ShipNewerSkills();

        var result = Run("copilot").Single();

        Assert.Equal(SetupOutcome.Connected, result.Outcome);
        Assert.True(result.SkillsInstalled);
        Assert.DoesNotContain("GitHub Copilot reads", result.Detail);
        Assert.Contains("newer", File.ReadAllText(CopilotSkills("alpha", "SKILL.md")));
        Assert.False(Directory.Exists(CopilotSkills("beta")));
    }

    [Fact]
    [Trait("Purpose", "Regression")]
    public void CopilotSetupRefreshesItsCopiesWhenNoSharedSkillCanBeWritten() {
        InstallCopilotTargetSkills();
        Run("copilot");
        File.WriteAllText(Path.Combine(home, ".agents", "skills", "alpha", "SKILL.md"), "edited by hand\n");
        File.AppendAllText(Path.Combine(shipped, "alpha", "SKILL.md"), "newer\n");

        var result = Run("copilot").Single();

        Assert.False(result.SkillsInstalled);
        Assert.Contains("newer", File.ReadAllText(CopilotSkills("alpha", "SKILL.md")));
    }

    [Fact]
    public void CopilotSetupAddsNoSkillsToTheCopilotFolder() {
        Run("copilot");

        Assert.False(Directory.Exists(CopilotSkills()));
    }

    [Fact]
    [Trait("Purpose", "Regression")]
    public void CopilotSetupNamesAnEditedOlderCopyItKeeps() {
        InstallCopilotTargetSkills();
        File.WriteAllText(CopilotSkills("alpha", "SKILL.md"), "edited by hand\n");

        var result = Run("copilot").Single();

        Assert.True(result.SkillsInstalled);
        Assert.Contains("GitHub Copilot reads", result.Detail);
        Assert.Contains("alpha (edited)", result.Detail);
        Assert.Contains("--target=copilot --force", result.Detail);
        Assert.Equal("edited by hand\n", File.ReadAllText(CopilotSkills("alpha", "SKILL.md")));
    }

    [Fact]
    public void ACopilotHomeOutsideTheProfileIsNeverWritten() {
        var outside = Directory.CreateDirectory(Path.Combine(temp, "outside-copilot")).FullName;
        CopilotMcpClient.CopilotHomeOverride = () => outside;

        var result = Run("copilot").Single();

        Assert.Equal(SetupOutcome.Failed, result.Outcome);
        Assert.Contains("COPILOT_HOME", result.Detail);
        Assert.Empty(Directory.GetFileSystemEntries(outside));
    }

    [Fact]
    public void OwnedCleanupNeverEditsACopilotConfigOutsideTheProfile() {
        var outside = Directory.CreateDirectory(Path.Combine(temp, "outside-copilot")).FullName;
        var config = Path.Combine(outside, "mcp-config.json");
        File.WriteAllText(config, "{\"mcpServers\":{\"pyrevit\":{\"command\":" + pyRevitLabs.Json.JsonConvert.ToString(Environment.ProcessPath) + "}}}");
        var before = File.ReadAllBytes(config);
        CopilotMcpClient.CopilotHomeOverride = () => outside;

        PyRevitCLIAgentCmds.UninstallMcpFromAllClients(ownedOnly: true, home, appData);

        Assert.Equal(before, File.ReadAllBytes(config));
    }

    [Fact]
    public void ARelativeCopilotHomeBlocksSetupAndCreatesNothing() {
        CopilotMcpClient.CopilotHomeOverride = () => "pyrevit-relative-copilot-home";

        var result = Run("copilot", force: true).Single();

        Assert.Equal(SetupOutcome.SkippedBlocked, result.Outcome);
        Assert.Contains("COPILOT_HOME is a relative path", result.Detail);
        Assert.False(Directory.Exists(Path.Combine(Environment.CurrentDirectory, "pyrevit-relative-copilot-home")));
        Assert.False(Directory.Exists(Path.Combine(home, ".copilot")));
    }

    [Fact]
    public void ACodexHomeOutsideTheProfileIsNeverWritten() {
        var outside = Directory.CreateDirectory(Path.Combine(temp, "outside-codex")).FullName;
        CodexMcpClient.CodexHomeOverride = () => outside;

        var result = Run("codex").Single();

        Assert.Equal(SetupOutcome.Failed, result.Outcome);
        Assert.Contains("CODEX_HOME", result.Detail);
        Assert.Empty(Directory.GetFileSystemEntries(outside));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARelativeCodexHomeBlocksSetupBeforeAnyCliCallOrFile(bool force) {
        PyRevitCLIAgentCmds.ClientToolFound = tool => tool == "codex";
        CodexMcpClient.CodexHomeOverride = () => "pyrevit-relative-codex-home";

        var result = Run("codex", force).Single();

        Assert.Equal(SetupOutcome.SkippedBlocked, result.Outcome);
        Assert.Contains("CODEX_HOME is a relative path", result.Detail);
        Assert.Empty(cli.Calls);
        Assert.False(Directory.Exists(Path.Combine(Environment.CurrentDirectory, "pyrevit-relative-codex-home")));
    }

    [Fact]
    public void ARelativeCodexHomeWithTheFileFallbackCreatesNothing() {
        CodexMcpClient.CodexHomeOverride = () => "pyrevit-relative-codex-home";

        var result = Run("codex", force: true).Single();

        Assert.Equal(SetupOutcome.SkippedBlocked, result.Outcome);
        Assert.False(Directory.Exists(Path.Combine(Environment.CurrentDirectory, "pyrevit-relative-codex-home")));
        Assert.False(Directory.Exists(Path.Combine(home, ".codex")));
    }

    [Fact]
    public void ARelativeCodexHomeAlsoBlocksMcpInstallCodex() {
        PyRevitCLIAgentCmds.ClientToolFound = tool => tool == "codex";
        CodexMcpClient.CodexHomeOverride = () => "pyrevit-relative-codex-home";

        Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Codex, project: false));
        Assert.Empty(cli.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void ABlankOrUnsetCodexHomeUsesTheDefaultFolder(string configured) {
        CodexMcpClient.CodexHomeOverride = () => configured;

        Assert.Equal(SetupOutcome.Connected, Run("codex").Single().Outcome);
        Assert.True(File.Exists(Path.Combine(home, ".codex", "config.toml")));
    }

    [Fact]
    public void OwnedCleanupNeverEditsACodexConfigOutsideTheProfile() {
        var outside = Directory.CreateDirectory(Path.Combine(temp, "outside-codex")).FullName;
        var config = Path.Combine(outside, "config.toml");
        File.WriteAllText(config, $"[mcp_servers.pyrevit]\ncommand = '{Environment.ProcessPath}'\n");
        var before = File.ReadAllBytes(config);
        CodexMcpClient.CodexHomeOverride = () => outside;

        PyRevitCLIAgentCmds.UninstallMcpFromAllClients(ownedOnly: true, home, appData);

        Assert.Equal(before, File.ReadAllBytes(config));
    }

    [Fact]
    public void ClaudeConfigDirUnsetOrBlankKeepsTheDefaultBehaviorAndNoSkillsNote() {
        PyRevitCLIAgentCmds.ClientToolFound = tool => tool == "claude";
        foreach (var configured in new string[] { null, "", "  " }) {
            ClaudeMcpClient.ConfigDirOverride = () => configured;
            var result = Run("claude").Single();

            Assert.Equal(SetupOutcome.Connected, result.Outcome);
            Assert.DoesNotContain("CLAUDE_CONFIG_DIR", result.Detail);
        }
    }

    [Fact]
    public void ARelativeClaudeConfigDirBlocksSetupBeforeTheCli() {
        PyRevitCLIAgentCmds.ClientToolFound = tool => tool == "claude";
        ClaudeMcpClient.ConfigDirOverride = () => "relative-claude-dir";

        foreach (var force in new[] { false, true }) {
            var result = Run("claude", force).Single();

            Assert.Equal(SetupOutcome.SkippedBlocked, result.Outcome);
            Assert.Contains("CLAUDE_CONFIG_DIR is a relative path", result.Detail);
        }
        Assert.Empty(cli.Calls);
        Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Claude, project: false));
    }

    [Fact]
    public void AnAbsoluteClaudeConfigDirIsReadForOwnershipAndTheSkillsNoteIsShown() {
        PyRevitCLIAgentCmds.ClientToolFound = tool => tool == "claude";
        var dir = Directory.CreateDirectory(Path.Combine(home, "claude-config")).FullName;
        File.WriteAllText(Path.Combine(dir, ".claude.json"), "{\"mcpServers\":{\"pyrevit\":{\"command\":\"C:\\\\other\\\\pyrevit.exe\"}}}");
        ClaudeMcpClient.ConfigDirOverride = () => dir;

        Assert.Equal(SetupOutcome.SkippedOtherInstall, Run("claude").Single().Outcome);
        Assert.Empty(cli.Calls);

        var forced = Run("claude", force: true).Single();

        Assert.Equal(SetupOutcome.Connected, forced.Outcome);
        Assert.True(forced.SkillsInstalled);
        Assert.Contains("CLAUDE_CONFIG_DIR", forced.Detail);
        Assert.Contains("~/.claude/skills", forced.Detail);
        Assert.True(File.Exists(Path.Combine(home, ".claude", "skills", "alpha", "SKILL.md")));
        Assert.Contains(cli.Calls, call => call.StartsWith("claude mcp add"));
    }

    [Fact]
    public void AnUnparsableClaudeConfigInTheConfigDirIsAnotherInstall() {
        PyRevitCLIAgentCmds.ClientToolFound = tool => tool == "claude";
        var dir = Directory.CreateDirectory(Path.Combine(home, "claude-config")).FullName;
        File.WriteAllText(Path.Combine(dir, ".claude.json"), "{ not json");
        ClaudeMcpClient.ConfigDirOverride = () => dir;

        Assert.Equal(SetupOutcome.SkippedOtherInstall, Run("claude").Single().Outcome);
    }
}
