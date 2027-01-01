using System.Diagnostics;
using System.Reflection;
using LibGit2Sharp;
using pyRevitLabs.Common;

namespace pyRevitCLI.Tests;

/// <summary>
///     Regression for #4580: runs <c>pyrevit clones update --all</c> through the built CLI with clones that
///     cannot be updated, such as a clone of a release tag.
/// </summary>
/// <remarks>
///     Clones are updated in the order they were registered, so the clone that must still be reached is
///     registered last. The user and machine config are redirected into a temporary folder.
/// </remarks>
[Trait("Environment", "HostFree")]
[Trait("Level", "E2E")]
public sealed class ClonesUpdateAllCliTests : IDisposable {
    private const string Installed = "1.0.0";
    private const string Published = "2.0.0";
    private const string Edited = "1.0.0-edited";

    private readonly string temporary = Directory.CreateTempSubdirectory("pyrevit-cli-clones-update-all-").FullName;
    private readonly string remotePath;

    /// <summary>
    ///     Initializes a new instance of the <see cref="ClonesUpdateAllCliTests"/> class with a repository to
    ///     clone from.
    /// </summary>
    public ClonesUpdateAllCliTests() {
        remotePath = Path.Combine(temporary, "remote");
        Repository.Init(remotePath);
        CommitVersion(Installed);
    }

    /// <inheritdoc />
    public void Dispose() => CommonUtils.DeleteDirectory(temporary);

    private string ClonePath(string name) => Path.Combine(temporary, name);

    private static string VersionFile(string folder) => Path.Combine(folder, "pyrevitlib", "pyrevit", "version");

    private string VersionOf(string name) => File.ReadAllText(VersionFile(ClonePath(name))).Trim();

    private void CommitVersion(string version) {
        Directory.CreateDirectory(Path.GetDirectoryName(VersionFile(remotePath))!);
        File.WriteAllText(VersionFile(remotePath), version);
        using var repo = new Repository(remotePath);
        Commands.Stage(repo, "*");
        var author = new Signature("tester", "tester@example.com", DateTimeOffset.Now);
        repo.Commit(version, author, author);
    }

    private async Task CloneAndRegister(string name) {
        Repository.Clone(remotePath, ClonePath(name));
        var added = await Pyrevit("clones", "add", name, ClonePath(name));
        Assert.True(added.ExitCode == 0, added.Output + added.Error);
    }

    private void CheckOutAndEdit(string name, Action<Repository> checkOut) {
        using (var repo = new Repository(ClonePath(name)))
            checkOut(repo);
        File.WriteAllText(VersionFile(ClonePath(name)), Edited);
    }

    private static string CliPath() {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "pyRevitfile")))
            root = root.Parent;
        Assert.NotNull(root);
        var configuration = typeof(ClonesUpdateAllCliTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        var cliPath = Path.Combine(root.FullName, "dev", "pyRevitLabs", "pyRevitCLI", "bin", configuration, "net8.0-windows", "pyrevit.dll");
        Assert.True(File.Exists(cliPath), $"CLI build is missing: {cliPath}");
        return cliPath;
    }

    private async Task<(int ExitCode, string Output, string Error)> Pyrevit(params string[] arguments) {
        var start = new ProcessStartInfo("dotnet") {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = temporary,
        };
        start.ArgumentList.Add(CliPath());
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        start.Environment[PyRevitLabsConsts.PyRevitPathOverrideEnvVar] = Path.Combine(temporary, "user");
        start.Environment[PyRevitLabsConsts.PyRevitProgramDataPathOverrideEnvVar] = Path.Combine(temporary, "machine");
        start.Environment[PyRevitLabsConsts.PyRevitAgentDirOverrideEnvVar] = Path.Combine(temporary, "agent");
        start.Environment[PyRevitLabsConsts.PyRevitIgnoreLocalConfigEnvVar] = "1";
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try {
            await process.WaitForExitAsync(timeout.Token);
        }
        finally {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        return (process.ExitCode, await output, await error);
    }

    /// <summary>
    ///     Verifies that clones that are not on a branch with an upstream are reported and left as they are,
    ///     local edits included, that the clone after them is updated, and that skipping is not a failure.
    /// </summary>
    [Fact]
    [Trait("Purpose", "Regression")]
    public async Task UpdateAllSkipsClonesWithoutATrackedBranch() {
        await CloneAndRegister("Detached");
        await CloneAndRegister("Local");
        await CloneAndRegister("Tracked");
        CheckOutAndEdit("Detached", repo => Commands.Checkout(repo, repo.Head.Tip));
        CheckOutAndEdit("Local", repo => Commands.Checkout(repo, repo.CreateBranch("mine")));
        CommitVersion(Published);

        var (exitCode, output, error) = await Pyrevit("clones", "update", "--all", "--skip-bin");

        Assert.True(exitCode == 0, output + error);
        Assert.Contains("Detached: skipped, not on a branch that tracks a remote branch", output);
        Assert.Contains("Local: skipped, not on a branch that tracks a remote branch", output);
        Assert.Equal(Edited, VersionOf("Detached"));
        Assert.Equal(Edited, VersionOf("Local"));
        Assert.Equal(Published, VersionOf("Tracked"));
    }

    /// <summary>
    ///     Verifies that a clone whose git config can't be read fails the command, but the clones before and after
    ///     it are updated.
    /// </summary>
    [Fact]
    [Trait("Purpose", "Regression")]
    public async Task UpdateAllUpdatesTheOtherClonesWhenOneCannotBeRead() {
        await CloneAndRegister("First");
        await CloneAndRegister("Unreadable");
        await CloneAndRegister("Last");
        File.AppendAllText(
            Path.Combine(ClonePath("Unreadable"), ".git", "config"),
            "[remote \"origin\"]\n\tfetch = ^refs/heads/private/*\n");
        CommitVersion(Published);

        var (exitCode, output, error) = await Pyrevit("clones", "update", "--all", "--skip-bin");

        Assert.True(exitCode != 0, output + error);
        Assert.Contains("Unreadable: could not update", output + error);
        Assert.Equal(Published, VersionOf("First"));
        Assert.Equal(Installed, VersionOf("Unreadable"));
        Assert.Equal(Published, VersionOf("Last"));
    }

    /// <summary>
    ///     Regression for #4646: a shallow clone is reported with the command that completes it, and the clone after
    ///     it is updated.
    /// </summary>
    [Fact]
    [Trait("Purpose", "Regression")]
    public async Task UpdateAllReportsAShallowCloneAndGoesOn() {
        await CloneAndRegister("Shallow");
        await CloneAndRegister("Complete");
        using (var repo = new Repository(ClonePath("Shallow")))
            File.WriteAllText(Path.Combine(repo.Info.Path, "shallow"), repo.Head.Tip.Sha + "\n");
        CommitVersion(Published);

        var (exitCode, output, error) = await Pyrevit("clones", "update", "--all", "--skip-bin");

        Assert.True(exitCode != 0, output + error);
        Assert.Contains("Shallow: could not update", output + error);
        Assert.Contains("git fetch --unshallow", output + error);
        Assert.Equal(Installed, VersionOf("Shallow"));
        Assert.Equal(Published, VersionOf("Complete"));
    }
}
