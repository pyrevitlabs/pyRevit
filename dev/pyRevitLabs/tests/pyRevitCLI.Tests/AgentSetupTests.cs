using System;
using System.Collections.Generic;
using System.Linq;

namespace pyRevitCLI.Tests;

/// <summary>Covers the pure per-client planning of <c>pyrevit agent setup</c>.</summary>
[Trait("Environment", "HostFree")]
[Trait("Level", "Unit")]
public class AgentSetupTests {
    private static readonly string[] All = { "claude", "codex", "cursor" };

    private sealed class Probe {
        public readonly List<string> Registered = new();
        public readonly List<string> SkillsFor = new();
        public HashSet<string> Detected = new(All);
        public Dictionary<string, RegistrationState> State = new();
        public HashSet<string> RegisterThrows = new();
        public HashSet<string> RegisterReturns = new();
        public HashSet<string> Blocked = new();
        public readonly List<string> Events = new();
        public bool Force;

        public SetupContext Context(IReadOnlyList<string> clients = null) => new SetupContext {
            Clients = clients ?? All,
            IsDetected = c => Detected.Contains(c),
            GetRegistration = c => State.TryGetValue(c, out var s) ? s : RegistrationState.NotRegistered,
            Register = c => {
                Registered.Add(c);
                Events.Add("register " + c);
                if (RegisterThrows.Contains(c)) throw new InvalidOperationException("boom " + c);
                return RegisterReturns.Contains(c) ? new InvalidOperationException("returned " + c) : null;
            },
            Blocked = c => Blocked.Contains(c) ? "run it from a normal, non-elevated terminal" : null,
            Starting = c => Events.Add("start " + c),
            InstallSkills = c => {
                SkillsFor.Add(c);
                return null;
            },
            Force = Force,
        };
    }

    /// <summary>Every detected client is registered and gets its skills.</summary>
    [Fact]
    public void AllDetectedAreConnectedWithSkills() {
        var probe = new Probe();
        var results = PyRevitAgentSetup.Run(probe.Context());

        Assert.All(results, r => Assert.Equal(SetupOutcome.Connected, r.Outcome));
        Assert.Equal(new[] { "claude", "codex", "cursor" }, results.Select(r => r.Client));
        Assert.All(results, r => Assert.True(r.SkillsInstalled));
        Assert.Equal(new[] { "claude", "codex", "cursor" }, probe.SkillsFor);
    }

    /// <summary>One failing registration is reported and does not stop the others.</summary>
    [Fact]
    public void ThrowingRegistrationFailsOnlyThatClient() {
        var probe = new Probe();
        probe.RegisterThrows.Add("codex");
        var results = PyRevitAgentSetup.Run(probe.Context());

        Assert.Equal(SetupOutcome.Connected, results[0].Outcome);
        Assert.Equal(SetupOutcome.Failed, results[1].Outcome);
        Assert.Contains("boom codex", results[1].Detail);
        Assert.False(results[1].SkillsInstalled);
        Assert.Equal(SetupOutcome.Connected, results[2].Outcome);
        Assert.DoesNotContain("codex", probe.SkillsFor);
    }

    /// <summary>A registration that returns an exception is a failure too.</summary>
    [Fact]
    public void ReturnedRegistrationExceptionFailsTheClient() {
        var probe = new Probe();
        probe.RegisterReturns.Add("claude");
        var results = PyRevitAgentSetup.Run(probe.Context());

        Assert.Equal(SetupOutcome.Failed, results[0].Outcome);
        Assert.Contains("returned claude", results[0].Detail);
        Assert.Equal(SetupOutcome.Connected, results[1].Outcome);
    }

    /// <summary>A client already registered to this install is not registered again, but skills are still installed.</summary>
    [Fact]
    public void RegisteredHereIsAlreadySetUpWithoutRegisteringAndStillInstallsSkills() {
        var probe = new Probe();
        probe.State["claude"] = RegistrationState.RegisteredHere;
        probe.State["cursor"] = RegistrationState.RegisteredHere;
        var results = PyRevitAgentSetup.Run(probe.Context());

        Assert.Equal(SetupOutcome.AlreadySetUp, results[0].Outcome);
        Assert.True(results[0].SkillsInstalled);
        Assert.DoesNotContain("claude", probe.Registered);
        Assert.Contains("claude", probe.SkillsFor);
        Assert.Equal(SetupOutcome.AlreadySetUp, results[2].Outcome);
        Assert.True(results[2].SkillsInstalled);
        Assert.Contains("cursor", probe.SkillsFor);
    }

    /// <summary>A skills failure on an already set up client is reported in its detail, not as a failure.</summary>
    [Fact]
    public void AlreadySetUpWithSkillsFailureReportsItInTheDetail() {
        var probe = new Probe();
        probe.State["claude"] = RegistrationState.RegisteredHere;
        var context = probe.Context(new[] { "claude" });
        context.InstallSkills = _ => new InvalidOperationException("alpha (edited)");
        var result = PyRevitAgentSetup.Run(context).Single();

        Assert.Equal(SetupOutcome.AlreadySetUp, result.Outcome);
        Assert.False(result.SkillsInstalled);
        Assert.Contains("alpha (edited)", result.Detail);
    }

    /// <summary>A registration pointing at another pyrevit.exe is kept without --force.</summary>
    [Fact]
    public void RegisteredElsewhereIsSkippedWithoutForce() {
        var probe = new Probe();
        probe.State["claude"] = RegistrationState.RegisteredElsewhere;
        var results = PyRevitAgentSetup.Run(probe.Context());

        Assert.Equal(SetupOutcome.SkippedOtherInstall, results[0].Outcome);
        Assert.False(string.IsNullOrWhiteSpace(results[0].Detail));
        Assert.DoesNotContain("claude", probe.Registered);
        Assert.DoesNotContain("claude", probe.SkillsFor);
    }

    /// <summary>--force replaces a registration that points at another pyrevit.exe.</summary>
    [Fact]
    public void RegisteredElsewhereIsReplacedWithForce() {
        var probe = new Probe { Force = true };
        probe.State["claude"] = RegistrationState.RegisteredElsewhere;
        var results = PyRevitAgentSetup.Run(probe.Context());

        Assert.Equal(SetupOutcome.Connected, results[0].Outcome);
        Assert.Contains("claude", probe.Registered);
    }

    /// <summary>An undetected client is skipped and never written to.</summary>
    [Fact]
    public void NotDetectedIsSkippedAndNeverRegistered() {
        var probe = new Probe();
        probe.Detected.Remove("cursor");
        var results = PyRevitAgentSetup.Run(probe.Context());

        Assert.Equal(SetupOutcome.SkippedNotFound, results[2].Outcome);
        Assert.DoesNotContain("cursor", probe.Registered);
    }

    /// <summary>A skills failure keeps the client connected and is reported in the detail.</summary>
    [Fact]
    public void SkillInstallFailureKeepsClientConnected() {
        var probe = new Probe();
        var context = probe.Context(new[] { "claude" });
        context.InstallSkills = _ => new InvalidOperationException("no skills");
        var results = PyRevitAgentSetup.Run(context);

        Assert.Equal(SetupOutcome.Connected, results[0].Outcome);
        Assert.False(results[0].SkillsInstalled);
        Assert.Contains("no skills", results[0].Detail);
    }

    /// <summary>A blocked client is skipped with the reason, never registered, and gets no progress line.</summary>
    [Fact]
    public void BlockedClientIsSkippedWithTheReason() {
        var probe = new Probe();
        probe.Blocked.Add("claude");
        var results = PyRevitAgentSetup.Run(probe.Context());

        Assert.Equal(SetupOutcome.SkippedBlocked, results[0].Outcome);
        Assert.Contains("non-elevated", results[0].Detail);
        Assert.DoesNotContain("claude", probe.Registered);
        Assert.DoesNotContain("start claude", probe.Events);
        Assert.Equal(SetupOutcome.Connected, results[1].Outcome);
    }

    /// <summary>Progress is announced right before each client's registration.</summary>
    [Fact]
    public void StartingIsAnnouncedBeforeEachRegistration() {
        var probe = new Probe();
        probe.Detected.Remove("codex");
        PyRevitAgentSetup.Run(probe.Context());

        Assert.Equal(new[] { "start claude", "register claude", "start cursor", "register cursor" }, probe.Events);
    }

    /// <summary>Skills written with warnings keep the client connected and carry the warning in the detail.</summary>
    [Fact]
    public void SkillWarningsAreReportedWithoutFailingTheClient() {
        var probe = new Probe();
        var context = probe.Context(new[] { "claude" });
        context.InstallSkills = _ => new SkillWarning("skills installed, but 1 warning(s): Skipped gamma");
        var result = PyRevitAgentSetup.Run(context).Single();

        Assert.Equal(SetupOutcome.Connected, result.Outcome);
        Assert.True(result.SkillsInstalled);
        Assert.Equal("connected, skills installed, but 1 warning(s): Skipped gamma", result.Detail);
    }
}
