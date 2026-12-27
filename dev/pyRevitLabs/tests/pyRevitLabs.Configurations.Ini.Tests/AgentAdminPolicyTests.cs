using pyRevitLabs.Common;

namespace pyRevitLabs.Configurations.Ini.Tests;

/// <summary>
/// Verifies which machine-config content counts as an administrator lock on the agent host.
/// </summary>
[Collection(ConfigurationDiagnosticsCollection.Name)]
[Trait("Environment", "HostFree")]
[Trait("Level", "Unit")]
public class AgentAdminPolicyTests : IDisposable {
    private readonly string tempRoot = Path.Combine(Path.GetTempPath(), "agentAdmin_" + Guid.NewGuid().ToString("N"));

    public AgentAdminPolicyTests() => Directory.CreateDirectory(tempRoot);

    public void Dispose() {
        AgentAdminPolicy.OverrideMachineConfigPath(null);
        AgentAdminPolicy.OverrideFileTrust(null);
        Directory.Delete(tempRoot, recursive: true);
    }

    private string WriteConfig(string content) {
        string path = Path.Combine(tempRoot, "pyRevit_config.ini");
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void Load_MissingFile_PinsNothing() {
        Assert.True(AgentAdminPolicy.Load(Path.Combine(tempRoot, "absent.ini")).IsEmpty);
    }

    [Fact]
    public void Load_AdminSection_ReturnsEveryPinnedKey() {
        var policy = AgentAdminPolicy.Load(WriteConfig(
            "[agent.admin]\r\nenabled = false\r\npolicy = readonly\r\nengine = cpython\r\nuser_skills = false\r\nreckless = false\r\n"
            + "session_start = auto\r\nrecording_start = user\r\nterminal = false\r\n"));

        Assert.Equal("false", policy.Terminal);
        Assert.Equal("auto", policy.SessionStart);
        Assert.Equal("user", policy.RecordingStart);
        Assert.Equal("false", policy.Enabled);
        Assert.Equal("readonly", policy.Policy);
        Assert.Equal("cpython", policy.Engine);
        Assert.Equal("false", policy.UserSkills);
        Assert.Equal("false", policy.Reckless);
    }

    [Fact]
    public void Load_PlainAgentSectionInMachineConfig_IsNotALock() {
        var policy = AgentAdminPolicy.Load(WriteConfig(
            "[agent]\r\nenabled = true\r\npolicy = auto\r\nengine = cpython\r\n"));

        Assert.True(policy.IsEmpty);
    }

    [Fact]
    public void Load_OnlySomeKeysPinned_LeavesTheRestNull() {
        var policy = AgentAdminPolicy.Load(WriteConfig("[agent.admin]\r\npolicy = ask\r\n"));

        Assert.Equal("ask", policy.Policy);
        Assert.Null(policy.Enabled);
        Assert.Null(policy.Engine);
        Assert.Null(policy.UserSkills);
        Assert.Null(policy.Reckless);
        Assert.Null(policy.SessionStart);
        Assert.Null(policy.RecordingStart);
    }

    [Fact]
    public void Current_PicksUpAChangeToTheFile() {
        string path = WriteConfig("[agent.admin]\r\nenabled = false\r\n");
        AgentAdminPolicy.OverrideMachineConfigPath(path);
        Assert.Equal("false", AgentAdminPolicy.Current.Enabled);

        File.WriteAllText(path, "[core]\r\nuserlocale = en_us\r\n");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));

        Assert.True(AgentAdminPolicy.Current.IsEmpty);
    }

    [Fact]
    public void SetPin_CreatesTheFileAndRoundTrips() {
        string path = Path.Combine(tempRoot, "pyRevit_config.ini");
        AgentAdminPolicy.OverrideMachineConfigPath(path);

        AgentAdminPolicy.SetPin(AgentAdminPolicy.EnabledKey, "false");
        AgentAdminPolicy.SetPin(AgentAdminPolicy.PolicyKey, "ask");

        Assert.Equal("false", AgentAdminPolicy.Current.Enabled);
        Assert.Equal("ask", AgentAdminPolicy.Current.Policy);
        Assert.Null(AgentAdminPolicy.Current.Engine);
    }

    [Fact]
    public void SetPin_KeepsOtherSectionsIntact() {
        string path = WriteConfig("[core]\r\nuserlocale = en_us\r\n\r\n[agent]\r\nenabled = true\r\n");
        AgentAdminPolicy.OverrideMachineConfigPath(path);

        AgentAdminPolicy.SetPin(AgentAdminPolicy.EngineKey, "cpython");

        string text = File.ReadAllText(path);
        Assert.Contains("userlocale", text);
        Assert.Contains("[agent]", text);
        Assert.Equal("cpython", AgentAdminPolicy.Current.Engine);
    }

    [Fact]
    public void ClearPin_RemovesOnlyThatKey() {
        AgentAdminPolicy.OverrideMachineConfigPath(WriteConfig("[agent.admin]\r\nenabled = false\r\npolicy = ask\r\n"));

        AgentAdminPolicy.ClearPin(AgentAdminPolicy.EnabledKey);

        Assert.Null(AgentAdminPolicy.Current.Enabled);
        Assert.Equal("ask", AgentAdminPolicy.Current.Policy);
    }

    [Fact]
    public void ClearAllPins_LeavesNothingPinned() {
        AgentAdminPolicy.OverrideMachineConfigPath(WriteConfig("[agent.admin]\r\nenabled = false\r\npolicy = ask\r\n"));

        AgentAdminPolicy.ClearAllPins();

        Assert.True(AgentAdminPolicy.Current.IsEmpty);
    }

    [Fact]
    public void ClearPin_WhenTheFileIsMissing_DoesNotCreateIt() {
        string path = Path.Combine(tempRoot, "pyRevit_config.ini");
        AgentAdminPolicy.OverrideMachineConfigPath(path);

        AgentAdminPolicy.ClearPin(AgentAdminPolicy.EnabledKey);
        AgentAdminPolicy.ClearAllPins();

        Assert.False(File.Exists(path));
    }

    [Fact]
    public void SetPin_OnAReadOnlyConfig_WritesAndRestoresTheAttribute() {
        string path = WriteConfig("[core]\r\nuserlocale = en_us\r\n");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        AgentAdminPolicy.OverrideMachineConfigPath(path);
        try {
            AgentAdminPolicy.SetPin(AgentAdminPolicy.EnabledKey, "false");

            Assert.Equal("false", AgentAdminPolicy.Current.Enabled);
            Assert.True((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0);
        }
        finally {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    [Fact]
    public void SetPin_UnknownKey_Throws() {
        AgentAdminPolicy.OverrideMachineConfigPath(Path.Combine(tempRoot, "pyRevit_config.ini"));

        Assert.Throws<ArgumentException>(() => AgentAdminPolicy.SetPin("tab_highlight", "false"));
    }

    [Fact]
    public void Load_AnUnreadableFile_FailsClosed() {
        string path = WriteConfig("[agent.admin]\r\nenabled = true\r\npolicy = auto\r\n");
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) {
            var policy = AgentAdminPolicy.Load(path);

            Assert.True(policy.ReadFailed);
            Assert.Equal("false", policy.Enabled);
            Assert.Equal("readonly", policy.Policy);
            Assert.Equal("false", policy.UserSkills);
            Assert.Equal("false", policy.Reckless);
            Assert.Equal("user", policy.SessionStart);
            Assert.Equal("user", policy.RecordingStart);
        }
    }

    [Fact]
    public void Current_DoesNotCacheAFailedRead() {
        string path = WriteConfig("[agent.admin]\r\nenabled = true\r\n");
        AgentAdminPolicy.OverrideMachineConfigPath(path);

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) {
            Assert.True(AgentAdminPolicy.Current.ReadFailed);
        }

        var recovered = AgentAdminPolicy.Current;
        Assert.False(recovered.ReadFailed);
        Assert.Equal("true", recovered.Enabled);
    }

    [Fact]
    public void SetPin_ReplacesTheFileAtomicallyAndLeavesNoTemporaryFile() {
        string path = WriteConfig("[core]\r\nuserlocale = en_us\r\n");
        AgentAdminPolicy.OverrideMachineConfigPath(path);

        AgentAdminPolicy.SetPin(AgentAdminPolicy.EnabledKey, "false");
        AgentAdminPolicy.ClearPin(AgentAdminPolicy.EnabledKey);

        Assert.Equal(new[] { path }, Directory.GetFiles(tempRoot));
    }

    [Fact]
    public void Current_ATruncatedFileWithTheSameTimestampIsNotCachedOverTheFinishedOne() {
        const string finished = "[agent.admin]\r\nenabled = false\r\n";
        string path = WriteConfig(finished);
        DateTime stamp = File.GetLastWriteTimeUtc(path);
        AgentAdminPolicy.OverrideMachineConfigPath(path);
        Assert.Equal("false", AgentAdminPolicy.Current.Enabled);

        File.WriteAllText(path, string.Empty);
        File.SetLastWriteTimeUtc(path, stamp);
        Assert.True(AgentAdminPolicy.Current.IsEmpty);

        File.WriteAllText(path, finished);
        File.SetLastWriteTimeUtc(path, stamp);
        Assert.Equal("false", AgentAdminPolicy.Current.Enabled);
    }

    [Fact]
    public void Load_ABlankPin_IsPresentRatherThanAbsent() {
        var policy = AgentAdminPolicy.Load(WriteConfig("[agent.admin]\r\nenabled =\r\npolicy = \"\"\r\n"));

        Assert.Equal(string.Empty, policy.Enabled);
        Assert.Equal(string.Empty, policy.Policy);
        Assert.Null(policy.Engine);
        Assert.False(policy.IsEmpty);
    }

    [Fact]
    public void Current_BlankPins_ReadAsTheStrictestValues() {
        AgentAdminPolicy.OverrideMachineConfigPath(WriteConfig(
            "[agent.admin]\r\nenabled =\r\npolicy =\r\nengine =\r\nuser_skills =\r\nreckless =\r\n"
            + "session_start =\r\nrecording_start =\r\n"));

        var policy = AgentAdminPolicy.Current;

        Assert.Equal("user", policy.SessionStart);
        Assert.Equal("user", policy.RecordingStart);
        Assert.Equal("false", policy.Enabled);
        Assert.Equal("readonly", policy.Policy);
        Assert.Equal("ironpython", policy.Engine);
        Assert.Equal("false", policy.UserSkills);
        Assert.Equal("false", policy.Reckless);
    }

    [Fact]
    public void Load_AQuotedPin_IsUnquoted() {
        var policy = AgentAdminPolicy.Load(WriteConfig("[agent.admin]\r\nenabled = \"true\"\r\npolicy = \" auto \"\r\n"));

        Assert.Equal("true", policy.Enabled);
        Assert.Equal("auto", policy.Policy);
    }

    [Fact]
    public void Current_PinsWithAnUnmatchedQuote_ReadAsTheStrictestValues() {
        AgentAdminPolicy.OverrideMachineConfigPath(WriteConfig(
            "[agent.admin]\r\nenabled = \"true\r\npolicy = auto\"\r\nengine = \"cpython\r\n"
            + "user_skills = true\"\r\nreckless = \"\r\nsession_start = \"auto\r\nrecording_start = auto\"\r\n"));

        var policy = AgentAdminPolicy.Current;

        Assert.Equal("user", policy.SessionStart);
        Assert.Equal("user", policy.RecordingStart);

        Assert.Equal("false", policy.Enabled);
        Assert.Equal("readonly", policy.Policy);
        Assert.Equal("ironpython", policy.Engine);
        Assert.Equal("false", policy.UserSkills);
        Assert.Equal("false", policy.Reckless);
    }

    [Fact]
    public void Current_ConflictingEnginePins_WarnAndNameTheFiles() {
        File.WriteAllText(Path.Combine(tempRoot, "acme-config.ini"), "[agent.admin]\r\nengine = cpython\r\n");
        File.WriteAllText(Path.Combine(tempRoot, "pyRevit_config.ini"), "[agent.admin]\r\nengine = ironpython\r\n");
        AgentAdminPolicy.OverrideMachineConfigDirectory(tempRoot);

        List<string> warnings = CaptureEngineWarnings(() => Assert.Equal("ironpython", AgentAdminPolicy.Current.Engine));

        string warning = Assert.Single(warnings);
        Assert.Contains("acme-config.ini: cpython", warning);
        Assert.Contains("pyRevit_config.ini: ironpython", warning);
    }

    [Fact]
    public void Current_AgreeingEnginePins_DoNotWarn() {
        File.WriteAllText(Path.Combine(tempRoot, "acme-config.ini"), "[agent.admin]\r\nengine = CPython\r\n");
        File.WriteAllText(Path.Combine(tempRoot, "pyRevit_config.ini"), "[agent.admin]\r\nengine = cpython\r\n");
        AgentAdminPolicy.OverrideMachineConfigDirectory(tempRoot);

        List<string> warnings = CaptureEngineWarnings(() => Assert.Equal("cpython", AgentAdminPolicy.Current.Engine));

        Assert.Empty(warnings);
    }

    /// <summary>
    /// Collects the engine-conflict warnings raised while <paramref name="action"/> runs. Other
    /// warnings are dropped: test classes outside this collection may report through the same
    /// static handler concurrently.
    /// </summary>
    private static List<string> CaptureEngineWarnings(Action action) => CaptureWarnings("agent engines", action);

    /// <summary>
    /// Collects the warnings containing <paramref name="marker"/> raised while <paramref name="action"/>
    /// runs; other warnings are dropped for the same reason as in <see cref="CaptureEngineWarnings"/>.
    /// </summary>
    private static List<string> CaptureWarnings(string marker, Action action) {
        var warnings = new List<string>();
        var gate = new object();
        Action<string>? previous = ConfigurationDiagnostics.Warn;
        ConfigurationDiagnostics.Warn = message => {
            if (!message.Contains(marker))
                return;
            lock (gate)
                warnings.Add(message);
        };
        try {
            action();
        }
        finally {
            ConfigurationDiagnostics.Warn = previous;
        }
        return warnings;
    }

    [Fact]
    public void Current_AnExtraConfigFileDoesNotHideTheRealOne() {
        File.WriteAllText(Path.Combine(tempRoot, "acme-config.ini"), "[agent.admin]\r\nenabled = false\r\n");
        File.WriteAllText(Path.Combine(tempRoot, "pyRevit_config.ini"), "[core]\r\nuserlocale = en_us\r\n");
        AgentAdminPolicy.OverrideMachineConfigDirectory(tempRoot);

        Assert.Equal("false", AgentAdminPolicy.Current.Enabled);
    }

    [Fact]
    public void Current_TheStrictestPinWinsAcrossFiles() {
        File.WriteAllText(
            Path.Combine(tempRoot, "a-config.ini"),
            "[agent.admin]\r\nenabled = false\r\npolicy = auto\r\nengine = cpython\r\nuser_skills = true\r\nreckless = true\r\n");
        File.WriteAllText(
            Path.Combine(tempRoot, "b-config.ini"),
            "[agent.admin]\r\nenabled = true\r\npolicy = ask\r\nengine = ironpython\r\nuser_skills = true\r\nreckless = false\r\n");
        AgentAdminPolicy.OverrideMachineConfigDirectory(tempRoot);

        var policy = AgentAdminPolicy.Current;

        Assert.Equal("false", policy.Enabled);
        Assert.Equal("ask", policy.Policy);
        Assert.Equal("ironpython", policy.Engine);
        Assert.Equal("true", policy.UserSkills);
        Assert.Equal("false", policy.Reckless);
    }

    [Fact]
    public void Current_AFileNotOwnedByAnAdministratorCanTightenButNotLoosen() {
        File.WriteAllText(Path.Combine(tempRoot, "pyRevit_config.ini"), "[agent.admin]\r\npolicy = ask\r\n");
        File.WriteAllText(
            Path.Combine(tempRoot, "pyrevit_x.ini"),
            "[agent.admin]\r\nenabled = true\r\nreckless = true\r\nuser_skills = false\r\nengine = cpython\r\n"
            + "policy = readonly\r\nsession_start = user\r\nrecording_start = auto\r\n");
        AgentAdminPolicy.OverrideMachineConfigDirectory(tempRoot);
        AgentAdminPolicy.OverrideFileTrust(path => !path.EndsWith("pyrevit_x.ini", StringComparison.OrdinalIgnoreCase));

        var policy = AgentAdminPolicy.Current;

        Assert.Null(policy.Enabled);
        Assert.Null(policy.Reckless);
        Assert.Null(policy.Engine);
        Assert.Null(policy.RecordingStart);
        Assert.Equal("false", policy.UserSkills);
        Assert.Equal("readonly", policy.Policy);
        Assert.Equal("user", policy.SessionStart);
    }

    [Theory]
    [InlineData("false", "false")]
    [InlineData("true", null)]
    public void Current_AFileNotOwnedByAnAdministratorCanOnlyTurnTheTerminalOff(string pinned, string? expected) {
        File.WriteAllText(Path.Combine(tempRoot, "pyrevit_x.ini"), $"[agent.admin]\r\nterminal = {pinned}\r\n");
        AgentAdminPolicy.OverrideMachineConfigDirectory(tempRoot);
        AgentAdminPolicy.OverrideFileTrust(_ => false);

        Assert.Equal(expected, AgentAdminPolicy.Current.Terminal);
    }

    [Fact]
    public void Current_AnUntrustedFileThatOnlyLoosensLeavesThePolicyAsTheTrustedFileSetsIt() {
        File.WriteAllText(Path.Combine(tempRoot, "pyRevit_config.ini"), "[agent.admin]\r\npolicy = ask\r\n");
        File.WriteAllText(Path.Combine(tempRoot, "pyrevit_x.ini"), "[agent.admin]\r\npolicy = auto\r\nenabled = true\r\n");
        AgentAdminPolicy.OverrideMachineConfigDirectory(tempRoot);
        AgentAdminPolicy.OverrideFileTrust(path => !path.EndsWith("pyrevit_x.ini", StringComparison.OrdinalIgnoreCase));

        var policy = AgentAdminPolicy.Current;

        Assert.Equal("ask", policy.Policy);
        Assert.Null(policy.Enabled);
    }

    [Fact]
    public void Current_IgnoredLooseningPinsAreReportedWithTheFileName() {
        File.WriteAllText(Path.Combine(tempRoot, "pyrevit_x.ini"), "[agent.admin]\r\nenabled = true\r\nreckless = false\r\n");
        AgentAdminPolicy.OverrideMachineConfigDirectory(tempRoot);
        AgentAdminPolicy.OverrideFileTrust(_ => false);

        List<string> warnings = CaptureWarnings("not owned by", () => Assert.Null(AgentAdminPolicy.Current.Enabled));

        string warning = Assert.Single(warnings);
        Assert.Contains("pyrevit_x.ini", warning);
        Assert.Contains("enabled", warning);
        Assert.DoesNotContain("reckless", warning);
    }

    /// <summary>
    /// Regression for #4468: a missing machine config folder pins nothing and neither reads an owner
    /// nor warns, so startup shows no "Could not read the owner" message.
    /// </summary>
    [Fact]
    [Trait("Purpose", "Regression")]
    public void Current_MissingMachineConfigFolder_PinsNothingWithoutJudgingAnOwner() {
        AgentAdminPolicy.OverrideMachineConfigDirectory(Path.Combine(tempRoot, "absent", "pyRevit"));
        var askedAbout = new List<string>();
        AgentAdminPolicy.OverrideFileTrust(path => {
            askedAbout.Add(path);
            return false;
        });

        List<string> warnings = CaptureWarnings("owner", () => Assert.True(AgentAdminPolicy.Current.IsEmpty));

        Assert.Empty(askedAbout);
        Assert.Empty(warnings);
    }

    /// <summary>
    /// Regression for #4468: a machine config file with no agent pins has nothing to loosen, so its
    /// owner is never read.
    /// </summary>
    [Fact]
    [Trait("Purpose", "Regression")]
    public void Current_ConfigFileWithoutPins_DoesNotJudgeItsOwner() {
        File.WriteAllText(Path.Combine(tempRoot, "pyRevit_config.ini"), "[core]\r\nuserlocale = en_us\r\n");
        AgentAdminPolicy.OverrideMachineConfigDirectory(tempRoot);
        var askedAbout = new List<string>();
        AgentAdminPolicy.OverrideFileTrust(path => {
            askedAbout.Add(path);
            return false;
        });

        Assert.True(AgentAdminPolicy.Current.IsEmpty);

        Assert.Empty(askedAbout);
    }

    [Fact]
    public void Current_AFileOwnedByAnAdministratorCanLoosen() {
        File.WriteAllText(Path.Combine(tempRoot, "pyrevit_x.ini"), "[agent.admin]\r\nenabled = true\r\nengine = cpython\r\n");
        AgentAdminPolicy.OverrideMachineConfigDirectory(tempRoot);
        AgentAdminPolicy.OverrideFileTrust(_ => true);

        var policy = AgentAdminPolicy.Current;

        Assert.Equal("true", policy.Enabled);
        Assert.Equal("cpython", policy.Engine);
    }

    [Theory]
    [InlineData("S-1-5-32-544", true)]
    [InlineData("S-1-5-18", true)]
    [InlineData("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464", true)]
    [InlineData("S-1-5-32-545", false)]
    [InlineData("S-1-5-11", false)]
    [InlineData("S-1-5-21-1004336348-1177238915-682003330-1001", false)]
    public void IsTrustedOwner_AcceptsOnlyAdministratorsSystemAndServices(string sid, bool trusted) {
        Assert.Equal(trusted, AgentAdminPolicy.IsTrustedOwner(new System.Security.Principal.SecurityIdentifier(sid)));
    }

    [Fact]
    public void IsTrustedOwner_AnUnknownOwnerIsNotTrusted() {
        Assert.False(AgentAdminPolicy.IsTrustedOwner(null));
    }

    [Fact]
    public void Current_StartPinsAreAutoOnlyWhenEveryFileSaysAuto() {
        File.WriteAllText(
            Path.Combine(tempRoot, "a-config.ini"),
            "[agent.admin]\r\nsession_start = auto\r\nrecording_start = AUTO\r\n");
        File.WriteAllText(
            Path.Combine(tempRoot, "b-config.ini"),
            "[agent.admin]\r\nsession_start = user\r\n");
        AgentAdminPolicy.OverrideMachineConfigDirectory(tempRoot);

        var policy = AgentAdminPolicy.Current;

        Assert.Equal("user", policy.SessionStart);
        Assert.Equal("auto", policy.RecordingStart);
    }

    [Fact]
    public void SetPin_StartKeys_RoundTrip() {
        string path = Path.Combine(tempRoot, "pyRevit_config.ini");
        AgentAdminPolicy.OverrideMachineConfigPath(path);

        AgentAdminPolicy.SetPin(AgentAdminPolicy.SessionStartKey, "auto");
        AgentAdminPolicy.SetPin(AgentAdminPolicy.RecordingStartKey, "user");

        var loaded = AgentAdminPolicy.Load(path);
        Assert.Equal("auto", loaded.SessionStart);
        Assert.Equal("user", loaded.RecordingStart);
        Assert.False(loaded.IsEmpty);
    }

    [Fact]
    public void Current_AnUnparseableExtraFile_FailsClosed() {
        File.WriteAllText(Path.Combine(tempRoot, "pyRevit_config.ini"), "[agent.admin]\r\nenabled = true\r\n");
        File.WriteAllText(Path.Combine(tempRoot, "junk-config.ini"), "this line is not ini\r\n");
        AgentAdminPolicy.OverrideMachineConfigDirectory(tempRoot);

        var policy = AgentAdminPolicy.Current;

        Assert.True(policy.ReadFailed);
        Assert.Equal("false", policy.Enabled);
    }

    [Fact]
    public void SetPin_RemovesTheSamePinFromOtherFiles() {
        File.WriteAllText(Path.Combine(tempRoot, "pyRevit_config.ini"), "[core]\r\nuserlocale = en_us\r\n");
        string other = Path.Combine(tempRoot, "acme-config.ini");
        File.WriteAllText(other, "[agent.admin]\r\nenabled = false\r\npolicy = ask\r\n");
        AgentAdminPolicy.OverrideMachineConfigDirectory(tempRoot);

        AgentAdminPolicy.SetPin(AgentAdminPolicy.EnabledKey, "true");

        var policy = AgentAdminPolicy.Current;
        Assert.Equal("true", policy.Enabled);
        Assert.Equal("ask", policy.Policy);
        Assert.DoesNotContain("enabled", File.ReadAllText(other));
    }

    [Fact]
    public void ClearAllPins_ClearsEveryFile() {
        File.WriteAllText(Path.Combine(tempRoot, "pyRevit_config.ini"), "[agent.admin]\r\nenabled = false\r\n");
        File.WriteAllText(Path.Combine(tempRoot, "acme-config.ini"), "[agent.admin]\r\npolicy = ask\r\n");
        AgentAdminPolicy.OverrideMachineConfigDirectory(tempRoot);

        AgentAdminPolicy.ClearAllPins();

        Assert.True(AgentAdminPolicy.Current.IsEmpty);
    }

    [Fact]
    public void SetPin_OnAnUnparseableConfig_AbortsAndLeavesTheFileAlone() {
        const string content = "[core]\r\nuserlocale = en_us\r\nthis line is not ini\r\n";
        string path = WriteConfig(content);
        AgentAdminPolicy.OverrideMachineConfigPath(path);

        Assert.Throws<InvalidDataException>(() => AgentAdminPolicy.SetPin(AgentAdminPolicy.EnabledKey, "false"));

        Assert.Equal(content, File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(tempRoot));
    }

    [Fact]
    public void ClearPin_OnAnUnparseableConfig_AbortsAndLeavesTheFileAlone() {
        const string content = "[agent.admin]\r\nenabled = false\r\nthis line is not ini\r\n";
        string path = WriteConfig(content);
        AgentAdminPolicy.OverrideMachineConfigPath(path);

        Assert.Throws<InvalidDataException>(() => AgentAdminPolicy.ClearPin(AgentAdminPolicy.EnabledKey));
        Assert.Throws<InvalidDataException>(() => AgentAdminPolicy.ClearAllPins());

        Assert.Equal(content, File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(tempRoot));
    }

    [Fact]
    public void ResolveMachineConfigPath_IgnoresTheProgramDataOverride() {
        string? previous = Environment.GetEnvironmentVariable(PyRevitLabsConsts.PyRevitProgramDataPathOverrideEnvVar);
        try {
            Environment.SetEnvironmentVariable(PyRevitLabsConsts.PyRevitProgramDataPathOverrideEnvVar, tempRoot);

            Assert.False(AgentAdminPolicy.ResolveMachineConfigPath().StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase));
        }
        finally {
            Environment.SetEnvironmentVariable(PyRevitLabsConsts.PyRevitProgramDataPathOverrideEnvVar, previous);
        }
    }

    private const string LooseningAndTighteningPins =
        "[core]\r\nuserlocale = en_us\r\n[agent.admin]\r\nenabled = true\r\nreckless = true\r\nengine = cpython\r\n"
        + "session_start = auto\r\nuser_skills = false\r\npolicy = ask\r\n";

    [Fact]
    public void SetPin_OnAFileNotOwnedByAnAdministrator_DropsItsLooseningPinsAndNamesThem() {
        string path = WriteConfig(LooseningAndTighteningPins);
        AgentAdminPolicy.OverrideMachineConfigPath(path);
        AgentAdminPolicy.OverrideFileTrust(_ => false);

        List<string> warnings = CaptureWarnings("Removed agent pins",
            () => AgentAdminPolicy.SetPin(AgentAdminPolicy.RecordingStartKey, "user"));

        var loaded = AgentAdminPolicy.Load(path);
        Assert.Null(loaded.Enabled);
        Assert.Null(loaded.Reckless);
        Assert.Null(loaded.Engine);
        Assert.Null(loaded.SessionStart);
        Assert.Equal("false", loaded.UserSkills);
        Assert.Equal("ask", loaded.Policy);
        Assert.Equal("user", loaded.RecordingStart);
        Assert.Contains("en_us", File.ReadAllText(path));
        string warning = Assert.Single(warnings);
        Assert.Contains("pyRevit_config.ini", warning);
        Assert.Contains("reckless", warning);
        Assert.DoesNotContain("user_skills", warning);
    }

    [Fact]
    public void SetPin_OnAFileNotOwnedByAnAdministrator_KeepsTheLooseningValueTheAdministratorSets() {
        string path = WriteConfig("[agent.admin]\r\nenabled = true\r\n");
        AgentAdminPolicy.OverrideMachineConfigPath(path);
        AgentAdminPolicy.OverrideFileTrust(_ => false);

        AgentAdminPolicy.SetPin(AgentAdminPolicy.EnabledKey, "true");

        Assert.Equal("true", AgentAdminPolicy.Load(path).Enabled);
    }

    [Fact]
    public void SetPin_JudgesTheTargetsOwnerBeforePreparingIt() {
        string path = WriteConfig("[agent.admin]\r\nreckless = true\r\n");
        AgentAdminPolicy.OverrideMachineConfigPath(path);
        bool ownedByAdministrators = false;
        AgentAdminPolicy.OverrideFileTrust(_ => ownedByAdministrators);

        AgentAdminPolicy.SetPin(AgentAdminPolicy.PolicyKey, "ask", prepareTarget: () => ownedByAdministrators = true);

        Assert.Null(AgentAdminPolicy.Load(path).Reckless);
        Assert.Equal("ask", AgentAdminPolicy.Load(path).Policy);
    }

    [Fact]
    public void SetPin_APrepareStepThatFailsWritesNothing() {
        string path = WriteConfig("[agent.admin]\r\nreckless = true\r\n");
        AgentAdminPolicy.OverrideMachineConfigPath(path);

        Assert.Throws<UnauthorizedAccessException>(() => AgentAdminPolicy.SetPin(
            AgentAdminPolicy.PolicyKey, "ask", prepareTarget: () => throw new UnauthorizedAccessException()));

        Assert.Equal("[agent.admin]\r\nreckless = true\r\n", File.ReadAllText(path));
    }

    [Fact]
    public void SetPin_OnAFileOwnedByAnAdministrator_KeepsItsLooseningPins() {
        string path = WriteConfig(LooseningAndTighteningPins);
        AgentAdminPolicy.OverrideMachineConfigPath(path);
        AgentAdminPolicy.OverrideFileTrust(_ => true);

        AgentAdminPolicy.SetPin(AgentAdminPolicy.RecordingStartKey, "user");

        var loaded = AgentAdminPolicy.Load(path);
        Assert.Equal("true", loaded.Enabled);
        Assert.Equal("true", loaded.Reckless);
        Assert.Equal("cpython", loaded.Engine);
    }

    [Fact]
    public void SetPin_EditingAnotherFileNotOwnedByAnAdministrator_DropsItsLooseningPins() {
        File.WriteAllText(Path.Combine(tempRoot, "pyRevit_config.ini"), "[core]\r\nuserlocale = en_us\r\n");
        string other = Path.Combine(tempRoot, "acme-config.ini");
        File.WriteAllText(other, "[agent.admin]\r\nenabled = false\r\nreckless = true\r\npolicy = readonly\r\n");
        AgentAdminPolicy.OverrideMachineConfigDirectory(tempRoot);
        AgentAdminPolicy.OverrideFileTrust(path => !path.EndsWith("acme-config.ini", StringComparison.OrdinalIgnoreCase));

        AgentAdminPolicy.SetPin(AgentAdminPolicy.EnabledKey, "true");

        var loaded = AgentAdminPolicy.Load(other);
        Assert.Null(loaded.Enabled);
        Assert.Null(loaded.Reckless);
        Assert.Equal("readonly", loaded.Policy);
    }

    [Fact]
    public void ClearPin_OnAFileNotOwnedByAnAdministrator_DropsItsLooseningPins() {
        string path = WriteConfig("[agent.admin]\r\nenabled = false\r\nreckless = true\r\n");
        AgentAdminPolicy.OverrideMachineConfigPath(path);
        AgentAdminPolicy.OverrideFileTrust(_ => false);

        AgentAdminPolicy.ClearPin(AgentAdminPolicy.EnabledKey);

        var loaded = AgentAdminPolicy.Load(path);
        Assert.Null(loaded.Enabled);
        Assert.Null(loaded.Reckless);
    }

    [Fact]
    public void SeedKeepingPins_IntoAFileNotOwnedByAnAdministrator_KeepsOnlyItsTighteningPins() {
        string source = Path.Combine(tempRoot, "user.ini");
        File.WriteAllText(source, "[core]\r\nuserlocale = de_de\r\n");
        string target = WriteConfig(LooseningAndTighteningPins);
        AgentAdminPolicy.OverrideFileTrust(_ => false);

        AgentAdminPolicy.SeedKeepingPins(source, target);

        var loaded = AgentAdminPolicy.Load(target);
        Assert.Null(loaded.Enabled);
        Assert.Null(loaded.Reckless);
        Assert.Null(loaded.Engine);
        Assert.Null(loaded.SessionStart);
        Assert.Equal("false", loaded.UserSkills);
        Assert.Equal("ask", loaded.Policy);
        Assert.Contains("de_de", File.ReadAllText(target));
    }

    [Theory]
    [InlineData("[agent.admin]\r\nenabled = false\r\n")]
    [InlineData("[core]\r\nuserlocale = en_us\r\n")]
    public void SeedKeepingPins_FromAnUnparseableSource_ThrowsAndLeavesTheTargetAlone(string targetContent) {
        string source = Path.Combine(tempRoot, "user.ini");
        File.WriteAllText(source, "[core]\r\nthis line is not ini\r\n");
        string target = WriteConfig(targetContent);

        var error = Assert.Throws<InvalidDataException>(() => AgentAdminPolicy.SeedKeepingPins(source, target));

        Assert.Contains("user.ini", error.Message);
        Assert.Equal(targetContent, File.ReadAllText(target));
        Assert.Equal(2, Directory.GetFiles(tempRoot).Length);
    }
}
