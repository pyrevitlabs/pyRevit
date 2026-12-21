using pyRevitLabs.Common.Extensions;
using pyRevitLabs.PyRevit;
using pyRevitLabs.TargetApps.Revit;

namespace pyRevitLabs.PyRevit.Tests;

/// <summary>
///     Verifies the add-in manifests a <c>pyrevit run</c> writes into its working directory, so a run on an explicit
///     clone does not load that clone next to the loader of a different clone attached to the same Revit.
/// </summary>
[TestFixture]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
[NonParallelizable]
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

    private PyRevitRunnerExecEnv BeginRun(bool replaceAttachedLoader) {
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
        var hostRecord = RevitProductData.GetAllProductInfo()
            .First(info => RevitProductData.GetProductYearFromVersionString(info.version) == 2026);
        var product = RevitProduct.LookupRevitProduct(hostRecord.release, @"C:\Program Files\Autodesk\Revit 2026")!;
        var attachment = new PyRevitAttachment(manifest, product, PyRevitAttachmentType.PerRun);
        attachment.SetClone(clone);

        _env = new PyRevitRunnerExecEnv(attachment);
        _env.Begin("script.py", Array.Empty<string>(), new PyRevitRunnerOptions { ReplaceAttachedLoader = replaceAttachedLoader });
        return _env;
    }

    /// <summary>
    ///     Verifies that a run on an explicit clone also writes the standard pyRevit loader manifest, from that clone.
    /// </summary>
    [Test]
    public void ARunThatReplacesTheAttachedLoaderWritesTheStandardLoaderManifest() {
        var env = BeginRun(replaceAttachedLoader: true);

        var runner = new RevitAddonManifest(env.PyRevitRunnerManifestFile);
        var loader = new RevitAddonManifest(env.LoaderManifestFile);
        Assert.That(runner.AddInId, Is.EqualTo(RunnerAddInId));
        Assert.That(loader.AddInId, Is.EqualTo(PyRevitConsts.AddinId));
        Assert.That(loader.Assembly.IsPathWithin(Path.Combine(_root, "clone")), Is.True);
        Assert.That(Path.GetFileName(env.LoaderManifestFile), Is.EqualTo("pyRevit.addin"));
    }

    /// <summary>
    ///     Verifies that a run that does not replace the attached loader writes only the runner manifest.
    /// </summary>
    [Test]
    public void ARunThatKeepsTheAttachedLoaderWritesOnlyTheRunnerManifest() {
        var env = BeginRun(replaceAttachedLoader: false);

        var manifests = Directory.GetFiles(env.WorkingDirectory, "*.addin").Select(Path.GetFileName);
        Assert.That(manifests, Is.EqualTo(new[] { "PyRevitRunner.addin" }));
    }
}
