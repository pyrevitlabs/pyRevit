using System.Diagnostics;
using System.Reflection;
using LibGit2Sharp;
using pyRevitLabs.Common;

namespace pyRevitCLI.Tests;

/// <summary>
///     Runs <c>pyrevit extensions update --all</c>, with and without <c>--check</c>, through the built CLI on a
///     search path that mixes clones with extensions that cannot be updated (PB-270, PB-279).
/// </summary>
/// <remarks>
///     Extensions are visited in name order, so the clone that must still be reached is named to come last. The
///     user and machine config are redirected into a temporary folder.
/// </remarks>
[Trait("Environment", "HostFree")]
[Trait("Level", "E2E")]
public sealed class ExtensionsUpdateAllCliTests : IDisposable {
    private const string Installed = "one";
    private const string Published = "two";
    private const string Edited = "edited";

    private readonly string temporary = Directory.CreateTempSubdirectory("pyrevit-cli-update-all-").FullName;
    private readonly string searchPath;

    /// <summary>
    ///     Initializes a new instance of the <see cref="ExtensionsUpdateAllCliTests"/> class with an empty
    ///     extension search path.
    /// </summary>
    public ExtensionsUpdateAllCliTests() {
        searchPath = Directory.CreateDirectory(Path.Combine(temporary, "extensions")).FullName;
    }

    /// <inheritdoc />
    public void Dispose() {
        foreach (var file in Directory.EnumerateFiles(temporary, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(temporary, recursive: true);
    }

    private string ExtensionPath(string name) => Path.Combine(searchPath, name + ".extension");

    private string RemotePath(string name) => Path.Combine(temporary, "remote-" + name);

    private static string FileIn(string folder) => Path.Combine(folder, "file.txt");

    private static void Commit(string repoPath, string content) {
        using var repo = new Repository(repoPath);
        File.WriteAllText(FileIn(repoPath), content);
        Commands.Stage(repo, "file.txt");
        var author = new Signature("tester", "tester@example.com", DateTimeOffset.Now);
        repo.Commit(content, author, author);
    }

    private void CloneThenPublish(string name) {
        Repository.Init(RemotePath(name));
        Commit(RemotePath(name), Installed);
        Repository.Clone(RemotePath(name), ExtensionPath(name));
        Commit(RemotePath(name), Published);
    }

    private void CopyByHand(string name) {
        Directory.CreateDirectory(ExtensionPath(name));
        File.WriteAllText(FileIn(ExtensionPath(name)), Installed);
    }

    private void CloneThenDetachAndEdit(string name) {
        CloneThenPublish(name);
        using (var repo = new Repository(ExtensionPath(name)))
            Commands.Checkout(repo, repo.Head.Tip);
        File.WriteAllText(FileIn(ExtensionPath(name)), Edited);
    }

    private void CloneThenLoseTheRemote(string name) {
        CloneThenPublish(name);
        using var repo = new Repository(ExtensionPath(name));
        repo.Network.Remotes.Update("origin", remote => remote.Url = Path.Combine(temporary, "gone"));
    }

    private void CloneThenCommitAnotherChange(string name) {
        CloneThenPublish(name);
        Commit(ExtensionPath(name), Edited);
    }

    private void CloneThenDamageTheConfig(string name) {
        CloneThenPublish(name);
        File.WriteAllText(Path.Combine(ExtensionPath(name), ".git", "config"), "[core");
    }

    private void CopyWithAnEmptyGitFolder(string name) {
        CopyByHand(name);
        Directory.CreateDirectory(Path.Combine(ExtensionPath(name), ".git"));
    }

    private string InstalledContent(string name) => File.ReadAllText(FileIn(ExtensionPath(name))).Trim();

    private static string CliPath() {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "pyRevitfile")))
            root = root.Parent;
        Assert.NotNull(root);
        var configuration = typeof(ExtensionsUpdateAllCliTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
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

    private async Task<(int ExitCode, string Output, string Error)> UpdateAll(params string[] options) {
        var registered = await Pyrevit("extensions", "paths", "add", searchPath);
        Assert.True(registered.ExitCode == 0, registered.Output + registered.Error);
        return await Pyrevit(["extensions", "update", "--all", .. options]);
    }

    /// <summary>
    ///     Verifies that an extension whose commits conflict with the remote ones is reported and keeps its files, and
    ///     that the clone after it is updated (#4639).
    /// </summary>
    [Fact]
    [Trait("Purpose", "Regression")]
    public async Task UpdateAllLeavesAnExtensionWithConflictingCommitsAlone() {
        CloneThenCommitAnotherChange("Conflicting");
        CloneThenPublish("Tracked");

        var (exitCode, output, error) = await UpdateAll();

        Assert.NotEqual(0, exitCode);
        Assert.Contains("its commits and those of its remote branch conflict", output + error);
        Assert.Equal(Edited, InstalledContent("Conflicting"));
        Assert.Equal(Published, InstalledContent("Tracked"));
    }

    /// <summary>
    ///     Verifies that extensions without a tracked branch are reported and left as they are, local edits
    ///     included, that the clones after them are updated, and that skipping is not a failure.
    /// </summary>
    [Fact]
    [Trait("Purpose", "Regression")]
    public async Task UpdateAllSkipsExtensionsWithoutATrackedBranch() {
        CopyByHand("Copied");
        CloneThenDetachAndEdit("Detached");
        CloneThenPublish("Tracked");

        var (exitCode, output, error) = await UpdateAll();

        Assert.True(exitCode == 0, output + error);
        Assert.Contains("Copied: skipped, not on a branch that tracks a remote branch", output);
        Assert.Contains("Detached: skipped, not on a branch that tracks a remote branch", output);
        Assert.Equal(Installed, InstalledContent("Copied"));
        Assert.Equal(Edited, InstalledContent("Detached"));
        Assert.Equal(Published, InstalledContent("Tracked"));
    }

    /// <summary>
    ///     Verifies that a failed update is reported by extension name and fails the command, after the clones
    ///     behind it are updated.
    /// </summary>
    [Fact]
    [Trait("Purpose", "Regression")]
    public async Task UpdateAllContinuesAfterAFailedUpdate() {
        CloneThenLoseTheRemote("Broken");
        CloneThenDamageTheConfig("Damaged");
        CopyWithAnEmptyGitFolder("Emptied");
        CloneThenPublish("Tracked");

        var (exitCode, output, error) = await UpdateAll();

        Assert.True(exitCode == -1, output + error);
        Assert.Contains("Broken: could not update", error);
        Assert.Contains("Damaged: could not update", error);
        Assert.Contains("Emptied: could not update", error);
        Assert.Equal(Published, InstalledContent("Tracked"));
    }

    /// <summary>
    ///     Verifies that a repository that cannot be opened is reported by extension name and fails the check,
    ///     after the clones behind it are checked.
    /// </summary>
    [Fact]
    [Trait("Purpose", "Regression")]
    public async Task CheckAllContinuesAfterARepositoryThatCannotBeOpened() {
        CloneThenDamageTheConfig("Damaged");
        CopyWithAnEmptyGitFolder("Emptied");
        CloneThenPublish("Tracked");

        var (exitCode, output, error) = await UpdateAll("--check");

        Assert.True(exitCode == -1, output + error);
        Assert.Contains("Damaged: could not check for updates", error);
        Assert.Contains("Emptied: could not check for updates", error);
        Assert.Contains("Tracked: 1 commit behind origin/", output);
    }
}
