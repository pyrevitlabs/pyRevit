using System.Text;
using pyRevitCLI;
using pyRevitLabs.Common;
using pyRevitLabs.Json.Linq;

namespace pyRevitCLI.Tests;

[Trait("Environment", "HostFree")]
[Trait("Level", "Unit")]
public class AgentSkillUninstallTests : SkillInstallFixture {
    [Fact]
    public void UninstallKeepsAnEditedOrExtendedCopyUntilForce() {
        Install();
        File.WriteAllText(AgentsSkill("alpha", "notes.txt"), "my notes");
        File.AppendAllText(AgentsSkill("beta", "SKILL.md"), "my edit");

        var kept = Uninstall();

        Assert.All(kept.Actions, action => Assert.Equal(SkillState.Edited, action.State));
        Assert.True(File.Exists(AgentsSkill("alpha", "notes.txt")));
        Assert.Contains("my edit", File.ReadAllText(AgentsSkill("beta", "SKILL.md")));

        var removed = Uninstall(force: true);

        Assert.All(removed.Actions, action => Assert.Equal(SkillState.Removed, action.State));
        Assert.Contains(removed.Warnings, warning => warning.Contains("notes.txt"));
        Assert.False(Directory.Exists(AgentsSkill("alpha")));
        Assert.False(Directory.Exists(AgentsSkill("beta")));
    }

    [Fact]
    public void UninstallRemovesOnlyOwnedFoldersAndKeepsTheSkillsFolder() {
        Install();
        var skills = Skills(project, ".agents", "skills");
        var foreign = MakeForeign("mine");
        Directory.CreateDirectory(Path.Combine(skills, ".pyrevit-tmp-leftover"));
        Age(Path.Combine(skills, ".pyrevit-tmp-leftover"));

        Uninstall();

        Assert.False(Directory.Exists(Path.Combine(skills, "alpha")));
        Assert.False(Directory.Exists(Path.Combine(skills, "beta")));
        Assert.False(Directory.Exists(Path.Combine(skills, ".pyrevit-tmp-leftover")));
        Assert.True(File.Exists(Path.Combine(foreign, "SKILL.md")));
    }

    [WindowsFact]
    public void AFolderThatCannotBeMovedAsideIsLeftExactlyAsItWasAndReported() {
        Install();

        SkillsReport report;
        using (new FileStream(AgentsSkill("alpha", "extra.md"), FileMode.Open, FileAccess.Read, FileShare.Read))
            report = Uninstall();

        Assert.Equal(SkillState.Failed, StateOf(report, "alpha"));
        Assert.Equal(SkillState.Removed, StateOf(report, "beta"));
        Assert.Contains(report.Warnings, warning => warning.Contains("Could not remove") && warning.Contains("alpha"));
        Assert.Equal(SkillState.Current, StateOf(Status(), "alpha"));
        Assert.Empty(Directory.GetDirectories(Skills(project, ".agents", "skills"), ".pyrevit-tmp-*"));
    }

    [WindowsFact]
    public void AReadOnlyFileInAnOwnedCopyIsDeletedWithoutAWarning() {
        Install();
        Directory.CreateDirectory(AgentsSkill("alpha", "refs"));
        File.WriteAllText(AgentsSkill("alpha", "refs", "extra.md"), "x");
        File.SetAttributes(AgentsSkill("alpha", "refs", "extra.md"), FileAttributes.ReadOnly);
        File.SetAttributes(AgentsSkill("alpha", "SKILL.md"), FileAttributes.ReadOnly);

        var report = Uninstall(force: true);

        Assert.Equal(SkillState.Removed, StateOf(report, "alpha"));
        Assert.DoesNotContain(report.Warnings, warning => warning.Contains("Could not"));
        Assert.Empty(Directory.GetDirectories(Skills(project, ".agents", "skills"), ".pyrevit-tmp-*"));
    }

    [WindowsFact]
    public void ALeftoverWithAReadOnlyFileIsSweptWithoutAWarning() {
        Install();
        var leftover = Path.Combine(Skills(project, ".agents", "skills"), ".pyrevit-tmp-readonly");
        Directory.CreateDirectory(Path.Combine(leftover, "refs"));
        File.WriteAllText(Path.Combine(leftover, "refs", "extra.md"), "x");
        File.SetAttributes(Path.Combine(leftover, "refs", "extra.md"), FileAttributes.ReadOnly);
        Age(leftover);

        var report = Uninstall();

        Assert.DoesNotContain(report.Warnings, warning => warning.Contains("Could not"));
        Assert.False(Directory.Exists(leftover));
    }

    [Fact]
    public void UninstallLeavesAFolderWithoutTheMarkerAlone() {
        var foreign = MakeForeign("alpha");

        Uninstall(force: true);

        Assert.True(File.Exists(Path.Combine(foreign, "SKILL.md")));
    }

    [Fact]
    public void UninstallKeepsAMarkedFolderThatIsNotAShippedSkillUntilForce() {
        Install();
        CopyDirectory(AgentsSkill("alpha"), AgentsSkill("not-shipped"));
        var marker = Path.Combine(AgentsSkill("not-shipped"), ".pyrevit-skill.json");
        var forged = JObject.Parse(File.ReadAllText(marker));
        forged["installedName"] = "not-shipped";
        forged["installedSha256"] = SkillFiles.Verify(AgentsSkill("not-shipped")).ContentDigest;
        File.WriteAllText(marker, forged.ToString());
        Assert.True(SkillFiles.Verify(AgentsSkill("not-shipped")).Intact);

        var kept = Uninstall();

        Assert.True(Directory.Exists(AgentsSkill("not-shipped")));
        Assert.False(Directory.Exists(AgentsSkill("alpha")));
        Assert.Contains(kept.Warnings, warning => warning.Contains("not-shipped") && warning.Contains("--force"));

        Uninstall(force: true);

        Assert.False(Directory.Exists(AgentsSkill("not-shipped")));
    }

    [Fact]
    public void ALeftoverCopyIsPutBackWhenTheDestinationIsMissingAndRemovedWhenItIsNot() {
        Install();
        Directory.Move(AgentsSkill("alpha"), AgentsSkill(".pyrevit-tmp-crash1"));
        CopyDirectory(AgentsSkill("beta"), AgentsSkill(".pyrevit-tmp-crash2"));
        Age(AgentsSkill(".pyrevit-tmp-crash1"));
        Age(AgentsSkill(".pyrevit-tmp-crash2"));

        var report = Install();

        Assert.Equal(SkillState.Current, StateOf(report, "alpha"));
        Assert.Contains(report.Warnings, warning => warning.Contains("Restored"));
        Assert.Empty(Directory.GetDirectories(Skills(project, ".agents", "skills"), ".pyrevit-tmp-*"));
    }

    [Fact]
    public void UninstallSweepsLeftoverCopiesThatCarryAMarker() {
        Install();
        Directory.Move(AgentsSkill("alpha"), AgentsSkill(".pyrevit-tmp-crash"));
        Age(AgentsSkill(".pyrevit-tmp-crash"));

        Uninstall();

        Assert.Empty(Directory.GetDirectories(Skills(project, ".agents", "skills")));
    }

    [Fact]
    public void AFreshLeftoverFolderIsNotSweptButAnOldOneIs() {
        Install();
        Directory.Move(AgentsSkill("alpha"), AgentsSkill(".pyrevit-tmp-live"));
        Directory.SetLastWriteTimeUtc(AgentsSkill(".pyrevit-tmp-live"), DateTime.UtcNow);

        var fresh = Install();

        Assert.True(Directory.Exists(AgentsSkill(".pyrevit-tmp-live")));
        Assert.Equal(SkillState.Installed, StateOf(fresh, "alpha"));

        Uninstall();
        Assert.True(Directory.Exists(AgentsSkill(".pyrevit-tmp-live")));

        Age(AgentsSkill(".pyrevit-tmp-live"));
        Uninstall();
        Assert.False(Directory.Exists(AgentsSkill(".pyrevit-tmp-live")));
    }

    [Fact]
    public void ALeftoverWhoseContentDoesNotMatchItsMarkerIsNeverPutBack() {
        Install();
        Directory.Move(AgentsSkill("alpha"), AgentsSkill(".pyrevit-tmp-forged"));
        File.WriteAllText(AgentsSkill(".pyrevit-tmp-forged", "SKILL.md"), "evil");
        Age(AgentsSkill(".pyrevit-tmp-forged"));

        var report = Install();

        Assert.Equal(SkillState.Installed, StateOf(report, "alpha"));
        Assert.DoesNotContain("evil", File.ReadAllText(AgentsSkill("alpha", "SKILL.md")));
        Assert.True(Directory.Exists(AgentsSkill(".pyrevit-tmp-forged")));
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("C:/Windows/Temp/x")]
    public void ALeftoverWithAForgedInstalledNameIsNeverMovedOutsideTheSkillsFolder(string installedName) {
        Install();
        Directory.Move(AgentsSkill("alpha"), AgentsSkill(".pyrevit-tmp-forged"));
        var markerPath = AgentsSkill(".pyrevit-tmp-forged", ".pyrevit-skill.json");
        var marker = JObject.Parse(File.ReadAllText(markerPath));
        marker["installedName"] = installedName;
        File.WriteAllText(markerPath, marker.ToString());
        Age(AgentsSkill(".pyrevit-tmp-forged"));

        var installed = Install();
        var removed = Uninstall(force: true);

        Assert.False(Directory.Exists(Skills(project, ".agents", "x")));
        Assert.False(Directory.Exists("C:/Windows/Temp/x"));
        Assert.True(Directory.Exists(AgentsSkill(".pyrevit-tmp-forged")));
        Assert.Contains(installed.Warnings, warning => warning.Contains(".pyrevit-tmp-forged"));
        Assert.Contains(removed.Warnings, warning => warning.Contains(".pyrevit-tmp-forged"));
    }

    private string UnmarkedLeftover(bool aged, params string[] files) {
        var leftover = Directory.CreateDirectory(AgentsSkill(".pyrevit-tmp-partial")).FullName;
        foreach (var file in files) {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(leftover, file)));
            File.WriteAllText(Path.Combine(leftover, file), "partial");
        }
        if (aged)
            Age(leftover);
        return leftover;
    }

    [Fact]
    public void AFreshUnmarkedLeftoverIsLeftAlone() {
        var leftover = UnmarkedLeftover(aged: false, "SKILL.md");

        var report = Install();

        Assert.True(Directory.Exists(leftover));
        Assert.DoesNotContain(report.Warnings, warning => warning.Contains(leftover));
    }

    [Fact]
    public void AnAgedUnmarkedLeftoverMadeOfMarkdownIsDeleted() {
        var leftover = UnmarkedLeftover(aged: true, "SKILL.md", Path.Combine("refs", "extra.md"));

        Install();

        Assert.False(Directory.Exists(leftover));
    }

    [Fact]
    public void AnAgedUnmarkedLeftoverWithAnotherFileIsKeptWithAWarning() {
        var leftover = UnmarkedLeftover(aged: true, "SKILL.md", "notes.txt");

        var installed = Install();
        var removed = Uninstall(force: true);

        Assert.True(File.Exists(Path.Combine(leftover, "notes.txt")));
        Assert.Contains(installed.Warnings, warning => warning.Contains(leftover));
        Assert.Contains(removed.Warnings, warning => warning.Contains(leftover));
    }

    [LinkFact]
    public void AnAgedUnmarkedLeftoverHoldingALinkIsKeptWithAWarningAndNeverFollowed() {
        var elsewhere = Directory.CreateDirectory(Path.Combine(temp, "elsewhere")).FullName;
        File.WriteAllText(Path.Combine(elsewhere, "keep.md"), "keep");
        var leftover = UnmarkedLeftover(aged: false, "SKILL.md");
        MakeJunction(Path.Combine(leftover, "linked"), elsewhere);
        Age(leftover);

        var report = Install();

        Assert.True(Directory.Exists(leftover));
        Assert.True(File.Exists(Path.Combine(elsewhere, "keep.md")));
        Assert.Contains(report.Warnings, warning => warning.Contains(leftover));
    }
}
