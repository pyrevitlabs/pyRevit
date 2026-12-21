using System.Reflection;
using pyRevitLabs.Common.Extensions;
using pyRevitLabs.PyRevit;
using pyRevitLabs.TargetApps.Revit;

namespace pyRevitLabs.PyRevit.Tests;

/// <summary>
///     Verifies the add-in manifests a <c>pyrevit run</c> writes into its working directory, so a run on an explicit
///     clone does not load that clone next to the loader of a different clone attached to the same Revit.
///     Regression for #4334.
/// </summary>
[TestFixture]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
[Category("HostFree")]
[Category("Unit")]
[Category("Regression")]
public class PyRevitRunnerLoaderManifestTests {
    private const string RunnerAddInId = "D49D3677-61C4-47A8-BFFF-49E6616D54C1";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pyRevitRunnerManifest_" + Guid.NewGuid().ToString("N"));
    private PyRevitRunnerExecEnv? _env;

    /// <summary>Deletes the run's working directory and the fake clone.</summary>
    [TearDown]
    public void Cleanup() {
        if (_env != null && Directory.Exists(_env.WorkingDirectory))
            Directory.Delete(_env.WorkingDirectory, recursive: true);
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private static RevitProduct FakeRevit2026(string installPath) {
        var hostInfo = new HostProductInfo {
            meta = new HostProductInfoMeta { schema = "1.0" },
            product = "Autodesk Revit",
            release = "2026 First Customer Ship",
            version = "26.0.4.409",
            build = "20250101_0000",
            target = "x64"
        };
        var product = (RevitProduct)Activator.CreateInstance(
            typeof(RevitProduct),
            BindingFlags.Instance | BindingFlags.NonPublic,
            null,
            new object[] { hostInfo, false },
            null)!;
        product.InstallLocation = installPath;
        return product;
    }

    private PyRevitRunnerExecEnv BeginRun(PyRevitAttachmentType type, string? importPath = null) {
        var cloneRoot = Path.Combine(_root, "clone");
        var engineDirectory = Path.Combine(cloneRoot, "bin", "netfx", "engines", "2712");
        Directory.CreateDirectory(Path.Combine(cloneRoot, "pyrevitlib", "pyrevit"));
        Directory.CreateDirectory(Path.Combine(cloneRoot, "bin", "netcore", "engines"));
        Directory.CreateDirectory(engineDirectory);
        File.WriteAllText(Path.Combine(engineDirectory, "pyRevitRunner.dll"), string.Empty);

        var clone = new PyRevitClone(cloneRoot, name: "fake");
        var engine = clone.GetEngines().Single();
        var manifest = new RevitAddonManifest(PyRevitConsts.AddinName, engine.AssemblyPath, PyRevitConsts.AddinId,
                                              PyRevitConsts.AddinClassName, PyRevitConsts.VendorId);
        var product = FakeRevit2026(Path.Combine(_root, "Revit 2026"));
        var attachment = new PyRevitAttachment(manifest, product, type);
        attachment.SetClone(clone);

        _env = new PyRevitRunnerExecEnv(attachment);
        _env.Begin("script.py", Array.Empty<string>(), new PyRevitRunnerOptions { ImportPath = importPath });
        return _env;
    }

    /// <summary>
    ///     Verifies that a run on an explicit clone also writes the standard pyRevit loader manifest, from that clone.
    /// </summary>
    [Test]
    public void ARunOnAnExplicitCloneWritesTheStandardLoaderManifest() {
        var env = BeginRun(PyRevitAttachmentType.PerRun);

        var runner = new RevitAddonManifest(env.PyRevitRunnerManifestFile);
        var loader = new RevitAddonManifest(env.LoaderManifestFile);
        Assert.That(runner.AddInId, Is.EqualTo(RunnerAddInId));
        Assert.That(loader.AddInId, Is.EqualTo(PyRevitConsts.AddinId));
        Assert.That(loader.Assembly.IsPathWithin(Path.Combine(_root, "clone")), Is.True);
        Assert.That(Path.GetFileName(env.LoaderManifestFile), Is.EqualTo("pyRevit.addin"));
    }

    /// <summary>
    ///     Verifies that a run on the attached clone writes only the runner manifest.
    /// </summary>
    [Test]
    public void ARunOnTheAttachedCloneWritesOnlyTheRunnerManifest() {
        var env = BeginRun(PyRevitAttachmentType.CurrentUser);

        var manifests = Directory.GetFiles(env.WorkingDirectory, "*.addin").Select(Path.GetFileName);
        Assert.That(manifests, Is.EqualTo(new[] { "PyRevitRunner.addin" }));
    }

    /// <summary>
    ///     Verifies that a run on an explicit clone tells the Revit it starts to resolve that clone's loader manifest
    ///     as its attachment, not the clone attached to the same Revit.
    /// </summary>
    [Test]
    public void ARunOnAnExplicitCloneNamesItsLoaderManifestInTheRevitEnvironment() {
        var env = BeginRun(PyRevitAttachmentType.PerRun);
        var startInfo = new System.Diagnostics.ProcessStartInfo("revit.exe") { UseShellExecute = false };

        env.ConfigureEnvironment(startInfo);

        Assert.That(startInfo.EnvironmentVariables[PyRevitConsts.LaunchManifestEnvVar], Is.EqualTo(env.LoaderManifestFile));
        Assert.That(startInfo.EnvironmentVariables[PyRevitConsts.LaunchRevitYearEnvVar], Is.EqualTo("2026"));
    }

    /// <summary>
    ///     Verifies that a run on the attached clone leaves the Revit environment alone.
    /// </summary>
    [Test]
    public void ARunOnTheAttachedCloneLeavesTheRevitEnvironmentAlone() {
        var env = BeginRun(PyRevitAttachmentType.CurrentUser);
        var startInfo = new System.Diagnostics.ProcessStartInfo("revit.exe") { UseShellExecute = false };
        startInfo.EnvironmentVariables.Remove(PyRevitConsts.LaunchManifestEnvVar);
        startInfo.EnvironmentVariables.Remove(PyRevitConsts.LaunchRevitYearEnvVar);

        env.ConfigureEnvironment(startInfo);

        Assert.That(startInfo.EnvironmentVariables.ContainsKey(PyRevitConsts.LaunchManifestEnvVar), Is.False);
        Assert.That(startInfo.EnvironmentVariables.ContainsKey(PyRevitConsts.LaunchRevitYearEnvVar), Is.False);
    }

    /// <summary>
    ///     Verifies that an imported add-ins folder cannot overwrite the generated manifests.
    /// </summary>
    [Test]
    public void AnImportedFolderDoesNotOverwriteTheGeneratedManifests() {
        var importPath = Path.Combine(_root, "import");
        Directory.CreateDirectory(importPath);
        File.WriteAllText(Path.Combine(importPath, "pyRevit.addin"), "foreign");
        File.WriteAllText(Path.Combine(importPath, "PyRevitRunner.addin"), "foreign");

        var env = BeginRun(PyRevitAttachmentType.PerRun, importPath);

        Assert.That(new RevitAddonManifest(env.LoaderManifestFile).AddInId, Is.EqualTo(PyRevitConsts.AddinId));
        Assert.That(new RevitAddonManifest(env.PyRevitRunnerManifestFile).AddInId, Is.EqualTo(RunnerAddInId));
    }
}
