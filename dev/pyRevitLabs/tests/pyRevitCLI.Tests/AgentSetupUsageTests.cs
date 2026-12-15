using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DocoptNet;

namespace pyRevitCLI.Tests;

/// <summary>Covers the usage patterns and help page of <c>pyrevit agent setup</c>.</summary>
[Trait("Environment", "HostFree")]
[Trait("Level", "Unit")]
public class AgentSetupUsageTests {
    private static IDictionary<string, ValueObject> Parse(params string[] argv) {
        var usage = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "UsagePatterns.txt"));
        return new Docopt().Apply(usage, argv, help: false, exit: false);
    }

    [Theory]
    [InlineData("agent", "setup")]
    [InlineData("agent", "setup", "--client=cursor")]
    [InlineData("agent", "setup", "--force")]
    [InlineData("agent", "setup", "--json")]
    [InlineData("agent", "setup", "--client=codex", "--force", "--json")]
    public void SetupParses(params string[] argv) {
        var arguments = Parse(argv);

        Assert.True(arguments["agent"].IsTrue);
        Assert.True(arguments["setup"].IsTrue);
        Assert.Equal(argv.Contains("--force"), arguments["--force"].IsTrue);
        Assert.Equal(argv.Contains("--json"), arguments["--json"].IsTrue);
        Assert.Equal(argv.FirstOrDefault(a => a.StartsWith("--client="))?.Substring(9), arguments["--client"].Value as string);
    }

    [Theory]
    [InlineData("-h")]
    [InlineData("--help")]
    public void SetupHelpIsRecognisedAndPrintsTheSetupPage(string flag) {
        var arguments = Parse("agent", "setup", flag);

        Assert.True(arguments["setup"].IsTrue);
        Assert.True(arguments["--help"].IsTrue || arguments["-h"].IsTrue);
        var page = PyRevitCLIAppHelps.HelpText(PyRevitCLICommandType.AgentSetup);
        Assert.Contains("--client=<client>", page);
        Assert.Contains("--force", page);
        Assert.Contains("--json", page);
    }

    [Theory]
    [InlineData("agent", "status")]
    [InlineData("agent", "run", "setup.py")]
    [InlineData("agent", "skills", "install")]
    public void OtherAgentVerbsStillParse(params string[] argv) {
        var arguments = Parse(argv);

        Assert.False(arguments["setup"].IsTrue);
        Assert.True(arguments["agent"].IsTrue);
    }
}
