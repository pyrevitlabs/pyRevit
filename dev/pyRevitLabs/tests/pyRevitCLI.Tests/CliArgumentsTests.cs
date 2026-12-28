using DocoptNet;
using pyRevitCLI;

namespace pyRevitCLI.Tests;

/// <summary>
///     Verifies that options left off the command line fall back to their defaults: <c>pyrevit env path</c>
///     without <c>--scope</c> failed with "Unknown PATH scope" instead of using <c>user</c>.
/// </summary>
[Trait("Environment", "HostFree")]
[Trait("Level", "Unit")]
public class CliArgumentsTests {
    private static IDictionary<string, ValueObject> Parse(params string[] argv) {
        var usage = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "UsagePatterns.txt"));
        return new Docopt().Apply(usage, argv, help: false, exit: false);
    }

    [Theory]
    [InlineData("env", "path", "list")]
    [InlineData("env", "path", "ensure", @"C:\tools\bin")]
    [InlineData("env", "path", "ensure", @"C:\tools\bin", "--first")]
    [InlineData("env", "path", "remove", @"C:\tools\bin")]
    public void EnvPathWithoutScopeUsesTheUserScope(params string[] argv) {
        Assert.Equal("user", PyRevitCLIArguments.Value(Parse(argv), "--scope", "user"));
    }

    [Theory]
    [InlineData("user")]
    [InlineData("machine")]
    public void EnvPathKeepsAnExplicitScope(string scope) {
        var arguments = Parse("env", "path", "list", "--scope=" + scope);

        Assert.Equal(scope, PyRevitCLIArguments.Value(arguments, "--scope", "user"));
    }

    [Fact]
    public void OptionNotGivenWithoutADefaultIsNull() {
        Assert.Null(PyRevitCLIArguments.Value(Parse("env", "path", "list"), "--scope"));
    }

    [Fact]
    public void KeyMissingFromTheArgumentsUsesTheDefault() {
        Assert.Equal("fallback", PyRevitCLIArguments.Value(new Dictionary<string, ValueObject>(), "--nope", "fallback"));
        Assert.Equal("fallback", PyRevitCLIArguments.Value(null, "--nope", "fallback"));
    }

    [Theory]
    [InlineData(null, "configs", "--help")]
    [InlineData(null, "configs", "-h")]
    [InlineData("bincache", "configs", "bincache", "--help")]
    [InlineData("some:option", "configs", "some:option", "--help")]
    [InlineData("routes", "configs", "routes", "--help")]
    [InlineData("routes", "configs", "routes", "port", "--help")]
    [InlineData("agent", "configs", "agent", "--help")]
    [InlineData("agent", "configs", "agent", "policy", "--help")]
    [InlineData("telemetry", "configs", "telemetry", "-h")]
    [InlineData("telemetry", "configs", "telemetry", "utc", "--help")]
    [InlineData("apptelemetry", "configs", "apptelemetry", "--help")]
    [InlineData("apptelemetry", "configs", "apptelemetry", "flags", "--help")]
    public void HelpAfterAnyConfigsWordIsParsedWithTheFirstWordOfTheGroup(string expectedFirstWord, params string[] argv) {
        var arguments = Parse(argv);

        Assert.True(arguments["--help"].IsTrue || arguments["-h"].IsTrue);
        Assert.Equal(expectedFirstWord, PyRevitCLIArguments.Values(arguments, "<config_words>").FirstOrDefault());
    }

    [Theory]
    [InlineData("configs", "apptelemetry", "flags", "ALL")]
    [InlineData("configs", "agent", "policy", "ask")]
    [InlineData("configs", "bincache", "enable")]
    public void ConfigsCommandsWithoutHelpAreNotTakenForHelp(params string[] argv) {
        var arguments = Parse(argv);

        Assert.False(arguments["--help"].IsTrue);
        Assert.False(arguments["-h"].IsTrue);
    }

    [Theory]
    [InlineData("sessionstart", "user", "session_start", "user")]
    [InlineData("sessionstart", "auto", "session_start", "auto")]
    [InlineData("recordingstart", "user", "recording_start", "user")]
    [InlineData("recordingstart", "auto", "recording_start", "auto")]
    [InlineData("policy", "auto", "policy", "auto")]
    [InlineData("skills", "false", "user_skills", "false")]
    [InlineData("terminal", "false", "terminal", "false")]
    public void AgentLockResolvesTheKeyAndValue(string token, string value, string key, string expected) {
        var (resolvedKey, resolvedValue) =
            PyRevitCLIAgentCmds.ResolveLockArguments(Parse("configs", "agent", "lock", token, value));

        Assert.Equal(key, resolvedKey);
        Assert.Equal(expected, resolvedValue);
    }

    [Theory]
    [InlineData("sessionstart", "session_start")]
    [InlineData("recordingstart", "recording_start")]
    [InlineData("terminal", "terminal")]
    public void AgentUnlockResolvesTheKey(string token, string key) {
        Assert.Equal(key, PyRevitCLIAgentCmds.ResolveLockArguments(Parse("configs", "agent", "unlock", token)).Key);
    }

    [Fact]
    public void AgentLockRefusesAStartValueOutsideUserAndAuto() {
        Assert.ThrowsAny<DocoptBaseException>(() => Parse("configs", "agent", "lock", "sessionstart", "bogus"));
    }

    /// <summary>An install with options and no help flag is parsed as an install, not as a help request.</summary>
    [Fact]
    public void AgentSkillsInstallWithoutHelpIsNotTakenForHelp() {
        var arguments = Parse("agent", "skills", "install", "--target=claude");

        Assert.True(arguments["install"].IsTrue);
        Assert.False(arguments["--help"].IsTrue);
        Assert.False(arguments["-h"].IsTrue);
    }

    /// <summary>install -h parses as both a verb and help, which is why dispatch has to let help win.</summary>
    [Fact]
    public void AgentSkillsInstallWithHelpParsesAsBothSoDispatchMustLetHelpWin() {
        var arguments = Parse("agent", "skills", "install", "-h");

        Assert.True(arguments["install"].IsTrue);
        Assert.True(arguments["-h"].IsTrue);
    }

    /// <summary>Help, or no verb at all, wins over every skills verb, so a help request can never run an install.</summary>
    [Theory]
    [InlineData(true, true, false, false, "help")]
    [InlineData(true, false, true, false, "help")]
    [InlineData(false, false, false, false, "help")]
    [InlineData(false, true, false, false, "install")]
    [InlineData(false, false, true, false, "status")]
    [InlineData(false, false, false, true, "uninstall")]
    public void SkillsVerbLetsHelpWinOverAnyVerb(bool help, bool install, bool status, bool uninstall, string expected) {
        Assert.Equal(expected, PyRevitCLIAgentCmds.SkillsVerb(help, install, status, uninstall));
    }
}
