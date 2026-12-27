using System.Text;
using pyRevitCLI;
using pyRevitLabs.Common;
using pyRevitLabs.Json.Linq;

namespace pyRevitCLI.Tests;

[Trait("Environment", "HostFree")]
[Trait("Level", "Unit")]
public class AgentSkillTargetTests : SkillInstallFixture {
    [Theory]
    [InlineData("agents", ".agents/skills")]
    [InlineData("claude", ".claude/skills")]
    [InlineData("copilot", ".github/skills")]
    [InlineData("opencode", ".opencode/skills")]
    [InlineData("antigravity", ".agents/skills")]
    public void ProjectScopeWritesTheClientFolderUnderTheProjectRoot(string target, string folder) {
        Install(target);

        Assert.True(File.Exists(Skills(project, folder.Split('/').Concat(new[] { "alpha", "SKILL.md" }).ToArray())));
    }

    [Theory]
    [InlineData("agents", ".agents/skills")]
    [InlineData("claude", ".claude/skills")]
    [InlineData("copilot", ".copilot/skills")]
    [InlineData("opencode", ".config/opencode/skills")]
    [InlineData("antigravity", ".gemini/config/skills")]
    public void UserScopeWritesTheClientFolderUnderTheProfile(string target, string folder) {
        Install(target, scope: "user");

        Assert.True(File.Exists(Skills(home, folder.Split('/').Concat(new[] { "alpha", "SKILL.md" }).ToArray())));
        Assert.False(Directory.Exists(Skills(project, ".agents")));
    }

    [Fact]
    public void SeveralTargetsAreInstalledAndASharedFolderIsWrittenOnce() {
        var report = Install("agents,antigravity,claude");

        Assert.Equal(4, report.Actions.Count);
        Assert.True(File.Exists(Skills(project, ".claude", "skills", "alpha", "SKILL.md")));
    }

    /// <summary>The value all, in any case or next to other names, selects every known target.</summary>
    [Theory]
    [InlineData("all")]
    [InlineData("ALL")]
    [InlineData("all,claude")]
    public void AllExpandsToEveryKnownTarget(string text) {
        Assert.Equal(SkillTargets.TargetNames.OrderBy(name => name), SkillTargets.ParseTargets(text).OrderBy(name => name));
    }

    /// <summary>With all targets, install, status and uninstall act on every target folder and never warn about overlapping folders.</summary>
    [Fact]
    public void InstallStatusAndUninstallWithAllCoverEveryTargetFolderWithoutAnOverlapWarning() {
        var install = Install("all");

        Assert.All(new[] { ".agents", ".claude", ".github", ".opencode" }, folder => Assert.True(File.Exists(Skills(project, folder, "skills", "alpha", "SKILL.md"))));
        Assert.Empty(install.Warnings.Where(warning => warning.Contains("keep one copy")));
        var status = Status("all");
        Assert.All(status.Actions, action => Assert.Equal(SkillState.Current, action.State));
        Assert.Empty(status.Warnings.Where(warning => warning.Contains("keep one copy")));

        Uninstall("all");

        Assert.All(new[] { ".agents", ".claude", ".github", ".opencode" }, folder => Assert.False(File.Exists(Skills(project, folder, "skills", "alpha", "SKILL.md"))));
    }

    /// <summary>The project-scope pointer is offered for the user scope in any case and for no other scope.</summary>
    [Fact]
    public void ANothingFoundUserScopeRunPointsToTheProjectScope() {
        Assert.Contains("--scope=project", PyRevitCLIAgentCmds.ProjectScopePointer("user", "removed"));
        Assert.Contains("--scope=project", PyRevitCLIAgentCmds.ProjectScopePointer("USER", "removed"));
        Assert.Null(PyRevitCLIAgentCmds.ProjectScopePointer("project", "removed"));
    }

    /// <summary>Status offers the project-scope pointer for an empty user scope only, and prints nothing for the project scope.</summary>
    [Fact]
    public void StatusPrintsAPointerOnlyForAnEmptyUserScope() {
        Assert.Contains("--scope=project", PyRevitCLIAgentCmds.StatusPointer("user", Status(scope: "user")));
        Assert.Null(PyRevitCLIAgentCmds.StatusPointer("project", Status(scope: "project")));
    }

    /// <summary>Uninstall suggests the project scope only when no user-scope copy exists, not when copies were found and kept.</summary>
    [Fact]
    public void UninstallPointsToTheProjectScopeOnlyWhenNoUserCopyWasFound() {
        Assert.Contains("--scope=project", PyRevitCLIAgentCmds.UninstallSummary("user", Uninstall(scope: "user")));

        Install(scope: "user");
        File.WriteAllText(Skills(home, ".agents", "skills", "alpha", "notes.txt"), "my notes");
        File.WriteAllText(Skills(home, ".agents", "skills", "beta", "notes.txt"), "my notes");
        var kept = PyRevitCLIAgentCmds.UninstallSummary("user", Uninstall(scope: "user"));

        Assert.Equal("No pyRevit skills removed.", kept);
    }

    /// <summary>An invalid target or scope fails with a message that lists the valid values, including all.</summary>
    [Fact]
    public void AnUnknownTargetOrScopeNamesTheValidValues() {
        var target = Assert.Throws<PyRevitException>(() => SkillTargets.ParseTargets("agents,nope"));
        Assert.Contains("nope", target.Message);
        Assert.Contains("opencode", target.Message);
        Assert.Contains("all", target.Message);

        var scope = Assert.Throws<PyRevitException>(() => Context(scope: "everywhere"));
        Assert.Contains("project", scope.Message);
        Assert.Contains("user", scope.Message);
    }

    /// <summary>--path belongs to the project scope, and the project and profile folders must exist, with a hint toward the project scope when the profile is missing.</summary>
    [Fact]
    public void ThePathOptionBelongsToTheProjectScopeAndBothRootsMustExist() {
        var withPath = Assert.Throws<PyRevitException>(() => SkillContext.Create("agents", "user", project, project, home, shipped));
        Assert.Contains("--path", withPath.Message);
        Assert.Throws<PyRevitException>(() => SkillContext.Create("agents", "project", Path.Combine(temp, "missing"), project, home, shipped));
        var noProfile = Assert.Throws<PyRevitException>(() => SkillContext.Create("agents", "user", null, project, string.Empty, shipped));
        Assert.Contains("--scope=project", noProfile.Message);
        Assert.Equal(Path.GetFullPath(project), SkillContext.Create("agents", "project", null, project, home, shipped).BaseRoot);
    }

    [Fact]
    public void StatusWarnsWhenOneClientReadsTheSameOwnedSkillFromTwoFolders() {
        Install("agents,claude");

        var report = Status();

        Assert.Contains(report.Warnings, warning => warning.Contains("OpenCode"));
    }

    [Fact]
    public void TheOverlapWarningIsOneLinePerClientNamingTheFolders() {
        Install("agents,claude");

        var warnings = Status().Warnings.Where(warning => warning.Contains("OpenCode")).ToList();

        var warning = Assert.Single(warnings);
        Assert.Contains("OpenCode reads 2 skills from 2 folders", warning);
        Assert.Contains(Path.Combine(".agents", "skills"), warning);
        Assert.Contains(Path.Combine(".claude", "skills"), warning);
        Assert.DoesNotContain("'alpha'", warning);
    }

    [Fact]
    public void TheOverlapWarningAlsoCatchesAPlainAndAPrefixedCopyOfTheSameSkill() {
        var foreign = Directory.CreateDirectory(Skills(project, ".claude", "skills", "alpha")).FullName;
        File.WriteAllText(Path.Combine(foreign, "SKILL.md"), "mine");
        Install("claude", prefix: true);
        Install("agents");

        var report = Status("agents");

        Assert.Contains(report.Warnings, warning => warning.Contains("OpenCode reads 2 skills from 2 folders"));
    }

    /// <summary>Every target appears in the skills help and with its folders in the docs table.</summary>
    [Fact]
    public void EveryTargetIsDocumentedInTheHelpTextAndTheDocs() {
        var help = PyRevitCLIAppHelps.HelpText(PyRevitCLICommandType.AgentSkills);
        var docs = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "agents", "skills.md"));

        foreach (var (name, projectFolder, userFolder, _) in SkillTargets.Describe()) {
            Assert.Contains(name, help);
            Assert.Contains($"| `{name}` | `{projectFolder}` | `{userFolder}` |", docs);
        }
    }

    private static string RepositoryRoot() {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "docs", "agents", "skills.md")))
                return directory.FullName;
        throw new DirectoryNotFoundException("docs/agents/skills.md not found above " + AppContext.BaseDirectory);
    }

    [Theory]
    [InlineData(".agents/skills")]
    [InlineData(".claude/skills")]
    [InlineData(".github/skills")]
    [InlineData(".opencode/skills")]
    public void ThePathOptionMayNotBeASkillsFolderItself(string skillsFolder) {
        var skills = Directory.CreateDirectory(Skills(project, skillsFolder.Split('/'))).FullName;

        var error = Assert.Throws<PyRevitException>(() => SkillContext.Create("agents", "project", skills + Path.DirectorySeparatorChar, project, home, shipped));

        Assert.Contains("project folder", error.Message);
        Assert.Contains(skillsFolder.Replace('/', Path.DirectorySeparatorChar), error.Message);
    }

    /// <summary>Without --scope the user scope is used, and giving --path alone selects the project scope.</summary>
    [Fact]
    public void TheDefaultScopeIsUserAndAPathAloneSelectsProject() {
        Assert.Equal("user", PyRevitAgentSkillInstaller.ResolveScope(null, null));
        Assert.Equal("project", PyRevitAgentSkillInstaller.ResolveScope(null, project));
        Assert.Equal("project", PyRevitAgentSkillInstaller.ResolveScope("project", null));
        Assert.Equal("user", PyRevitAgentSkillInstaller.ResolveScope("user", null));
        Assert.Equal("user", PyRevitAgentSkillInstaller.ResolveScope("user", project));
    }

    /// <summary>An install without --scope writes under the profile, and one with only --path writes under that project.</summary>
    [Fact]
    public void TheDefaultScopeWritesUnderTheProfileAndAPathAloneWritesUnderTheProject() {
        var defaultScope = PyRevitAgentSkillInstaller.ResolveScope(null, null);
        PyRevitAgentSkillInstaller.Install(SkillContext.Create("agents", defaultScope, null, project, home, shipped), new SkillOptions());
        Assert.True(File.Exists(Skills(home, ".agents", "skills", "alpha", "SKILL.md")));
        Assert.False(Directory.Exists(Skills(project, ".agents")));

        var pathScope = PyRevitAgentSkillInstaller.ResolveScope(null, project);
        PyRevitAgentSkillInstaller.Install(SkillContext.Create("agents", pathScope, project, project, home, shipped), new SkillOptions());
        Assert.True(File.Exists(AgentsSkill("alpha", "SKILL.md")));
    }

    /// <summary>An explicit user scope together with --path is still rejected.</summary>
    [Fact]
    public void AnExplicitUserScopeWithAPathStaysAnError() {
        var scope = PyRevitAgentSkillInstaller.ResolveScope("user", project);

        var error = Assert.Throws<PyRevitException>(() => SkillContext.Create("agents", scope, project, project, home, shipped));

        Assert.Contains("--scope=user", error.Message);
    }
}
