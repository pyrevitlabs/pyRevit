using pyRevitCLI;

namespace pyRevitCLI.Tests;

[Collection(CliGlobalState.Name)]
[Trait("Environment", "HostFree")]
[Trait("Level", "Unit")]
public class AgentSkillClaudeConfigDirTests : SkillInstallFixture, IDisposable {
    private readonly Func<string> previousClaudeDir = ClaudeMcpClient.ConfigDirOverride;

    public new void Dispose() {
        ClaudeMcpClient.ConfigDirOverride = previousClaudeDir;
        base.Dispose();
    }

    /// <summary>Regression for #4519: the direct skill commands gave no warning.</summary>
    [Fact]
    [Trait("Purpose", "Regression")]
    public void AUserScopeClaudeTargetWarnsWhileClaudeConfigDirIsSet() {
        ClaudeMcpClient.ConfigDirOverride = () => Path.Combine(temp, "claude-config");

        var note = PyRevitCLIAgentCmds.ClaudeConfigDirNote(Context("agents,claude", "user"));

        Assert.Contains("CLAUDE_CONFIG_DIR", note);
        Assert.Contains("~/.claude/skills", note);
    }

    [Fact]
    public void NoWarningWithoutTheVariableTheClaudeTargetOrUserScope() {
        ClaudeMcpClient.ConfigDirOverride = () => Path.Combine(temp, "claude-config");
        Assert.Null(PyRevitCLIAgentCmds.ClaudeConfigDirNote(Context("agents", "user")));
        Assert.Null(PyRevitCLIAgentCmds.ClaudeConfigDirNote(Context("claude", "project")));

        foreach (var configured in new string[] { null, "", "  " }) {
            ClaudeMcpClient.ConfigDirOverride = () => configured;
            Assert.Null(PyRevitCLIAgentCmds.ClaudeConfigDirNote(Context("claude", "user")));
        }
    }
}
