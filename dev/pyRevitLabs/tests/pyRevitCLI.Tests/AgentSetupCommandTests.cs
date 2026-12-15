using System;
using System.Collections.Generic;
using System.Linq;
using DocoptNet;
using pyRevitLabs.Common;
using pyRevitLabs.Json.Linq;

using Console = Colorful.Console;

namespace pyRevitCLI.Tests;

/// <summary>Covers the output, exit code, client names and usage patterns of <c>pyrevit agent setup</c>.</summary>
[Collection(CliGlobalState.Name)]
[Trait("Environment", "HostFree")]
[Trait("Level", "Unit")]
public class AgentSetupCommandTests {
    private static SetupResult R(string client, SetupOutcome outcome, string detail = "", bool skills = false) =>
        new(client, outcome, detail, skills);

    private static IDictionary<string, ValueObject> Parse(params string[] argv) {
        var usage = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "UsagePatterns.txt"));
        return new Docopt().Apply(usage, argv, help: false, exit: false);
    }

    [Fact]
    public void ConnectedClientsGetOneLineEachAndOneNextStep() {
        var text = PyRevitAgentSetup.FormatReport(new[] {
            R("claude", SetupOutcome.Connected, "connected", true),
            R("cursor", SetupOutcome.AlreadySetUp, "already set up"),
            R("codex", SetupOutcome.SkippedOtherInstall, "connected to a different install"),
            R("vscode", SetupOutcome.SkippedNotFound, "not found on this machine"),
            R("opencode", SetupOutcome.Failed, "boom"),
        }, json: false);
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();

        Assert.Equal("Claude Code     connected, skills installed", lines[0]);
        Assert.Equal("Cursor          already set up", lines[1]);
        Assert.Equal("Codex           skipped: connected to a different install", lines[2]);
        Assert.Equal("VS Code         skipped: not found on this machine", lines[3]);
        Assert.Equal("opencode        failed: boom", lines[4]);
        Assert.Single(lines, l => l.StartsWith("Next:"));
        Assert.Contains("restart Claude Code", lines.Single(l => l.StartsWith("Next:")));
        Assert.Contains("open Revit model", lines.Single(l => l.StartsWith("Next:")));
        Assert.DoesNotContain("--client", text);
    }

    [Fact]
    public void ConnectedWithoutSkillsKeepsItsDetail() {
        var text = PyRevitAgentSetup.FormatReport(new[] {
            R("claude", SetupOutcome.Connected, "connected, skills not installed: nope"),
        }, json: false);

        Assert.StartsWith("Claude Code     connected, skills not installed: nope", text);
    }

    [Fact]
    public void NothingDetectedHintsAtClientAndMcpInstall() {
        var text = PyRevitAgentSetup.FormatReport(new[] {
            R("claude", SetupOutcome.SkippedNotFound, "not found on this machine"),
            R("cursor", SetupOutcome.SkippedNotFound, "not found on this machine"),
        }, json: false);

        Assert.Contains("--client", text);
        Assert.Contains("pyrevit mcp install <client>", text);
        Assert.DoesNotContain("Next:", text);
    }

    [Fact]
    public void OnlyAlreadySetUpHasNoRestartStep() {
        var text = PyRevitAgentSetup.FormatReport(new[] { R("cursor", SetupOutcome.AlreadySetUp, "already set up") }, json: false);

        Assert.DoesNotContain("restart", text);
        Assert.Contains("open Revit model", text);
    }

    [Fact]
    public void JsonIsAnArrayOfClientOutcomeDetailAndSkills() {
        var array = JArray.Parse(PyRevitAgentSetup.FormatReport(new[] {
            R("claude", SetupOutcome.Connected, "connected", true),
            R("codex", SetupOutcome.Failed, "boom"),
        }, json: true));

        Assert.Equal(2, array.Count);
        Assert.Equal("claude", array[0].Value<string>("client"));
        Assert.Equal("Connected", array[0].Value<string>("outcome"));
        Assert.Equal("connected", array[0].Value<string>("detail"));
        Assert.True(array[0].Value<bool>("skillsInstalled"));
        Assert.Equal("Failed", array[1].Value<string>("outcome"));
        Assert.False(array[1].Value<bool>("skillsInstalled"));
    }

    [Fact]
    public void ExitCodeIsNonZeroOnlyWhenAttemptsAllFailed() {
        Assert.Equal(0, PyRevitAgentSetup.ExitCode(new SetupResult[0]));
        Assert.Equal(0, PyRevitAgentSetup.ExitCode(new[] { R("a", SetupOutcome.SkippedNotFound) }));
        Assert.Equal(0, PyRevitAgentSetup.ExitCode(new[] { R("a", SetupOutcome.SkippedOtherInstall) }));
        Assert.Equal(0, PyRevitAgentSetup.ExitCode(new[] { R("a", SetupOutcome.AlreadySetUp) }));
        Assert.Equal(0, PyRevitAgentSetup.ExitCode(new[] { R("a", SetupOutcome.Connected), R("b", SetupOutcome.Failed) }));
        Assert.Equal(1, PyRevitAgentSetup.ExitCode(new[] { R("a", SetupOutcome.Failed) }));
        Assert.Equal(1, PyRevitAgentSetup.ExitCode(new[] { R("a", SetupOutcome.Failed), R("b", SetupOutcome.SkippedNotFound) }));
    }

    [Theory]
    [InlineData("claude", "Claude", "claude")]
    [InlineData("codex", "Codex", "agents")]
    [InlineData("cursor", "Cursor", "agents")]
    [InlineData("vscode", "VSCode", "agents")]
    [InlineData("opencode", "OpenCode", "agents")]
    [InlineData("CURSOR", "Cursor", "agents")]
    public void ClientNamesMapToAKindAndASkillsTarget(string name, string kind, string target) {
        Assert.Equal(kind, PyRevitAgentSetup.ParseClient(name).ToString());
        Assert.Equal(target, PyRevitAgentSetup.SkillsTarget(PyRevitAgentSetup.ParseClient(name)));
    }

    [Theory]
    [InlineData("chatgpt")]
    [InlineData("nope")]
    [InlineData("")]
    public void UnknownClientNamesListTheValidOnes(string name) {
        var error = Assert.Throws<PyRevitException>(() => PyRevitAgentSetup.ParseClient(name));

        Assert.Contains("claude, codex, cursor, vscode, opencode", error.Message);
    }

    [Fact]
    public void QuietlySwallowsConsoleOutputAndReturnsTheFailure() {
        var captured = new System.IO.StringWriter();
        var previous = System.Console.Out;
        System.Console.SetOut(captured);
        try {
            Assert.Null(PyRevitAgentSetup.Quietly(() => Console.WriteLine("Updated x")));
            var failure = PyRevitAgentSetup.Quietly(() => throw new PyRevitException("bad"));

            Assert.Equal("bad", failure.Message);
            System.Console.Write("after");
            Assert.Equal("after", captured.ToString());
        }
        finally {
            System.Console.SetOut(previous);
        }
    }

    [Fact]
    public void RunReportsExplicitClientAndUnregisteredStateThroughTheDelegates() {
        var registered = new List<string>();
        var results = PyRevitAgentSetup.Run(new SetupContext {
            Clients = new[] { "codex" },
            IsDetected = _ => true,
            GetRegistration = _ => RegistrationState.NotRegistered,
            Register = c => { registered.Add(c); return null; },
            ReadsSkillFolders = _ => true,
            InstallSkills = _ => null,
        });

        Assert.Equal(new[] { "codex" }, registered);
        Assert.Equal(SetupOutcome.Connected, results.Single().Outcome);
    }

    [Theory]
    [InlineData("agent", "setup")]
    [InlineData("agent", "setup", "--client=cursor")]
    [InlineData("agent", "setup", "--force")]
    [InlineData("agent", "setup", "--json")]
    [InlineData("agent", "setup", "--client=codex", "--force", "--json")]
    public void SetupParses(params string[] argv) {
        var arguments = Parse(argv);

        Assert.True(arguments["agent"].IsTrue);
        Assert.True(arguments["setup"].IsTrue);
        Assert.Equal(argv.Contains("--force"), arguments["--force"].IsTrue);
        Assert.Equal(argv.Contains("--json"), arguments["--json"].IsTrue);
        Assert.Equal(argv.FirstOrDefault(a => a.StartsWith("--client="))?.Substring(9), arguments["--client"].Value as string);
    }

    [Theory]
    [InlineData("-h")]
    [InlineData("--help")]
    public void SetupHelpIsRecognisedAndPrintsTheSetupPage(string flag) {
        var arguments = Parse("agent", "setup", flag);

        Assert.True(arguments["setup"].IsTrue);
        Assert.True(arguments["--help"].IsTrue || arguments["-h"].IsTrue);
        var page = PyRevitCLIAppHelps.HelpText(PyRevitCLICommandType.AgentSetup);
        Assert.Contains("--client=<client>", page);
        Assert.Contains("--force", page);
        Assert.Contains("--json", page);
    }

    [Fact]
    public void AlreadySetUpReportsSkillsWhenInstalled() {
        var text = PyRevitAgentSetup.FormatReport(new[] { R("cursor", SetupOutcome.AlreadySetUp, "already set up", true) }, json: false);

        Assert.StartsWith("Cursor          already set up, skills installed", text);
    }

    [Fact]
    public void AlreadySetUpWithoutSkillsShowsItsDetail() {
        var text = PyRevitAgentSetup.FormatReport(new[] { R("cursor", SetupOutcome.AlreadySetUp, "already set up, skills not installed: x") }, json: false);

        Assert.StartsWith("Cursor          already set up, skills not installed: x", text);
    }

    [Fact]
    public void AgentHostIsEnabledWhenOffAndNotManaged() {
        var enabled = false;

        var note = PyRevitAgentSetup.EnableAgentHost(() => false, () => false, () => enabled = true);

        Assert.True(enabled);
        Assert.Equal("Agent host enabled.", note);
    }

    [Fact]
    public void AgentHostAlreadyOnIsLeftAloneSilently() {
        Assert.Null(PyRevitAgentSetup.EnableAgentHost(() => true, () => false, () => throw new InvalidOperationException()));
    }

    [Fact]
    public void AgentHostManagedByAnAdministratorIsReportedAndNotChanged() {
        var note = PyRevitAgentSetup.EnableAgentHost(() => false, () => true, () => throw new InvalidOperationException());

        Assert.Contains("administrator", note);
    }

    [Fact]
    public void AgentHostSetterFailureIsReportedNotThrown() {
        var note = PyRevitAgentSetup.EnableAgentHost(() => false, () => false, () => throw new InvalidOperationException("disk full"));

        Assert.Contains("disk full", note);
        Assert.Contains("pyrevit configs agent enable", note);
    }

    [Theory]
    [InlineData("agent", "status")]
    [InlineData("agent", "run", "setup.py")]
    [InlineData("agent", "skills", "install")]
    public void OtherAgentVerbsStillParse(params string[] argv) {
        var arguments = Parse(argv);

        Assert.False(arguments["setup"].IsTrue);
        Assert.True(arguments["agent"].IsTrue);
    }
}
