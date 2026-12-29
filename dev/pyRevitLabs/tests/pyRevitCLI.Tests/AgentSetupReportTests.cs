using System;
using System.Collections.Generic;
using System.Linq;
using pyRevitLabs.Json.Linq;

namespace pyRevitCLI.Tests;

/// <summary>Covers the report text, JSON and exit code of <c>pyrevit agent setup</c>.</summary>
[Trait("Environment", "HostFree")]
[Trait("Level", "Unit")]
public class AgentSetupReportTests {
    private static SetupResult R(string client, SetupOutcome outcome, string detail = "", bool skills = false) =>
        new(client, outcome, detail, skills);

    [Fact]
    public void ConnectedClientsGetOneLineEachAndOneNextStep() {
        var text = PyRevitAgentSetup.FormatReport(new[] {
            R("claude", SetupOutcome.Connected, "connected, skills installed", true),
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
    public void OnlyAlreadySetUpKeepsAConditionalRestartStepSoARetryStaysValid() {
        var text = PyRevitAgentSetup.FormatReport(new[] { R("cursor", SetupOutcome.AlreadySetUp, "already set up") }, json: false);

        Assert.Contains("Next: if the assistant does not see pyRevit yet, restart Cursor, then ask the assistant about the open Revit model.", text);
    }

    [Fact]
    public void JsonIsAnArrayOfClientOutcomeDetailAndSkills() {
        var array = JArray.Parse(PyRevitAgentSetup.FormatReport(new[] {
            R("claude", SetupOutcome.Connected, "connected, skills installed", true),
            R("codex", SetupOutcome.Failed, "boom"),
        }, json: true));

        Assert.Equal(2, array.Count);
        Assert.Equal("claude", array[0].Value<string>("client"));
        Assert.Equal("Connected", array[0].Value<string>("outcome"));
        Assert.Equal("connected, skills installed", array[0].Value<string>("detail"));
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

    [Fact]
    public void AlreadySetUpReportsSkillsWhenInstalled() {
        var text = PyRevitAgentSetup.FormatReport(new[] { R("cursor", SetupOutcome.AlreadySetUp, "already set up, skills installed", true) }, json: false);

        Assert.StartsWith("Cursor          already set up, skills installed", text);
    }

    [Fact]
    public void AlreadySetUpWithoutSkillsShowsItsDetail() {
        var text = PyRevitAgentSetup.FormatReport(new[] { R("cursor", SetupOutcome.AlreadySetUp, "already set up, skills not installed: x") }, json: false);

        Assert.StartsWith("Cursor          already set up, skills not installed: x", text);
    }

    [Fact]
    public void HostNoteComesBeforeTheNextStepLine() {
        var text = PyRevitAgentSetup.FormatReport(new[] { R("claude", SetupOutcome.Connected, "connected, skills installed", true) }, json: false, hostNote: "Agent host enabled.");
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();

        Assert.Equal("Agent host enabled.", lines[^2]);
        Assert.StartsWith("Next:", lines[^1]);
    }

    [Fact]
    public void BlockedClientsShowTheirReason() {
        var text = PyRevitAgentSetup.FormatReport(new[] { R("claude", SetupOutcome.SkippedBlocked, "run it from a normal, non-elevated terminal") }, json: false);

        Assert.StartsWith("Claude Code     skipped: run it from a normal, non-elevated terminal", text);
        Assert.DoesNotContain("No supported AI app", text);
    }

    [Fact]
    public void NextStepAsksToReloadRevitFirstWhenTheHostWasJustEnabled() {
        var text = PyRevitAgentSetup.FormatReport(new[] { R("claude", SetupOutcome.Connected, "connected, skills installed", true) }, json: false, hostNote: PyRevitAgentSetup.HostEnabledNote, hostEnabledNow: true);

        Assert.Contains("Next: reload pyRevit or restart Revit, restart Claude Code, then ask the assistant about the open Revit model.", text);
    }

    [Fact]
    public void NextStepForAlreadySetUpAlsoAsksToReloadWhenTheHostWasJustEnabled() {
        var text = PyRevitAgentSetup.FormatReport(new[] { R("cursor", SetupOutcome.AlreadySetUp, "already set up") }, json: false, hostNote: PyRevitAgentSetup.HostEnabledNote, hostEnabledNow: true);

        Assert.Contains("Next: reload pyRevit or restart Revit, restart Cursor, then ask the assistant about the open Revit model.", text);
    }

    [Fact]
    public void NextStepStaysSimpleWhenTheHostWasNotEnabledByThisRun() {
        var text = PyRevitAgentSetup.FormatReport(new[] { R("claude", SetupOutcome.Connected, "connected") }, json: false, hostNote: "The agent host is disabled by your administrator.");

        Assert.DoesNotContain("reload", text);
        Assert.Contains("Next: restart Claude Code,", text);
    }

    [Fact]
    public void AMultiLineDetailIsCollapsedToItsFirstLineInTheReportButKeptInJson() {
        var results = new[] { R("vscode", SetupOutcome.Failed, "could not parse mcp.json\nadd this by hand:\n{ \"a\": 1 }") };

        var text = PyRevitAgentSetup.FormatReport(results, json: false);
        var json = PyRevitAgentSetup.FormatReport(results, json: true);

        Assert.Equal("VS Code         failed: could not parse mcp.json", text.Split('\n')[0].TrimEnd('\r'));
        Assert.DoesNotContain("add this by hand", text);
        Assert.Contains("add this by hand", json);
    }
}
