using pyRevitCLI;

namespace pyRevitCLI.Tests;

/// <summary>Covers the install hint in the MCP instructions: when it is shown, how the installed-copy check stays bounded and safe, and how the text keeps its line endings.</summary>
[Trait("Environment", "HostFree")]
[Trait("Level", "Unit")]
public class AgentSkillHintTests : SkillInstallFixture {
    private static List<AgentSkill> OneSkill() =>
        new List<AgentSkill> { new AgentSkill { Name = "drawings", Description = "Sheets.", Source = PyRevitAgentSkills.ShippedSource, Hash = "a" } };

    /// <summary>The hint and the skills list use the template's own line ending, so CRLF text gets no bare LF.</summary>
    [Fact]
    public void TheRenderedInstructionsKeepTheLineEndingsOfTheTemplate() {
        var skills = OneSkill();

        var crlf = PyRevitAgentSkills.Render("Intro.\r\n\r\n{install_hint}Skills:\r\n{skills}\r\n", skills, suggestInstall: true);
        var lf = PyRevitAgentSkills.Render("Intro.\n\n{install_hint}Skills:\n{skills}\n", skills, suggestInstall: true);

        Assert.DoesNotContain("\n", crlf.Replace("\r\n", string.Empty));
        Assert.DoesNotContain("\r", lf);
    }

    /// <summary>The install line appears in the instructions only when requested and never leaves the placeholder behind.</summary>
    [Fact]
    public void InstructionsSuggestTheInstallCommandOnlyWhenAsked() {
        var with = PyRevitAgentSkills.Instructions(OneSkill(), suggestInstall: true);
        var without = PyRevitAgentSkills.Instructions(OneSkill(), suggestInstall: false);

        Assert.Contains(PyRevitAgentSkills.InstallHint, with);
        Assert.Contains("--target=claude", PyRevitAgentSkills.InstallHint);
        Assert.DoesNotContain("pyrevit agent skills install", without);
        Assert.DoesNotContain("{install_hint}", with + without);
    }

    /// <summary>An installed copy silences the hint even when it is out of date, because the check does not read skill files.</summary>
    [Fact]
    public void AnInstallHidesTheHintEvenWhenStale() {
        Install(scope: "user");
        File.WriteAllText(Path.Combine(shipped, "alpha", "extra.md"), "extra v2");

        Assert.True(PyRevitAgentSkills.HasInstalledCopy(project, home));
    }

    /// <summary>A folder pyRevit did not write does not count as an installed copy.</summary>
    [Fact]
    public void AForeignFolderIsNotAnInstalledCopy() {
        MakeForeign("alpha");

        Assert.False(PyRevitAgentSkills.HasInstalledCopy(project, home));
    }

    /// <summary>A marker naming another folder, or one that is too large to read, does not count as an installed copy.</summary>
    [Fact]
    public void AMarkerThatIsForgedOrTooLargeIsNotAnInstalledCopy() {
        var forged = MakeForeign("alpha");
        File.WriteAllText(Path.Combine(forged, ".pyrevit-skill.json"), "{\"source\":\"other\",\"sha256\":\"a\",\"installedName\":\"alpha\"}");
        var large = MakeForeign("beta");
        File.WriteAllText(Path.Combine(large, ".pyrevit-skill.json"), new string(' ', 100 * 1024));

        Assert.False(PyRevitAgentSkills.HasInstalledCopy(project, home));
    }

    /// <summary>A skills folder that is a link is refused, and the hint check then shows no hint instead of failing.</summary>
    [LinkFact]
    public void ALinkedSkillsFolderIsRefusedWithoutReadingIt() {
        var elsewhere = Directory.CreateDirectory(Path.Combine(temp, "elsewhere")).FullName;
        Directory.CreateDirectory(Path.Combine(project, ".agents"));
        MakeJunction(Skills(project, ".agents", "skills"), elsewhere);

        Assert.Throws<pyRevitLabs.Common.PyRevitException>(() => PyRevitAgentSkills.HasInstalledCopy(project, home));
        Assert.False(PyRevitAgentSkills.SuggestInstall(project, home));
    }

    /// <summary>The scan stops after a fixed number of folders, so an installed copy beyond that cap is not found.</summary>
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

    /// <summary>A check that throws hides the hint rather than failing the MCP call.</summary>
    [Fact]
    public void AFailureWhileCheckingShowsNoHint() {
        Assert.False(PyRevitAgentSkills.SuggestInstall("\0", home));
        Assert.False(PyRevitAgentSkills.SuggestInstall(null, home));
    }
}
