using pyRevitCLI;

namespace pyRevitCLI.Tests;

[Trait("Environment", "HostFree")]
[Trait("Level", "Unit")]
public class AgentSkillHintTests : SkillInstallFixture {
    private static List<AgentSkill> OneSkill() =>
        new List<AgentSkill> { new AgentSkill { Name = "drawings", Description = "Sheets.", Source = PyRevitAgentSkills.ShippedSource, Hash = "a" } };

    [Fact]
    public void TheRenderedInstructionsKeepTheLineEndingsOfTheTemplate() {
        var skills = OneSkill();

        var crlf = PyRevitAgentSkills.Render("Intro.\r\n\r\n{install_hint}Skills:\r\n{skills}\r\n", skills, suggestInstall: true);
        var lf = PyRevitAgentSkills.Render("Intro.\n\n{install_hint}Skills:\n{skills}\n", skills, suggestInstall: true);

        Assert.DoesNotContain("\n", crlf.Replace("\r\n", string.Empty));
        Assert.DoesNotContain("\r", lf);
    }

    [Fact]
    public void InstructionsSuggestTheInstallCommandOnlyWhenAsked() {
        var with = PyRevitAgentSkills.Instructions(OneSkill(), suggestInstall: true);
        var without = PyRevitAgentSkills.Instructions(OneSkill(), suggestInstall: false);

        Assert.Contains("Skills are also available as files: run `pyrevit agent skills install`.", with);
        Assert.DoesNotContain("pyrevit agent skills install", without);
        Assert.DoesNotContain("{install_hint}", with + without);
    }

    [Fact]
    public void AnInstallHidesTheHintEvenWhenStale() {
        Install(scope: "user");
        File.WriteAllText(Path.Combine(shipped, "alpha", "extra.md"), "extra v2");

        Assert.True(PyRevitAgentSkills.HasInstalledCopy(project, home));
    }

    [Fact]
    public void AForeignFolderIsNotAnInstalledCopy() {
        MakeForeign("alpha");

        Assert.False(PyRevitAgentSkills.HasInstalledCopy(project, home));
    }

    [Fact]
    public void AMarkerThatIsForgedOrTooLargeIsNotAnInstalledCopy() {
        var forged = MakeForeign("alpha");
        File.WriteAllText(Path.Combine(forged, ".pyrevit-skill.json"), "{\"source\":\"other\",\"sha256\":\"a\",\"installedName\":\"alpha\"}");
        var large = MakeForeign("beta");
        File.WriteAllText(Path.Combine(large, ".pyrevit-skill.json"), new string(' ', 100 * 1024));

        Assert.False(PyRevitAgentSkills.HasInstalledCopy(project, home));
    }

    [LinkFact]
    public void ALinkedSkillsFolderIsRefusedWithoutReadingIt() {
        var elsewhere = Directory.CreateDirectory(Path.Combine(temp, "elsewhere")).FullName;
        Directory.CreateDirectory(Path.Combine(project, ".agents"));
        MakeJunction(Skills(project, ".agents", "skills"), elsewhere);

        Assert.Throws<pyRevitLabs.Common.PyRevitException>(() => PyRevitAgentSkills.HasInstalledCopy(project, home));
        Assert.False(PyRevitAgentSkills.SuggestInstall(project, home));
    }

    [Fact]
    public void OnlyTheFirstFoldersOfASkillsFolderAreChecked() {
        Install();
        var skillsDir = Skills(project, ".agents", "skills");
        var installed = AgentsSkill("alpha");
        var filler = 0;
        while (Array.IndexOf(Directory.GetDirectories(skillsDir), installed) < 256 && filler < 400)
            Directory.CreateDirectory(Path.Combine(skillsDir, "a" + (filler++).ToString("D4")));

        Assert.True(Array.IndexOf(Directory.GetDirectories(skillsDir), installed) >= 256);
        Assert.False(PyRevitAgentSkills.HasInstalledCopy(project, home));
    }

    [Fact]
    public void AFailureWhileCheckingShowsNoHint() {
        Assert.False(PyRevitAgentSkills.SuggestInstall("\0", home));
        Assert.False(PyRevitAgentSkills.SuggestInstall(null, home));
    }
}
