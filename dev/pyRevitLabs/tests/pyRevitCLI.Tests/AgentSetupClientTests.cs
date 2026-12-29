using System;
using System.Collections.Generic;
using System.Linq;
using pyRevitLabs.Common;

using Console = Colorful.Console;

namespace pyRevitCLI.Tests;

/// <summary>Covers client names, console muting and agent host enabling for <c>pyrevit agent setup</c>.</summary>
[Collection(CliGlobalState.Name)]
[Trait("Environment", "HostFree")]
[Trait("Level", "Unit")]
public class AgentSetupClientTests {
    [Theory]
    [InlineData("claude", "Claude", "claude")]
    [InlineData("codex", "Codex", "agents")]
    [InlineData("cursor", "Cursor", "agents")]
    [InlineData("vscode", "VSCode", "agents")]
    [InlineData("opencode", "OpenCode", "agents")]
    [InlineData("copilot", "Copilot", "agents")]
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

        Assert.Contains("claude, codex, cursor, vscode, opencode, copilot", error.Message);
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
    public void AgentHostIsEnabledWhenOffAndNotManaged() {
        var enabled = false;

        var note = PyRevitAgentSetup.EnableAgentHost(() => false, () => false, () => enabled = true);

        Assert.True(enabled);
        Assert.Equal("Agent host enabled.", note);
    }

    [Fact]
    public void AgentHostStateQueriesThatThrowAreReportedNotThrown() {
        var unreadable = PyRevitAgentSetup.EnableAgentHost(() => throw new UnauthorizedAccessException("denied"), () => false, () => { });
        var unreadableManaged = PyRevitAgentSetup.EnableAgentHost(() => false, () => throw new UnauthorizedAccessException("denied"), () => { });

        Assert.Contains("denied", unreadable);
        Assert.Contains("denied", unreadableManaged);
    }

    [Fact]
    public void AgentHostIsNotChangedFromAnElevatedShell() {
        var changed = false;

        var note = PyRevitAgentSetup.EnableAgentHost(() => false, () => false, () => changed = true, () => true);

        Assert.False(changed);
        Assert.Contains("elevated", note);
        Assert.Contains("pyrevit configs agent enable", note);
    }

    [Fact]
    public void AnElevatedShellStillLeavesAnEnabledHostAlone() {
        Assert.Null(PyRevitAgentSetup.EnableAgentHost(() => true, () => false, () => throw new InvalidOperationException(), () => true));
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
}
