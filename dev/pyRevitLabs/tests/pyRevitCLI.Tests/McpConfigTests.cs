using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using pyRevitCLI;
using pyRevitLabs.Common;
using pyRevitLabs.Json.Linq;

namespace pyRevitCLI.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
[Trait("Environment", "HostFree")]
[Trait("Level", "Unit")]
public sealed class CliGlobalState {
    public const string Name = "CLI global state";
}

internal sealed class ClientCliRecorder : IDisposable {
    private readonly Action<string, string, bool> previous = PyRevitCLIAgentCmds.ClientCli;
    private readonly Func<string, bool> previousFound = PyRevitCLIAgentCmds.ClientToolFound;

    public ClientCliRecorder() {
        PyRevitCLIAgentCmds.ClientToolFound = tool => true;
        PyRevitCLIAgentCmds.ClientCli = (tool, arguments, ignoreFailure) => Calls.Add(tool + " " + arguments + (ignoreFailure ? " [ignore failure]" : string.Empty));
    }

    public List<string> Calls { get; } = new List<string>();

    public void Dispose() {
        PyRevitCLIAgentCmds.ClientCli = previous;
        PyRevitCLIAgentCmds.ClientToolFound = previousFound;
    }
}

[Collection(CliGlobalState.Name)]
[Trait("Environment", "HostFree")]
[Trait("Level", "Integration")]
public class McpProjectConfigTests : IDisposable {
    private readonly string previousDirectory = Environment.CurrentDirectory;
    private readonly string project = Directory.CreateTempSubdirectory("pyrevit-mcp-project-").FullName;
    private readonly ClientCliRecorder cli = new ClientCliRecorder();

    public McpProjectConfigTests() {
        Environment.CurrentDirectory = project;
    }

    public void Dispose() {
        cli.Dispose();
        Environment.CurrentDirectory = previousDirectory;
        Directory.Delete(project, recursive: true);
    }

    private JObject Read(params string[] parts) => JObject.Parse(File.ReadAllText(Path.Combine(new[] { project }.Concat(parts).ToArray())));

    private void Write(string text, params string[] parts) {
        var path = Path.Combine(new[] { project }.Concat(parts).ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text);
    }

    [Fact]
    public void CursorGetsAnEntryThatRunsThisExecutable() {
        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Cursor, project: true);

        var entry = Read(".cursor", "mcp.json")["mcpServers"]["pyrevit"];
        Assert.Equal(Environment.ProcessPath, entry.Value<string>("command"));
        Assert.Equal(new[] { "mcp" }, entry["args"].Select(arg => arg.Value<string>()));
    }

    [Fact]
    public void AProjectConfigFolderThatIsAJunctionIsRefused() {
        var elsewhere = Directory.CreateTempSubdirectory("pyrevit-mcp-elsewhere-").FullName;
        try {
            Assert.True(TryCreateJunction(Path.Combine(project, ".cursor"), elsewhere, out var error), "mklink /J failed: " + error);

            Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Cursor, project: true));

            Assert.Empty(Directory.GetFileSystemEntries(elsewhere));
        }
        finally {
            Directory.Delete(Path.Combine(project, ".cursor"));
            Directory.Delete(elsewhere, recursive: true);
        }
    }

    [Fact]
    public void AProjectFolderThatIsAJunctionIsRefusedForClientCliInstalls() {
        var real = Directory.CreateTempSubdirectory("pyrevit-mcp-real-").FullName;
        var link = Path.Combine(Path.GetTempPath(), "pyrevit-mcp-link-" + Guid.NewGuid().ToString("N"));
        try {
            Assert.True(TryCreateJunction(link, real, out var error), "mklink /J failed: " + error);
            Environment.CurrentDirectory = link;

            Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Claude, project: true));

            Assert.Empty(cli.Calls);
        }
        finally {
            Environment.CurrentDirectory = project;
            Directory.Delete(link);
            Directory.Delete(real, recursive: true);
        }
    }

    [Fact]
    public void AProjectFolderBehindAJunctionIsRefused() {
        var real = Directory.CreateTempSubdirectory("pyrevit-mcp-real-").FullName;
        Directory.CreateDirectory(Path.Combine(real, "inner"));
        var link = Path.Combine(Path.GetTempPath(), "pyrevit-mcp-link-" + Guid.NewGuid().ToString("N"));
        try {
            Assert.True(TryCreateJunction(link, real, out var error), "mklink /J failed: " + error);
            Environment.CurrentDirectory = Path.Combine(link, "inner");

            var refused = Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Cursor, project: true));

            Assert.Contains(link, refused.Message);
            Assert.False(Directory.Exists(Path.Combine(real, "inner", ".cursor")));
        }
        finally {
            Environment.CurrentDirectory = project;
            Directory.Delete(link);
            Directory.Delete(real, recursive: true);
        }
    }

    [Fact]
    public void AProjectConfigFileThatIsALinkIsRefused() {
        var configPath = Path.Combine(project, "opencode.json");
        File.WriteAllText(configPath, "{}");
        using (ReportAsLink(configPath)) {
            Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.InstallMcp(McpClientKind.OpenCode, project: true));
        }

        Assert.Equal("{}", File.ReadAllText(configPath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AClaudeProjectConfigFileThatIsALinkIsRefused(bool install) {
        var configPath = Path.Combine(project, ".mcp.json");
        File.WriteAllText(configPath, "{}");
        using (ReportAsLink(configPath)) {
            if (install)
                Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Claude, project: true));
            else
                Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.UninstallMcp(McpClientKind.Claude, project: true));
        }

        Assert.Empty(cli.Calls);
        Assert.Equal("{}", File.ReadAllText(configPath));
    }

    [Fact]
    public void AClaudeProjectSettingsFolderThatIsAJunctionIsRefused() {
        var elsewhere = Directory.CreateTempSubdirectory("pyrevit-mcp-elsewhere-").FullName;
        try {
            Assert.True(TryCreateJunction(Path.Combine(project, ".claude"), elsewhere, out var error), "mklink /J failed: " + error);

            Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Claude, project: true));

            Assert.Empty(cli.Calls);
        }
        finally {
            Directory.Delete(Path.Combine(project, ".claude"));
            Directory.Delete(elsewhere, recursive: true);
        }
    }

    [Fact]
    public void AClaudeProjectInstallRunsItsCliInAPlainProject() {
        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Claude, project: true);

        Assert.Contains(cli.Calls, call => call.Contains("--scope project"));
    }

    private static IDisposable ReportAsLink(string path) {
        var previous = ReparsePoints.AttributeReader;
        ReparsePoints.AttributeReader = candidate => string.Equals(candidate, path, StringComparison.OrdinalIgnoreCase)
            ? FileAttributes.ReparsePoint
            : previous(candidate);
        return new Restore(() => ReparsePoints.AttributeReader = previous);
    }

    private sealed class Restore : IDisposable {
        private readonly Action action;

        public Restore(Action action) {
            this.action = action;
        }

        public void Dispose() {
            action();
        }
    }

    [Fact]
    public void QuotedAndNetworkPathEntriesAreKeptAndRelativeOnesDropped() {
        var previousPath = Environment.GetEnvironmentVariable("PATH");
        try {
            Environment.SetEnvironmentVariable("PATH", "\"C:\\quoted dir\"" + Path.PathSeparator + @"\\server\share\bin" + Path.PathSeparator + "\"relative dir\"");

            var entries = PyRevitCLIAgentCmds.FreshPath().Split(Path.PathSeparator);

            Assert.Contains(@"C:\quoted dir", entries);
            Assert.Contains(@"\\server\share\bin", entries);
            Assert.DoesNotContain("relative dir", entries);
        }
        finally {
            Environment.SetEnvironmentVariable("PATH", previousPath);
        }
    }

    [Fact]
    public void ExpandedVariablesAreSplitBeforeEntriesAreChecked() {
        var previousPath = Environment.GetEnvironmentVariable("PATH");
        var previousDirs = Environment.GetEnvironmentVariable("PYREVIT_TEST_DIRS");
        var previousOne = Environment.GetEnvironmentVariable("PYREVIT_TEST_ONE");
        try {
            Environment.SetEnvironmentVariable("PYREVIT_TEST_DIRS", @"C:\trusted" + Path.PathSeparator + @".\bin");
            Environment.SetEnvironmentVariable("PYREVIT_TEST_ONE", @"C:\plain dir");
            Environment.SetEnvironmentVariable("PATH", "%PYREVIT_TEST_DIRS%" + Path.PathSeparator + "%PYREVIT_TEST_ONE%");

            var entries = PyRevitCLIAgentCmds.FreshPath().Split(Path.PathSeparator);

            Assert.Contains(@"C:\trusted", entries);
            Assert.Contains(@"C:\plain dir", entries);
            Assert.DoesNotContain(@".\bin", entries);
            Assert.All(entries, entry => Assert.True(Path.IsPathFullyQualified(entry), entry));
        }
        finally {
            Environment.SetEnvironmentVariable("PATH", previousPath);
            Environment.SetEnvironmentVariable("PYREVIT_TEST_DIRS", previousDirs);
            Environment.SetEnvironmentVariable("PYREVIT_TEST_ONE", previousOne);
        }
    }

    [Theory]
    [InlineData(@"C:\tools\claude.cmd", true)]
    [InlineData(@"C:\tools\claude.bat", true)]
    [InlineData(@"C:\tools\claude.exe", false)]
    public void ClientToolsAreStartedWithoutTheCurrentFolderOnTheSearchPath(string executable, bool viaCmd) {
        var previous = Environment.GetEnvironmentVariable("NoDefaultCurrentDirectoryInExePath");
        try {
            Environment.SetEnvironmentVariable("NoDefaultCurrentDirectoryInExePath", "0");

            var start = PyRevitCLIAgentCmds.BuildClientStartInfo(executable, "mcp list");

            Assert.Equal(viaCmd ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : executable, start.FileName);
            Assert.Equal("1", start.Environment["NoDefaultCurrentDirectoryInExePath"]);
            Assert.Equal(PyRevitCLIAgentCmds.FreshPath(), start.Environment["PATH"]);
            if (viaCmd)
                Assert.Contains("\"" + executable + "\"", start.Arguments);
            else
                Assert.Equal("mcp list", start.Arguments);
        }
        finally {
            Environment.SetEnvironmentVariable("NoDefaultCurrentDirectoryInExePath", previous);
        }
    }

    [Fact]
    public void RelativePathEntriesAreNotUsedToFindClientTools() {
        var previousPath = Environment.GetEnvironmentVariable("PATH");
        try {
            Environment.SetEnvironmentVariable("PATH", @"relative\bin" + Path.PathSeparator + "." + Path.PathSeparator + @"C:\absolute\bin");

            var entries = PyRevitCLIAgentCmds.FreshPath().Split(Path.PathSeparator);

            Assert.DoesNotContain(@"relative\bin", entries);
            Assert.DoesNotContain(".", entries);
            Assert.Contains(@"C:\absolute\bin", entries);
            Assert.All(entries, entry => Assert.True(Path.IsPathFullyQualified(entry), entry));
        }
        finally {
            Environment.SetEnvironmentVariable("PATH", previousPath);
        }
    }

    private static bool TryCreateJunction(string link, string target, out string error) {
        var start = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using (var process = System.Diagnostics.Process.Start(start)) {
            error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string fileName, string existingFileName, IntPtr securityAttributes);

    [Fact]
    public void VsCodeGetsAStdioEntryUnderServers() {
        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.VSCode, project: true);

        var entry = Read(".vscode", "mcp.json")["servers"]["pyrevit"];
        Assert.Equal("stdio", entry.Value<string>("type"));
        Assert.Equal(Environment.ProcessPath, entry.Value<string>("command"));
    }

    [Fact]
    public void OpenCodeGetsALocalEntryWithTheCommandAsAnArray() {
        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.OpenCode, project: true);

        var entry = Read("opencode.json")["mcp"]["pyrevit"];
        Assert.Equal("local", entry.Value<string>("type"));
        Assert.Equal(new[] { Environment.ProcessPath, "mcp" }, entry["command"].Select(part => part.Value<string>()));
        Assert.True(entry.Value<bool>("enabled"));
    }

    [Fact]
    public void OpenCodeUpdatesAnExistingJsoncFileInsteadOfCreatingAJsonOne() {
        Write("{}", "opencode.jsonc");

        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.OpenCode, project: true);

        Assert.NotNull(Read("opencode.jsonc")["mcp"]["pyrevit"]);
        Assert.False(File.Exists(Path.Combine(project, "opencode.json")));
    }

    [Fact]
    public void CopilotGetsAProjectEntryWithAToolTimeoutOfAnHour() {
        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Copilot, project: true);

        var entry = Read(".github", "mcp.json")["mcpServers"]["pyrevit"];
        Assert.Equal("local", entry.Value<string>("type"));
        Assert.Equal(Environment.ProcessPath, entry.Value<string>("command"));
        Assert.Equal(new[] { "mcp" }, entry["args"].Select(part => part.Value<string>()));
        Assert.Equal(new[] { "*" }, entry["tools"].Select(tool => tool.Value<string>()));
        Assert.Equal(3600000, entry.Value<int>("timeout"));
        Assert.False(File.Exists(Path.Combine(project, ".mcp.json")));
        Assert.Empty(cli.Calls);
    }

    [Fact]
    public void CopilotRefusesAProjectEntryItWouldIgnoreNextToAnMcpJson() {
        const string claude = "{\"mcpServers\":{}}";
        Write(claude, ".mcp.json");

        var refused = Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Copilot, project: true));

        Assert.Contains("\"timeout\": 3600000", refused.Message);
        Assert.Contains("\"type\": \"stdio\"", refused.Message);
        Assert.False(Directory.Exists(Path.Combine(project, ".github")));
        Assert.Equal(claude, File.ReadAllText(Path.Combine(project, ".mcp.json")));
    }

    [Fact]
    public void CopilotDoesNotHideServersListedAtTheTopLevelOfAProjectFile() {
        const string bare = "{\"other\":{\"command\":\"x\"}}";
        Write(bare, ".github", "mcp.json");

        Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Copilot, project: true));

        Assert.Equal(bare, File.ReadAllText(Path.Combine(project, ".github", "mcp.json")));
    }

    [Theory]
    [InlineData("{\"mcpServers\":{\"pyrevit\":{\"command\":\"x\"}}}", ".mcp.json")]
    [InlineData("{\"pyrevit\":{\"command\":\"x\"}}", ".github/mcp.json")]
    public void CopilotProjectUninstallDoesNotReportAnEntryItLeavesAsRemoved(string content, string file) {
        var parts = file.Split('/');
        Write(content, parts);

        var refused = Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.UninstallMcp(McpClientKind.Copilot, project: true));

        Assert.Contains("remove that entry by hand", refused.Message);
        Assert.Equal(content, File.ReadAllText(Path.Combine(project, Path.Combine(parts))));
    }

    [Fact]
    public void CopilotProjectUninstallDoesNotPassOverAnMcpJsonItCannotParse() {
        Write("{ not json", ".mcp.json");

        var refused = Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.UninstallMcp(McpClientKind.Copilot, project: true));

        Assert.Contains("Could not parse", refused.Message);
    }

    [Fact]
    public void InstallingKeepsOtherServersAndOtherKeys() {
        Write("{\"theme\":\"dark\",\"mcpServers\":{\"other\":{\"command\":\"x\"}}}", ".cursor", "mcp.json");

        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Cursor, project: true);

        var config = Read(".cursor", "mcp.json");
        Assert.Equal("dark", config.Value<string>("theme"));
        Assert.Equal("x", config["mcpServers"]["other"].Value<string>("command"));
        Assert.NotNull(config["mcpServers"]["pyrevit"]);
    }

    [Fact]
    public void InstallingTwiceLeavesOneEntry() {
        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Cursor, project: true);
        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Cursor, project: true);

        Assert.Single(((JObject)Read(".cursor", "mcp.json")["mcpServers"]).Properties());
    }

    [Fact]
    public void UninstallingRemovesOnlyThePyrevitEntry() {
        Write("{\"mcpServers\":{\"other\":{\"command\":\"x\"},\"pyrevit\":{\"command\":\"y\"}}}", ".cursor", "mcp.json");

        PyRevitCLIAgentCmds.UninstallMcp(McpClientKind.Cursor, project: true);

        var servers = (JObject)Read(".cursor", "mcp.json")["mcpServers"];
        Assert.Null(servers["pyrevit"]);
        Assert.NotNull(servers["other"]);
    }

    [Fact]
    public void UninstallingWithoutAConfigCreatesNothing() {
        foreach (var client in new[] { McpClientKind.Cursor, McpClientKind.VSCode, McpClientKind.OpenCode })
            PyRevitCLIAgentCmds.UninstallMcp(client, project: true);

        Assert.Empty(Directory.GetFileSystemEntries(project));
    }

    [Fact]
    public void AFileWithCommentsIsRefusedAndLeftUntouched() {
        var original = "{\n  // keep me\n  \"mcpServers\": {}\n}";
        Write(original, ".cursor", "mcp.json");

        var error = Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Cursor, project: true));

        Assert.Contains("comments", error.Message);
        Assert.Equal(original, File.ReadAllText(Path.Combine(project, ".cursor", "mcp.json")));
    }

    [Fact]
    public void ASlashPairInsideAStringIsNotAComment() {
        Write("{\"mcpServers\":{\"remote\":{\"url\":\"https://example.com/mcp\"}}}", ".cursor", "mcp.json");

        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Cursor, project: true);

        Assert.Equal("https://example.com/mcp", Read(".cursor", "mcp.json")["mcpServers"]["remote"].Value<string>("url"));
    }

    [Fact]
    public void AnUnparseableFileIsRefused() {
        Write("{ not json", ".cursor", "mcp.json");

        var error = Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Cursor, project: true));

        Assert.Contains("Could not parse", error.Message);
    }

    private static string Output(Action command) {
        var original = System.Console.Out;
        var captured = new StringWriter();
        System.Console.SetOut(captured);
        try {
            command();
        }
        finally {
            System.Console.SetOut(original);
        }
        return captured.ToString();
    }

    /// <summary>A hard link to the old file keeps the old text only when the config is replaced, not rewritten.</summary>
    [Fact]
    [Trait("Purpose", "Regression")]
    public void AJsonConfigIsReplacedRatherThanRewrittenInPlace() {
        const string original = "{\"mcpServers\":{}}";
        Write(original, ".cursor", "mcp.json");
        var config = Path.Combine(project, ".cursor", "mcp.json");
        var oldFile = Path.Combine(project, ".cursor", "old.json");
        Assert.True(CreateHardLink(oldFile, config, IntPtr.Zero), "CreateHardLink failed: " + Marshal.GetLastPInvokeError());

        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Cursor, project: true);

        Assert.Equal(original, File.ReadAllText(oldFile));
        Assert.NotNull(Read(".cursor", "mcp.json")["mcpServers"]["pyrevit"]);
        Assert.Equal(new[] { "mcp.json", "old.json" }, Directory.GetFiles(Path.GetDirectoryName(config)).Select(Path.GetFileName).Order());
    }

    [Fact]
    [Trait("Purpose", "Regression")]
    public void TheTemporaryConfigOfAnOwnerOnlyFileIsOwnerOnlyToo() {
        Write("{}", ".cursor", "mcp.json");
        var config = new FileInfo(Path.Combine(project, ".cursor", "mcp.json"));
        var owner = WindowsIdentity.GetCurrent().User!;
        var ownerOnly = new FileSecurity();
        ownerOnly.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        ownerOnly.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl, AccessControlType.Allow));
        config.SetAccessControl(ownerOnly);
        var temporary = config.FullName + ".tmp";

        McpClient.WriteWithAccessRulesOf(config.FullName, temporary, "{ }");

        var rules = new FileInfo(temporary).GetAccessControl()
            .GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>();
        Assert.Equal(owner, Assert.Single(rules).IdentityReference);
        Assert.Equal("{ }", File.ReadAllText(temporary));
    }

    [Fact]
    [Trait("Purpose", "Regression")]
    public void TheTemporaryConfigIsKeptWhenTheConfigItReplacesIsGone() {
        Write("{}", ".cursor", "mcp.json.tmp");
        var config = Path.Combine(project, ".cursor", "mcp.json");
        var temporary = config + ".tmp";

        McpClient.DeleteLeftover(temporary, config);
        Assert.True(File.Exists(temporary));

        Write("{}", ".cursor", "mcp.json");
        using (new FileStream(temporary, FileMode.Open, FileAccess.Read, FileShare.None)) {
            McpClient.DeleteLeftover(temporary, config);
        }
        Assert.True(File.Exists(temporary));

        McpClient.DeleteLeftover(temporary, config);
        Assert.False(File.Exists(temporary));
    }

    [Fact]
    [Trait("Purpose", "Regression")]
    public void AReplacedConfigKeepsItsOwnAccessRules() {
        Write("{}", ".cursor", "mcp.json");
        var config = new FileInfo(Path.Combine(project, ".cursor", "mcp.json"));
        var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
        var security = config.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(everyone, FileSystemRights.ReadData, AccessControlType.Allow));
        config.SetAccessControl(security);

        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Cursor, project: true);

        var own = config.GetAccessControl().GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>();
        Assert.Contains(own, rule => rule.IdentityReference.Equals(everyone));
    }

    [Fact]
    [Trait("Purpose", "Regression")]
    public void ASymbolicLinkedUserConfigStaysALinkAndItsTargetIsReplaced() {
        Write("{}", ".cursor", "mcp.json");
        Write("{}", "dotfiles", "mcp.json");
        var link = Path.Combine(project, ".cursor", "mcp.json");
        var target = Path.Combine(project, "dotfiles", "mcp.json");
        var previous = McpClient.LinkTarget;
        McpClient.LinkTarget = path => string.Equals(path, link, StringComparison.OrdinalIgnoreCase) ? target : previous(path);
        try {
            McpClient.For(McpClientKind.Cursor).InstallToUserProfile(Environment.ProcessPath, project, project);
        }
        finally {
            McpClient.LinkTarget = previous;
        }

        Assert.Equal("{}", File.ReadAllText(link));
        Assert.NotNull(Read("dotfiles", "mcp.json")["mcpServers"]["pyrevit"]);
    }

    [Theory]
    [Trait("Purpose", "Regression")]
    [InlineData(nameof(McpClientKind.Cursor), ".cursor/mcp.json", "{\"mcpServers\":{\"other\":{}}}")]
    [InlineData(nameof(McpClientKind.VSCode), ".vscode/mcp.json", "{\n  // mine\n  \"servers\": {}\n}")]
    [InlineData(nameof(McpClientKind.OpenCode), "opencode.json", "{}")]
    [InlineData(nameof(McpClientKind.Copilot), ".github/mcp.json", "{\"mcpServers\":{}}")]
    public void UninstallingWhatIsNotRegisteredSaysSoAndWritesNothing(string clientName, string file, string content) {
        var client = Enum.Parse<McpClientKind>(clientName);
        var parts = file.Split('/');
        Write(content, parts);

        var output = Output(() => PyRevitCLIAgentCmds.UninstallMcp(client, project: true));

        Assert.Contains($"No MCP server \"pyrevit\" is registered with {client}.", output);
        Assert.DoesNotContain("Removed", output);
        Assert.DoesNotContain("Updated", output);
        Assert.Equal(content, File.ReadAllText(Path.Combine(project, Path.Combine(parts))));
    }

    [Fact]
    public void UninstallingARegisteredEntrySaysItWasRemoved() {
        Write("{\"mcpServers\":{\"pyrevit\":{\"command\":\"y\"}}}", ".cursor", "mcp.json");

        var output = Output(() => PyRevitCLIAgentCmds.UninstallMcp(McpClientKind.Cursor, project: true));

        Assert.Contains("Removed MCP server \"pyrevit\" from Cursor.", output);
    }

    [Fact]
    [Trait("Purpose", "Regression")]
    public void CodexUninstallThroughItsToolSaysWhenNothingWasRegistered() {
        var output = Output(() => PyRevitCLIAgentCmds.UninstallMcp(McpClientKind.Codex, project: false));

        Assert.Contains("No MCP server \"pyrevit\" is registered with Codex.", output);
        Assert.Equal(new[] { "codex mcp remove pyrevit" }, cli.Calls);
    }

    [Theory]
    [Trait("Purpose", "Regression")]
    [InlineData("{\"mcpServers\":{\"pyrevit\":{\"command\":\"x\"}}}", true)]
    [InlineData("{\"pyrevit\":{\"command\":\"x\"}}", true)]
    [InlineData("{\"mcpServers\":{\"other\":{}}}", false)]
    [InlineData("{\"mcpServers\":null}", false)]
    [InlineData("{\"mcpServers\":[]}", false)]
    public void AClaudeProjectInstallWarnsWhenItTakesOverACopilotEntry(string copilotConfig, bool warns) {
        Write(copilotConfig, ".github", "mcp.json");

        var output = Output(() => PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Claude, project: true));

        Assert.Equal(warns, output.Contains("Warning: Copilot now ignores"));
        Assert.Equal(warns, output.Contains("\"timeout\": 3600000"));
    }

    [Fact]
    public void AClaudeUserInstallDoesNotWarnAboutTheProjectFiles() {
        Write("{\"mcpServers\":{\"pyrevit\":{\"command\":\"x\"}}}", ".github", "mcp.json");

        var output = Output(() => PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Claude, project: false));

        Assert.DoesNotContain("Warning", output);
    }

    [Fact]
    public void ClaudeIsRegisteredThroughItsOwnToolAtTheRequestedScope() {
        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Claude, project: false);
        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Claude, project: true);

        Assert.Equal(new[] {
            "claude mcp remove --scope user pyrevit [ignore failure]",
            "claude mcp add --scope user pyrevit -- \"" + Environment.ProcessPath + "\" mcp",
            "claude mcp remove --scope project pyrevit [ignore failure]",
            "claude mcp add --scope project pyrevit -- \"" + Environment.ProcessPath + "\" mcp",
        }, cli.Calls);
    }

    [Fact]
    public void CodexIsRegisteredThroughItsOwnTool() {
        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Codex, project: false);

        Assert.Equal(new[] {
            "codex mcp remove pyrevit [ignore failure]",
            "codex mcp add pyrevit -- \"" + Environment.ProcessPath + "\" mcp",
        }, cli.Calls);
    }

    [Fact]
    public void ClaudeAndCodexAreUnregisteredThroughTheirOwnTool() {
        PyRevitCLIAgentCmds.UninstallMcp(McpClientKind.Claude, project: false);
        PyRevitCLIAgentCmds.UninstallMcp(McpClientKind.Claude, project: true);
        PyRevitCLIAgentCmds.UninstallMcp(McpClientKind.Codex, project: false);

        Assert.Equal(new[] {
            "claude mcp remove --scope user pyrevit",
            "claude mcp remove --scope project pyrevit",
            "codex mcp remove pyrevit",
        }, cli.Calls);
    }

    [Fact]
    public void CodexHasNoProjectScopeAndRejectsIt() {
        var error = Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Codex, project: true));

        Assert.Contains("--project", error.Message);
        Assert.Empty(cli.Calls);
    }
}

[Collection(CliGlobalState.Name)]
[Trait("Environment", "HostFree")]
[Trait("Level", "Integration")]
public class McpOwnedUninstallTests : IDisposable {
    private readonly string root = Directory.CreateTempSubdirectory("pyrevit-mcp-profile-").FullName;
    private readonly string thisExecutable = Environment.ProcessPath;
    private readonly ClientCliRecorder cli = new ClientCliRecorder();
    private const string OtherInstall = @"C:\Other Install\bin\pyrevit.exe";

    public void Dispose() {
        cli.Dispose();
        Directory.Delete(root, recursive: true);
    }

    private string Home(string name = "home") => Path.Combine(root, name);

    private string AppData(string name = "home") => Path.Combine(Home(name), "AppData", "Roaming");

    private string CursorConfig(string name = "home") => Path.Combine(Home(name), ".cursor", "mcp.json");

    private string VsCodeConfig(string name = "home") => Path.Combine(AppData(name), "Code", "User", "mcp.json");

    private string OpenCodeConfig(string name = "home") => Path.Combine(Home(name), ".config", "opencode", "opencode.json");

    private static void Write(string path, string text) {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text);
    }

    private void RegisterEverywhere(string command, string name = "home") {
        var escaped = Quoted(command);
        Write(CursorConfig(name), "{\"mcpServers\":{\"other\":{\"command\":\"x\"},\"pyrevit\":{\"command\":" + escaped + "}}}");
        Write(VsCodeConfig(name), "{\"servers\":{\"other\":{\"command\":\"x\"},\"pyrevit\":{\"type\":\"stdio\",\"command\":" + escaped + "}}}");
        Write(OpenCodeConfig(name), "{\"mcp\":{\"other\":{\"command\":[\"x\"]},\"pyrevit\":{\"type\":\"local\",\"command\":[" + escaped + ",\"mcp\"]}}}");
    }

    private static string Quoted(string value) => pyRevitLabs.Json.JsonConvert.ToString(value);

    private static JObject Read(string path) => JObject.Parse(File.ReadAllText(path));

    private void Uninstall(string name = "home") {
        PyRevitCLIAgentCmds.UninstallMcpFromAllClients(ownedOnly: true, Home(name), AppData(name));
    }

    [Fact]
    public void RemovesTheRegistrationsOfThisInstallAndKeepsOtherServers() {
        RegisterEverywhere(thisExecutable);

        Uninstall();

        Assert.Null(Read(CursorConfig())["mcpServers"]["pyrevit"]);
        Assert.Null(Read(VsCodeConfig())["servers"]["pyrevit"]);
        Assert.Null(Read(OpenCodeConfig())["mcp"]["pyrevit"]);
        Assert.NotNull(Read(CursorConfig())["mcpServers"]["other"]);
        Assert.NotNull(Read(VsCodeConfig())["servers"]["other"]);
        Assert.NotNull(Read(OpenCodeConfig())["mcp"]["other"]);
    }

    [Fact]
    public void KeepsTheRegistrationsOfAnotherInstall() {
        RegisterEverywhere(OtherInstall);

        Uninstall();

        Assert.NotNull(Read(CursorConfig())["mcpServers"]["pyrevit"]);
        Assert.NotNull(Read(VsCodeConfig())["servers"]["pyrevit"]);
        Assert.NotNull(Read(OpenCodeConfig())["mcp"]["pyrevit"]);
    }

    [Fact]
    public void ComparesThePathIgnoringCaseAndDotSegments() {
        var directory = Path.GetDirectoryName(thisExecutable);
        var spelled = Path.Combine(directory, "..", Path.GetFileName(directory), Path.GetFileName(thisExecutable)).ToUpperInvariant();
        RegisterEverywhere(spelled);

        Uninstall();

        Assert.Null(Read(CursorConfig())["mcpServers"]["pyrevit"]);
    }

    [Fact]
    public void KeepsAnEntryWhoseCommandCannotBeRead() {
        Write(CursorConfig(), "{\"mcpServers\":{\"pyrevit\":{}}}");

        Uninstall();

        Assert.NotNull(Read(CursorConfig())["mcpServers"]["pyrevit"]);
    }

    [Fact]
    public void NeverTouchesAnotherProfile() {
        RegisterEverywhere(thisExecutable, "alice");
        RegisterEverywhere(thisExecutable, "bob");
        var bobsFiles = new[] { CursorConfig("bob"), VsCodeConfig("bob"), OpenCodeConfig("bob") };
        var before = bobsFiles.Select(File.ReadAllBytes).ToList();

        Uninstall("alice");

        Assert.Null(Read(CursorConfig("alice"))["mcpServers"]["pyrevit"]);
        for (var index = 0; index < bobsFiles.Length; index++)
            Assert.Equal(before[index], File.ReadAllBytes(bobsFiles[index]));
    }

    [Fact]
    public void SkipsAConfigWithCommentsWithoutStoppingTheOthers() {
        var commented = "{\n  // mine\n  \"mcpServers\": {\"pyrevit\": {\"command\": " + Quoted(thisExecutable) + "}}\n}";
        Write(CursorConfig(), commented);
        Write(VsCodeConfig(), "{\"servers\":{\"pyrevit\":{\"command\":" + Quoted(thisExecutable) + "}}}");

        Uninstall();

        Assert.Equal(commented, File.ReadAllText(CursorConfig()));
        Assert.Null(Read(VsCodeConfig())["servers"]["pyrevit"]);
    }

    [Fact]
    public void AMissingProfileCreatesNothing() {
        Directory.CreateDirectory(Home());

        Uninstall();

        Assert.Empty(Directory.GetFileSystemEntries(Home()));
    }

    [Fact]
    public void LeavesClientsManagedByTheirOwnToolAloneWhenTheyNameAnotherInstall() {
        var claude = Path.Combine(Home(), ".claude.json");
        var codex = Path.Combine(Home(), ".codex", "config.toml");
        Write(claude, "{\"mcpServers\":{\"pyrevit\":{\"command\":" + Quoted(OtherInstall) + "}}}");
        Write(codex, "[mcp_servers.pyrevit]\ncommand = '" + OtherInstall + "'\n");
        var before = new[] { File.ReadAllBytes(claude), File.ReadAllBytes(codex) };

        Uninstall();

        Assert.Equal(before[0], File.ReadAllBytes(claude));
        Assert.Equal(before[1], File.ReadAllBytes(codex));
        Assert.Empty(cli.Calls);
    }

    [Fact]
    public void RunsNoToolForClientsThatHaveNoConfigInTheProfile() {
        Directory.CreateDirectory(Home());

        Uninstall();

        Assert.Empty(cli.Calls);
    }
}

[Collection(CliGlobalState.Name)]
[Trait("Environment", "HostFree")]
[Trait("Level", "Integration")]
public class CodexTomlFallbackTests : IDisposable {
    private readonly string home = Directory.CreateTempSubdirectory("pyrevit-codex-home-").FullName;
    private readonly ClientCliRecorder cli = new ClientCliRecorder();
    private readonly Func<string> previousHome = CodexMcpClient.HomeFolder;

    public CodexTomlFallbackTests() {
        PyRevitCLIAgentCmds.ClientToolFound = tool => false;
        CodexMcpClient.HomeFolder = () => home;
    }

    public void Dispose() {
        CodexMcpClient.HomeFolder = previousHome;
        cli.Dispose();
        Directory.Delete(home, recursive: true);
    }

    private string ConfigPath => Path.Combine(home, ".codex", "config.toml");

    private string ReadConfig() => File.ReadAllText(ConfigPath);

    private void WriteConfig(string text) {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath));
        File.WriteAllText(ConfigPath, text);
    }

    private static string Lf(string text) => text.Replace("\r\n", "\n");

    private const string Existing =
        "# my settings\n"
        + "model = \"gpt-5\"\n"
        + "\n"
        + "[mcp_servers.other]\n"
        + "command = \"x\"\n"
        + "\n"
        + "[mcp_servers.pyrevit]\n"
        + "command = 'C:\\Old\\pyrevit.exe'\n"
        + "args = [\"mcp\"]\n"
        + "default_tools_approval_mode = \"approve\"\n"
        + "\n"
        + "[mcp_servers.pyrevit.tools.run_query]\n"
        + "approval_mode = \"approve\"\n"
        + "\n"
        + "# the last server\n"
        + "[mcp_servers.last]\n"
        + "command = \"y\"\n";

    [Fact]
    public void ConfigIsCreatedWhenCodexIsNotInstalled() {
        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Codex, project: false);

        var text = Lf(ReadConfig());
        Assert.Equal(Environment.ProcessPath, CodexToml.ReadCommand(text));
        Assert.Contains("\nargs = [\"mcp\"]\n", text);
        Assert.Contains("\ntool_timeout_sec = 3600\n", text);
        Assert.DoesNotContain("default_tools_approval_mode", text);
        Assert.Empty(cli.Calls);
    }

    [Fact]
    public void InstallReplacesOnlyItsOwnTable() {
        WriteConfig(Existing);

        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Codex, project: false);

        var text = Lf(ReadConfig());
        Assert.StartsWith("# my settings\nmodel = \"gpt-5\"\n\n[mcp_servers.other]\ncommand = \"x\"\n\n[mcp_servers.pyrevit]\ncommand = ", text);
        Assert.Equal(Environment.ProcessPath, CodexToml.ReadCommand(text));
        Assert.Contains("\nargs = [\"mcp\"]\ntool_timeout_sec = 3600\n\n[mcp_servers.pyrevit.tools.run_query]\napproval_mode = \"approve\"\n\n# the last server\n[mcp_servers.last]\ncommand = \"y\"\n", text);
        Assert.DoesNotContain("default_tools_approval_mode", text);
        Assert.DoesNotContain("C:\\Old", text);
        Assert.Equal(1, text.Split("[mcp_servers.pyrevit]").Length - 1);
    }

    [Fact]
    public void InstallingTwiceChangesNothingTheSecondTime() {
        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Codex, project: false);
        var first = ReadConfig();

        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Codex, project: false);

        Assert.Equal(first, ReadConfig());
    }

    [Fact]
    [Trait("Purpose", "Regression")]
    public void UninstallWithoutAnEntrySaysSoAndWritesNothing() {
        var original = System.Console.Out;
        var captured = new StringWriter();
        System.Console.SetOut(captured);
        try {
            PyRevitCLIAgentCmds.UninstallMcp(McpClientKind.Codex, project: false);
        }
        finally {
            System.Console.SetOut(original);
        }

        Assert.Contains("No MCP server \"pyrevit\" is registered with Codex.", captured.ToString());
        Assert.False(File.Exists(ConfigPath));
    }

    [Fact]
    public void UninstallRemovesOnlyItsOwnTable() {
        WriteConfig(Existing);

        PyRevitCLIAgentCmds.UninstallMcp(McpClientKind.Codex, project: false);

        Assert.Equal(
            "# my settings\nmodel = \"gpt-5\"\n\n[mcp_servers.other]\ncommand = \"x\"\n\n"
            + "# the last server\n[mcp_servers.last]\ncommand = \"y\"\n",
            Lf(ReadConfig()));
    }

    [Fact]
    public void TablesWithPathAndAtSignKeysSurviveInstallAndUninstall() {
        const string neighbours =
            "[projects.'C:\\Users\\me\\repo']\ntrust_level = \"trusted\"\n\n"
            + "[plugins.\"github@openai-curated\"]\nenabled = true\n";
        WriteConfig("[mcp_servers.pyrevit]\ncommand = 'old'\nargs = [\"mcp\"]\n\n" + neighbours);

        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Codex, project: false);
        Assert.EndsWith("\n\n" + neighbours, Lf(ReadConfig()));

        PyRevitCLIAgentCmds.UninstallMcp(McpClientKind.Codex, project: false);
        Assert.Equal(neighbours, Lf(ReadConfig()));
    }

    [Fact]
    public void OwnedUninstallKeepsAnEntryOfAnotherInstall() {
        WriteConfig(Existing);

        PyRevitCLIAgentCmds.UninstallMcpFromAllClients(ownedOnly: true, home, Path.Combine(home, "AppData"));

        Assert.Equal(Existing, Lf(ReadConfig()));
    }

    [Fact]
    public void OwnedUninstallRemovesAnEntryOfThisInstall() {
        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Codex, project: false);

        PyRevitCLIAgentCmds.UninstallMcpFromAllClients(ownedOnly: true, home, Path.Combine(home, "AppData"));

        Assert.DoesNotContain("pyrevit", ReadConfig());
    }

    [Fact]
    public void CodexFallbackRejectsProjectScope() {
        var error = Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Codex, project: true));

        Assert.Contains("--project", error.Message);
        Assert.False(File.Exists(ConfigPath));
    }

    [Fact]
    public void CodexToolIsPreferredWhenItIsFound() {
        PyRevitCLIAgentCmds.ClientToolFound = tool => true;

        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Codex, project: false);

        Assert.False(File.Exists(ConfigPath));
        Assert.Equal(2, cli.Calls.Count);
    }

    [Fact]
    public void CommandWithAQuoteIsWrittenAsABasicString() {
        var text = CodexToml.Upsert(string.Empty, "C:\\it's\\pyrevit.exe", 3600);

        Assert.Contains("command = \"C:\\\\it's\\\\pyrevit.exe\"", text);
        Assert.Equal("C:\\it's\\pyrevit.exe", CodexToml.ReadCommand(text));
    }

    [Fact]
    public void WindowsLineEndingsAreKept() {
        var text = CodexToml.Upsert("model = \"x\"\r\n\r\n[mcp_servers.pyrevit]\r\ncommand = 'a'\r\n", "b", 3600);

        Assert.Equal("model = \"x\"\r\n\r\n[mcp_servers.pyrevit]\r\ncommand = 'b'\r\nargs = [\"mcp\"]\r\ntool_timeout_sec = 3600\r\n", text);
    }

    [Fact]
    public void QuotedHeaderIsReplacedInPlace() {
        var text = CodexToml.Upsert("model = \"x\"\n\n[\"mcp_servers\".\"pyrevit\"]\ncommand = 'a'\n", "b", 3600);

        Assert.Equal("model = \"x\"\n\n[mcp_servers.pyrevit]\ncommand = 'b'\nargs = [\"mcp\"]\ntool_timeout_sec = 3600\n", text);
    }

    [Fact]
    public void HeaderInsideAMultilineStringIsLeftAlone() {
        var original = "developer_instructions = \"\"\"\n[mcp_servers.pyrevit]\ncommand = 'a'\n\"\"\"\n";

        var installed = CodexToml.Upsert(original, "b", 3600);

        Assert.StartsWith(original, installed);
        Assert.StartsWith(original, CodexToml.Remove(installed));
        Assert.Equal(original, CodexToml.Remove(original));
    }

    [Fact]
    public void OrphanedSubTableIsRemovedWithoutTheMainTable() {
        var text = CodexToml.Remove("model = \"x\"\n\n[mcp_servers.pyrevit.tools.run_query]\napproval_mode = \"approve\"\n");

        Assert.Equal("model = \"x\"\n", text);
    }

    private static Tomlyn.Model.TomlTable PyRevitTable(string toml) {
        var model = Tomlyn.Toml.ToModel(toml);
        var servers = (Tomlyn.Model.TomlTable)model["mcp_servers"];
        return (Tomlyn.Model.TomlTable)servers["pyrevit"];
    }

    [Fact]
    public void UpsertAndRemoveProduceValidToml() {
        var original = "text = \"\"\"text\"\"\"\"\n\n[mcp_servers.other]\ncommand = \"x\"\n\n[mcp_servers.pyrevit]\ncommand = 'old'\n\n[mcp_servers.pyrevit.tools.run_query]\napproval_mode = \"approve\"\n";

        var created = CodexToml.Upsert(string.Empty, "C:\\it's\\pyrevit.exe", 3600);
        Assert.Equal("C:\\it's\\pyrevit.exe", PyRevitTable(created)["command"]);

        var replaced = CodexToml.Upsert(original, "b", 3600);
        var table = PyRevitTable(replaced);
        Assert.Equal("b", table["command"]);
        Assert.Equal(3600L, table["tool_timeout_sec"]);
        Assert.Equal("text\"", ((Tomlyn.Model.TomlTable)Tomlyn.Toml.ToModel(replaced))["text"]);
        Assert.True(table.ContainsKey("tools"));

        var removed = Tomlyn.Toml.ToModel(CodexToml.Remove(replaced));
        var servers = (Tomlyn.Model.TomlTable)removed["mcp_servers"];
        Assert.True(servers.ContainsKey("other"));
        Assert.False(servers.ContainsKey("pyrevit"));

        var orphaned = Tomlyn.Toml.ToModel(CodexToml.Remove("[mcp_servers.pyrevit.tools.run_query]\napproval_mode = \"approve\"\n"));
        Assert.Empty(orphaned);
    }

    [Theory]
    [InlineData("[mcp_servers]\npyrevit.command = 'a'\n")]
    [InlineData("[mcp_servers]\n\"pyrevit\".command = 'a'\n")]
    [InlineData("[mcp_servers]\npyrevit = { command = 'a' }\n")]
    [InlineData("[\"mcp_servers\"]\n\"pyrevit\" = { command = 'a' }\n")]
    [InlineData("mcp_servers.pyrevit.command = 'a'\n")]
    [InlineData("mcp_servers = { pyrevit = { command = 'a' } }\n")]
    [InlineData("mcp_servers = { other = { command = 'x' } }\n")]
    public void DottedOrInlineDefinitionIsRefused(string original) {
        Assert.Throws<PyRevitException>(() => CodexToml.Upsert(original, "b", 3600));
        Assert.Throws<PyRevitException>(() => CodexToml.Remove(original));

        WriteConfig(original);
        Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Codex, project: false));
        Assert.Equal(original, Lf(ReadConfig()));
    }

    [Fact]
    public void DottedDefinitionInsideAMultilineStringIsIgnored() {
        var original = "[mcp_servers]\ntext = \"\"\"\npyrevit.command = 'a'\n\"\"\"\n";

        Assert.StartsWith(original, CodexToml.Upsert(original, "b", 3600));
    }

    [Fact]
    public void ClosingQuoteRunIsConsumedGreedily() {
        var basic = "a = \"\"\"text\"\"\"\" # \" \"\"\"\n\n[mcp_servers.pyrevit]\ncommand = 'a'\n";
        var literal = "a = '''text'''' # ' '''\n\n[mcp_servers.pyrevit]\ncommand = 'a'\n";

        foreach (var original in new[] { basic, literal }) {
            var installed = CodexToml.Upsert(original, "b", 3600);
            Assert.Equal(1, installed.Split("[mcp_servers.pyrevit]").Length - 1);
            Assert.Equal("b", PyRevitTable(installed)["command"]);
            Assert.DoesNotContain("pyrevit", CodexToml.Remove(original));
        }
    }

    [Fact]
    public void CommentSeparatedFromTheNextHeaderByABlankLineIsKept() {
        var text = CodexToml.Remove("[mcp_servers.pyrevit]\ncommand = 'a'\n# about last\n\n[mcp_servers.last]\ncommand = 'y'\n");

        Assert.Equal("# about last\n\n[mcp_servers.last]\ncommand = 'y'\n", text);
    }

    [Fact]
    public void OriginalConfigIsBackedUpOnlyOnce() {
        var backup = ConfigPath + ".pyrevit.bak";
        WriteConfig(Existing);

        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Codex, project: false);
        Assert.Equal(Existing, Lf(File.ReadAllText(backup)));

        PyRevitCLIAgentCmds.UninstallMcp(McpClientKind.Codex, project: false);
        Assert.Equal(Existing, Lf(File.ReadAllText(backup)));
    }

    [Fact]
    public void FreshConfigIsNotBackedUp() {
        PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Codex, project: false);

        Assert.False(File.Exists(ConfigPath + ".pyrevit.bak"));
    }

    [Fact]
    public void InvalidUtf8IsRefusedAndLeftUntouched() {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath));
        var bytes = new byte[] { (byte)'a', (byte)' ', (byte)'=', (byte)' ', (byte)'"', 0xFF, 0xFE, (byte)'"', (byte)'\n' };
        File.WriteAllBytes(ConfigPath, bytes);

        var error = Assert.Throws<PyRevitException>(() => PyRevitCLIAgentCmds.InstallMcp(McpClientKind.Codex, project: false));

        Assert.Contains("UTF-8", error.Message);
        Assert.Equal(bytes, File.ReadAllBytes(ConfigPath));
        Assert.False(File.Exists(ConfigPath + ".pyrevit.bak"));
    }
}
