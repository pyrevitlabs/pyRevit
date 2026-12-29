using System.Diagnostics;
using System.Reflection;
using pyRevitLabs.Common;

namespace pyRevitCLI.Tests;

/// <summary>Exercises the built command-line entry point in an isolated process.</summary>
[Trait("Environment", "HostFree")]
[Trait("Level", "E2E")]
public class CliHelpTests {
    /// <summary>Help must work without a configured clone, network, or Revit installation.</summary>
    [Fact]
    public Task HelpExitsSuccessfullyAndDescribesCommands() => AssertHelpPrinted("--help");

    /// <summary>
    ///     Regression for #4355: the commands that open a link print the main help for <c>--help</c> instead of
    ///     failing to parse it, and open nothing.
    /// </summary>
    [Theory]
    [Trait("Purpose", "Regression")]
    [InlineData("wiki")]
    [InlineData("blog")]
    [InlineData("docs")]
    [InlineData("source")]
    [InlineData("youtube")]
    [InlineData("support")]
    public Task LinkCommandHelpExitsSuccessfully(string command) => AssertHelpPrinted(command, "--help");

    /// <summary>
    ///     <c>agent skills</c>, with or without help, prints the skills page, not the global usage.
    /// </summary>
    [Theory]
    [Trait("Purpose", "Regression")]
    [InlineData("agent", "skills")]
    [InlineData("agent", "skills", "install", "-h")]
    public async Task AgentSkillsHelpPrintsTheSkillsPage(params string[] arguments) {
        var output = await AssertHelpPrinted(arguments);

        Assert.Contains("Install, check or remove the shipped agent skills", output);
        Assert.Contains("pyrevit agent skills install", output);
        Assert.Contains("--scope=<scope>", output);
        Assert.Contains("user (default)", output);
        Assert.DoesNotContain("project (default)", output);
        Assert.DoesNotContain("environment and clones manager", output);
        Assert.DoesNotContain("pyrevit agent status", output);
        Assert.DoesNotContain("pyrevit agent capture", output);
    }

    /// <summary>agent -h still prints the agent page, which lists the skills commands and points to the skills help without its options.</summary>
    [Fact]
    public async Task AgentHelpStillPrintsTheAgentPage() {
        var output = await AssertHelpPrinted("agent", "-h");

        Assert.Contains("pyrevit agent capture", output);
        Assert.Contains("pyrevit agent skills install", output);
        Assert.DoesNotContain("project (default)", output);
        Assert.Contains("pyrevit agent skills --help", output);
    }

    /// <summary>Regression for #4547: every other agent command prints the agent page for help instead of the main help.</summary>
    [Theory]
    [Trait("Purpose", "Regression")]
    [InlineData("agent", "status", "-h")]
    [InlineData("agent", "status", "--help")]
    [InlineData("agent", "context", "--help")]
    [InlineData("agent", "capture", "-h")]
    [InlineData("agent", "inspect", "-h")]
    [InlineData("agent", "lookup", "--help")]
    [InlineData("agent", "run", "--help")]
    [InlineData("agent", "runs", "-h")]
    [InlineData("agent", "show", "--help")]
    [InlineData("agent", "session", "-h")]
    [InlineData("agent", "session", "--help")]
    [InlineData("agent", "session", "status", "--help")]
    [InlineData("agent", "session", "request", "-h")]
    [InlineData("agent", "session", "pause", "--help")]
    [InlineData("agent", "session", "end", "-h")]
    [InlineData("agent", "record", "--help")]
    [InlineData("agent", "recordings", "-h")]
    public async Task AgentCommandHelpPrintsTheAgentPage(params string[] arguments) {
        var output = await AssertHelpPrinted(arguments);

        Assert.Contains("Talk to running Revit sessions through the pyRevit agent host", output);
    }

    [Theory]
    [InlineData("-h")]
    [InlineData("--help")]
    public Task AgentSetupHelpExitsSuccessfully(string flag) => AssertHelpPrinted("agent", "setup", flag);

    private static async Task<string> AssertHelpPrinted(params string[] arguments) {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "pyRevitfile")))
            root = root.Parent;
        Assert.NotNull(root);
        var configuration = typeof(CliHelpTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        var cliPath = Path.Combine(root.FullName, "dev", "pyRevitLabs", "pyRevitCLI", "bin", configuration, "net8.0-windows", "pyrevit.dll");
        Assert.True(File.Exists(cliPath), $"CLI build is missing: {cliPath}");
        var temporary = Directory.CreateTempSubdirectory("pyrevit-cli-help-").FullName;
        try {
            var start = new ProcessStartInfo("dotnet") {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = temporary,
            };
            start.ArgumentList.Add(cliPath);
            foreach (var argument in arguments)
                start.ArgumentList.Add(argument);
            start.Environment[PyRevitLabsConsts.PyRevitPathOverrideEnvVar] = Path.Combine(temporary, "user");
            start.Environment[PyRevitLabsConsts.PyRevitProgramDataPathOverrideEnvVar] = Path.Combine(temporary, "machine");
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try {
                await process.WaitForExitAsync(timeout.Token);
            }
            finally {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            Assert.True(process.ExitCode == 0, await error);
            Assert.Contains("pyrevit", await output, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Usage", await output, StringComparison.OrdinalIgnoreCase);
            return await output;
        }
        finally {
            Directory.Delete(temporary, recursive: true);
        }
    }
}
