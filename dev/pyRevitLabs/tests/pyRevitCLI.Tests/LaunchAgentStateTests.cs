using pyRevitLabs.Common;
using pyRevitLabs.PyRevit;

namespace pyRevitCLI.Tests;

/// <summary>
///     Verifies that <c>pyrevit launch --isolated</c> can tell from a session's seeded config whether the agent host will start (#4137).
/// </summary>
[Trait("Environment", "HostFree")]
[Trait("Level", "Integration")]
public class LaunchAgentStateTests : IDisposable {
    private readonly string directory = Path.Combine(Path.GetTempPath(), "pyRevit-launch-agent-tests-" + Guid.NewGuid());
    private readonly string configFile;

    /// <summary>
    ///     Initializes a new instance of the <see cref="LaunchAgentStateTests"/> class with an empty directory for config files.
    /// </summary>
    public LaunchAgentStateTests() {
        Directory.CreateDirectory(directory);
        configFile = Path.Combine(directory, "pyRevit_config.ini");
    }

    /// <inheritdoc />
    public void Dispose() {
        Directory.Delete(directory, true);
    }

    /// <summary>
    ///     Verifies that <c>launch --filelogging</c> turns file logging on in the session's config and keeps its other settings (#4548).
    /// </summary>
    [Fact]
    public void FileLoggingIsTurnedOnInTheSessionConfig() {
        File.WriteAllText(configFile, "[agent]\nenabled = true\n");

        PyRevitLauncher.EnableFileLogging(configFile, configFile);

        var written = File.ReadAllText(configFile);
        Assert.Contains("filelogging = true", written);
        Assert.True(PyRevitLauncher.ReadAgentEnabled(configFile));
    }

    /// <summary>
    ///     Verifies that file logging is refused when a machine config takes the place of the session's own (#4548).
    /// </summary>
    [Fact]
    public void FileLoggingIsRefusedWhenTheSessionLoadsAnotherConfig() {
        var machineConfig = Path.Combine(directory, "machine.ini");

        var error = Assert.Throws<PyRevitException>(() => PyRevitLauncher.EnableFileLogging(configFile, machineConfig));

        Assert.Contains(machineConfig, error.Message);
        Assert.False(File.Exists(configFile));
    }

    /// <summary>
    ///     Verifies that a session seeded from the machine config gets no plaintext credential and no agent pin (#4548).
    /// </summary>
    [Fact]
    public void ASeededCopyOfTheMachineConfigDropsCredentialsAndPins() {
        var machineConfig = Path.Combine(directory, "machine.ini");
        File.WriteAllText(machineConfig, "[agent.admin]\nreckless = true\n[Tools.extension]\ndisabled = false\npassword = \"secret\"\n");

        PyRevitLauncher.SeedSessionConfig(machineConfig, machineConfig, configFile);

        var seeded = File.ReadAllText(configFile);
        Assert.DoesNotContain("secret", seeded);
        Assert.DoesNotContain("agent.admin", seeded);
        Assert.Contains("Tools.extension", seeded);
    }

    /// <summary>
    ///     Verifies that a machine config that can not be copied stops the launch instead of seeding part of it (#4548).
    /// </summary>
    [Fact]
    public void AMachineConfigThatCanNotBeCopiedStopsTheLaunch() {
        var machineConfig = Path.Combine(directory, "missing.ini");

        Assert.Throws<PyRevitException>(() => PyRevitLauncher.SeedSessionConfig(machineConfig, machineConfig, configFile));
    }

    /// <summary>
    ///     Verifies that a launch which shares the user's config does not take <c>--filelogging</c> (#4548).
    /// </summary>
    [Fact]
    public void FileLoggingNeedsAnIsolatedSession() {
        var error = Assert.Throws<PyRevitException>(() => PyRevitLauncher.Prepare(null, default, 2026, isolated: false, fileLogging: true));

        Assert.Contains("--isolated", error.Message);
    }

    /// <summary>
    ///     Verifies that a config with the agent switched on reports it as enabled.
    /// </summary>
    [Fact]
    public void AConfigWithTheAgentEnabledIsReportedAsEnabled() {
        File.WriteAllText(configFile, "[agent]\nenabled = true\n");

        Assert.True(PyRevitLauncher.ReadAgentEnabled(configFile));
    }

    /// <summary>
    ///     Verifies that a config with the agent switched off reports it as disabled.
    /// </summary>
    [Fact]
    public void AConfigWithTheAgentDisabledIsReportedAsDisabled() {
        File.WriteAllText(configFile, "[agent]\nenabled = false\n");

        Assert.False(PyRevitLauncher.ReadAgentEnabled(configFile));
    }

    /// <summary>
    ///     Verifies that a config with no agent section, such as one that only sets user extensions, reports the agent as disabled.
    /// </summary>
    [Fact]
    public void AConfigWithoutAnAgentSectionIsReportedAsDisabled() {
        File.WriteAllText(configFile, "[core]\nuserextensions = []\n");

        Assert.False(PyRevitLauncher.ReadAgentEnabled(configFile));
    }

    /// <summary>
    ///     Verifies that a read-only machine config takes precedence over the seeded copy, so its agent setting is the one reported.
    /// </summary>
    [Fact]
    public void AReadOnlyMachineConfigIsReadInsteadOfTheSeededCopy() {
        var machineConfig = Path.Combine(directory, "machine_config.ini");
        File.WriteAllText(configFile, "[agent]\nenabled = false\n");
        File.WriteAllText(machineConfig, "[agent]\nenabled = true\n");
        File.SetAttributes(machineConfig, FileAttributes.ReadOnly);
        try {
            var resolved = PyRevitLauncher.ResolveSessionConfig(configFile, machineConfig, isAllUsers: false, isElevated: false);

            Assert.Equal(machineConfig, resolved);
            Assert.True(PyRevitLauncher.ReadAgentEnabled(resolved));
        }
        finally {
            File.SetAttributes(machineConfig, FileAttributes.Normal);
        }
    }

    /// <summary>
    ///     Verifies that a writable machine config does not replace an existing seeded copy.
    /// </summary>
    [Fact]
    public void AWritableMachineConfigDoesNotReplaceTheSeededCopy() {
        var machineConfig = Path.Combine(directory, "machine_config.ini");
        File.WriteAllText(configFile, "[agent]\nenabled = false\n");
        File.WriteAllText(machineConfig, "[agent]\nenabled = true\n");

        Assert.Equal(configFile, PyRevitLauncher.ResolveSessionConfig(configFile, machineConfig, isAllUsers: false, isElevated: false));
    }

    /// <summary>
    ///     Verifies that a session with no seeded copy loads the machine config, which is then seeded from it.
    /// </summary>
    [Fact]
    public void AMachineConfigIsReadWhenNothingWasSeeded() {
        var machineConfig = Path.Combine(directory, "machine_config.ini");
        File.WriteAllText(machineConfig, "[agent]\nenabled = true\n");

        Assert.Equal(machineConfig, PyRevitLauncher.ResolveSessionConfig(configFile, machineConfig, isAllUsers: false, isElevated: false));
    }

    /// <summary>
    ///     Verifies that the seeded copy is read when there is no machine config.
    /// </summary>
    [Fact]
    public void TheSeededCopyIsReadWhenThereIsNoMachineConfig() {
        File.WriteAllText(configFile, "[agent]\nenabled = true\n");

        Assert.Equal(configFile, PyRevitLauncher.ResolveSessionConfig(configFile, Path.Combine(directory, "missing.ini"), isAllUsers: false, isElevated: false));
    }

    /// <summary>
    ///     Verifies that a session seeded with no config at all reports the agent as disabled.
    /// </summary>
    [Fact]
    public void AMissingConfigIsReportedAsDisabled() {
        Assert.False(PyRevitLauncher.ReadAgentEnabled(configFile));
    }
}
