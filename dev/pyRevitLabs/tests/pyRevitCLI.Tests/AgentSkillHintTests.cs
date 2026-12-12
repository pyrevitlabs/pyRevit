using pyRevitCLI;

namespace pyRevitCLI.Tests;

[Trait("Environment", "HostFree")]
[Trait("Level", "Unit")]
public class AgentSkillHintTests : SkillInstallFixture {
    private const string InstallCommand = "run `pyrevit agent skills install`";

    private static List<AgentSkill> OneSkill() =>
        new List<AgentSkill> { new AgentSkill { Name = "drawings", Description = "Sheets.", Source = PyRevitAgentSkills.ShippedSource, Hash = "a" } };

    [Fact]
    public void InstructionsSuggestTheInstallCommandOnlyWhenAsked() {
        var with = PyRevitAgentSkills.Instructions(OneSkill(), suggestInstall: true);
        var without = PyRevitAgentSkills.Instructions(OneSkill(), suggestInstall: false);

        Assert.Contains("Skills are also available as files: " + InstallCommand + ".", with);
        Assert.DoesNotContain("pyrevit agent skills install", without);
        Assert.DoesNotContain("{install_hint}", with);
        Assert.DoesNotContain("{install_hint}", without);
    }

    [Fact]
    public void TheHintComesAfterTheSelfContainedStartOfTheInstructions() {
        Assert.True(File.Exists(Path.Combine(PyRevitAgentSkills.ShippedSkillsDir ?? string.Empty, "INSTRUCTIONS.md")));
        var with = PyRevitAgentSkills.Instructions(OneSkill(), suggestInstall: true);

        Assert.True(with.IndexOf("get_context", StringComparison.Ordinal) < 512);
        Assert.True(with.IndexOf("Skills are also available as files", StringComparison.Ordinal) > 512);
        Assert.True(with.IndexOf("Skills are also available as files", StringComparison.Ordinal) < with.IndexOf("- drawings", StringComparison.Ordinal));
    }

    [Fact]
    public void NoInstalledCopyMeansTheHintIsShown() {
        Assert.False(PyRevitAgentSkills.HasInstalledCopy(project, home, shipped));
    }

    [Fact]
    public void AProjectInstallHidesTheHint() {
        Install();

        Assert.True(PyRevitAgentSkills.HasInstalledCopy(project, home, shipped));
    }

    [Fact]
    public void AUserInstallHidesTheHint() {
        Install(scope: "user");

        Assert.True(PyRevitAgentSkills.HasInstalledCopy(project, home, shipped));
    }

    [Fact]
    public void AStaleCopyStillCountsAsInstalled() {
        Install();
        File.WriteAllText(Path.Combine(shipped, "alpha", "extra.md"), "extra v2");

        Assert.True(PyRevitAgentSkills.HasInstalledCopy(project, home, shipped));
    }

    [Fact]
    public void AForeignFolderIsNotAnInstalledCopy() {
        MakeForeign("alpha");

        Assert.False(PyRevitAgentSkills.HasInstalledCopy(project, home, shipped));
    }

    [Fact]
    public void AMissingShippedFolderShowsNoHint() {
        Assert.True(PyRevitAgentSkills.HasInstalledCopy(project, home, null));
    }

    [Fact]
    public void NothingInstalledGivesNoUpgradeHint() {
        Assert.Empty(PyRevitCLIAgentCmds.StaleSkillsWarnings(shipped, project, home));
    }

    [Fact]
    public void CurrentCopiesGiveNoUpgradeHint() {
        Install();

        Assert.Empty(PyRevitCLIAgentCmds.StaleSkillsWarnings(shipped, project, home));
    }

    [Fact]
    public void StaleProjectCopiesGiveTheRefreshCommand() {
        Install();
        File.WriteAllText(Path.Combine(shipped, "alpha", "extra.md"), "extra v2");

        var hints = PyRevitCLIAgentCmds.StaleSkillsWarnings(shipped, project, home);

        var hint = Assert.Single(hints);
        Assert.Contains("stale", hint);
        Assert.Contains("pyrevit agent skills install --scope=project", hint);
    }

    [Fact]
    public void StaleUserCopiesGiveTheUserRefreshCommand() {
        Install(scope: "user");
        File.WriteAllText(Path.Combine(shipped, "alpha", "extra.md"), "extra v2");

        var hint = Assert.Single(PyRevitCLIAgentCmds.StaleSkillsWarnings(shipped, project, home));
        Assert.Contains("pyrevit agent skills install --scope=user", hint);
    }

    [Fact]
    public void AMissingShippedFolderGivesNoUpgradeHint() {
        Assert.Empty(PyRevitCLIAgentCmds.StaleSkillsWarnings(Path.Combine(temp, "nowhere"), project, home));
    }

    [Fact]
    public void AnUnreadableProjectFolderDoesNotHideTheUserScopeWarning() {
        Install(scope: "user");
        File.WriteAllText(Path.Combine(shipped, "alpha", "extra.md"), "extra v2");

        var warning = Assert.Single(PyRevitCLIAgentCmds.StaleSkillsWarnings(shipped, Path.Combine(temp, "nowhere"), home));
        Assert.Contains("--scope=user", warning);
    }

    [Fact]
    public void AnUnreadableScopeShowsNoInstallHint() {
        Assert.True(PyRevitAgentSkills.HasInstalledCopy(Path.Combine(temp, "nowhere"), home, shipped));
    }

    [LinkFact]
    public void ALinkedSkillsFolderShowsNoInstallHint() {
        var elsewhere = Directory.CreateDirectory(Path.Combine(temp, "elsewhere")).FullName;
        Directory.CreateDirectory(Path.Combine(project, ".agents"));
        MakeJunction(Skills(project, ".agents", "skills"), elsewhere);

        Assert.True(PyRevitAgentSkills.HasInstalledCopy(project, home, shipped));
    }

    [Fact]
    public void ScopeStatusesReportEachScopeSeparately() {
        var statuses = PyRevitAgentSkills.ScopeStatuses(Path.Combine(temp, "nowhere"), home, shipped);

        Assert.Null(statuses.Single(status => status.Scope == "project").Report);
        Assert.NotNull(statuses.Single(status => status.Scope == "user").Report);
    }
}
