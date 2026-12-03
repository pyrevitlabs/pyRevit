using System.Diagnostics;
using System.Reflection;
using LibGit2Sharp;
using pyRevitLabs.Common;

namespace pyRevitCLI.Tests;

/// <summary>
///     Runs <c>pyrevit clones version</c> on a registered git clone through the built CLI (PB-178).
/// </summary>
/// <remarks>
///     The clone's release tag is lightweight and on a branch outside the history of the checked-out one, as
///     pyRevit's release tags on <c>master</c> are for a <c>develop</c> clone. The user and machine config are
///     redirected into a temporary folder.
/// </remarks>
[Trait("Environment", "HostFree")]
[Trait("Level", "E2E")]
public sealed class CloneVersionCliTests : IDisposable {
    private const string CloneName = "dev";
    private const string ReleaseVersion = "7.1.0.26319+1907";
    private const string DevelopVersion = "7.2.0";

    private readonly string temporary = Directory.CreateTempSubdirectory("pyrevit-cli-clone-version-").FullName;
    private readonly string clonePath;

    /// <summary>
    ///     Initializes a new instance of the <see cref="CloneVersionCliTests"/> class with a git clone on disk.
    /// </summary>
    public CloneVersionCliTests() {
        clonePath = Path.Combine(temporary, "clone");
        Repository.Init(clonePath);
        using var repo = new Repository(clonePath);
        var first = CommitVersion(repo, "7.0.0");
        var checkedOutBranch = repo.Head.FriendlyName;
        Commands.Checkout(repo, repo.CreateBranch("release", first));
        repo.ApplyTag("v" + ReleaseVersion, CommitVersion(repo, ReleaseVersion).Sha);
        Commands.Checkout(repo, repo.Branches[checkedOutBranch]);
        CommitVersion(repo, DevelopVersion);
    }

    /// <inheritdoc />
    public void Dispose() {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        foreach (var file in Directory.EnumerateFiles(temporary, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(temporary, recursive: true);
    }

    private static Commit CommitVersion(Repository repo, string version) {
        var versionFile = Path.Combine("pyrevitlib", "pyrevit", "version");
        Directory.CreateDirectory(Path.Combine(repo.Info.WorkingDirectory, "pyrevitlib", "pyrevit"));
        File.WriteAllText(Path.Combine(repo.Info.WorkingDirectory, versionFile), version);
        Commands.Stage(repo, versionFile);
        var author = new Signature("tester", "tester@example.com", DateTimeOffset.Now);
        return repo.Commit(version, author, author);
    }

    private static string CliPath() {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "pyRevitfile")))
            root = root.Parent;
        Assert.NotNull(root);
        var configuration = typeof(CloneVersionCliTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        var cliPath = Path.Combine(root.FullName, "dev", "pyRevitLabs", "pyRevitCLI", "bin", configuration, "net8.0-windows", "pyrevit.dll");
        Assert.True(File.Exists(cliPath), $"CLI build is missing: {cliPath}");
        return cliPath;
    }

    private async Task<string> Pyrevit(params string[] arguments) {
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
        Assert.True(process.ExitCode == 0, $"pyrevit {string.Join(" ", arguments)} failed: {await output}{await error}");
        return (await output).Trim();
    }

    /// <summary>
    ///     Verifies that the getter prints the clone's version instead of failing with "Version finder not yet
    ///     implemented", and that setting a release tag on another branch moves the clone to that release.
    /// </summary>
    [Fact]
    [Trait("Purpose", "Regression")]
    public async Task ClonesVersionGetsAndSetsTheVersionOfAGitClone() {
        await Pyrevit("clones", "add", CloneName, clonePath);

        Assert.Equal(DevelopVersion, await Pyrevit("clones", "version", CloneName));

        await Pyrevit("clones", "version", CloneName, "v" + ReleaseVersion);

        Assert.Equal(ReleaseVersion, await Pyrevit("clones", "version", CloneName));
    }
}
