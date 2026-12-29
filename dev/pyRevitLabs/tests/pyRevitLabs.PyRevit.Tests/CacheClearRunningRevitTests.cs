using System.Diagnostics;
using pyRevitLabs.Common;
using pyRevitLabs.TargetApps.Revit;

namespace pyRevitLabs.PyRevit.Tests;

/// <summary>
///     Issue #4546: clearing a cache ended running Revit processes, and their unsaved work, without asking. It now
///     refuses unless forced. Child processes stand in for Revit, so no real Revit is ever listed or ended.
/// </summary>
[TestFixture]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
[NonParallelizable]
[Category("HostFree")]
[Category("Integration")]
[Category("Regression")]
public class CacheClearRunningRevitTests {
    private readonly string _appData = Path.Combine(Path.GetTempPath(), "pyRevitCacheClearTests_" + Guid.NewGuid().ToString("N"));
    private readonly List<Process> _fakeRevits = new();
    private Func<List<RevitProcess>> _processSource = null!;
    private string? _previousAppData;

    [SetUp]
    public void Setup() {
        _previousAppData = Environment.GetEnvironmentVariable(PyRevitLabsConsts.PyRevitPathOverrideEnvVar);
        Environment.SetEnvironmentVariable(PyRevitLabsConsts.PyRevitPathOverrideEnvVar, _appData);
        _processSource = RevitController.RevitProcessSource;
        RevitController.RevitProcessSource = () => new List<RevitProcess>();
    }

    [TearDown]
    public void Cleanup() {
        RevitController.RevitProcessSource = _processSource;
        Environment.SetEnvironmentVariable(PyRevitLabsConsts.PyRevitPathOverrideEnvVar, _previousAppData);
        foreach (var process in _fakeRevits) {
            if (!process.HasExited)
                process.Kill();
            process.Dispose();
        }
        if (Directory.Exists(_appData))
            Directory.Delete(_appData, recursive: true);
    }

    [Test]
    public void ClearCacheRefusesWhileARevitOfThatYearRuns() {
        var cache = MakeCache("2026");
        var revit = RunFakeRevit2026();

        var error = Assert.Throws<PyRevitException>(() => PyRevitCaches.ClearCache(2026));

        Assert.That(error!.Message, Does.Contain($"PID: {revit.Id}").And.Contain("--force"));
        Assert.That(revit.HasExited, Is.False);
        Assert.That(Directory.Exists(cache), Is.True);
    }

    [Test]
    public void ClearCacheWithForceEndsTheRevitAndDeletes() {
        var cache = MakeCache("2026");
        var revit = RunFakeRevit2026();

        PyRevitCaches.ClearCache(2026, force: true);

        Assert.That(revit.WaitForExit(10000), Is.True);
        Assert.That(Directory.Exists(cache), Is.False);
    }

    [Test]
    public void ClearCacheDeletesWhileOnlyAnotherYearRuns() {
        var cache = MakeCache("2025");
        var revit = RunFakeRevit2026();

        PyRevitCaches.ClearCache(2025);

        Assert.That(revit.HasExited, Is.False);
        Assert.That(Directory.Exists(cache), Is.False);
    }

    [Test]
    public void ClearAllCachesDeletesNoYearWhileOneOfThemRuns() {
        var olderCache = MakeCache("2025");
        var runningCache = MakeCache("2026");
        var revit = RunFakeRevit2026();

        Assert.Throws<PyRevitException>(() => PyRevitCaches.ClearAllCaches());

        Assert.That(revit.HasExited, Is.False);
        Assert.That(Directory.Exists(olderCache), Is.True);
        Assert.That(Directory.Exists(runningCache), Is.True);
    }

    [Test]
    public void ClearAllCachesIgnoresARunningRevitWithoutACache() {
        var cache = MakeCache("2025");
        var revit = RunFakeRevit2026();

        PyRevitCaches.ClearAllCaches();

        Assert.That(revit.HasExited, Is.False);
        Assert.That(Directory.Exists(cache), Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ClearCacheWithoutACacheIgnoresARunningRevitOfThatYear(bool force) {
        Directory.CreateDirectory(_appData);
        var revit = RunFakeRevit2026();

        Assert.DoesNotThrow(() => PyRevitCaches.ClearCache(2026, force));

        Assert.That(revit.HasExited, Is.False);
    }

    [Test]
    public void ClearAllCachesKeepsAFolderThatOnlyContainsAYear() {
        var cache = MakeCache("2025");
        var backup = MakeCache("2025-backup");

        PyRevitCaches.ClearAllCaches();

        Assert.That(Directory.Exists(cache), Is.False);
        Assert.That(Directory.Exists(backup), Is.True);
    }

    [Test]
    public void CloudModelCacheIsKeptWhileARevitOfThatYearRuns() {
        var cache = MakeCache("CollaborationCache");
        var revit = RunFakeRevit2026();

        Assert.Throws<PyRevitException>(() => RevitCaches.ClearCacheDirectory(2026, cache, force: false));

        Assert.That(revit.HasExited, Is.False);
        Assert.That(Directory.Exists(cache), Is.True);
    }

    [Test]
    public void ClearCacheRefusesWhileARevitOfUnknownYearRuns() {
        var cache = MakeCache("2026");
        var process = RunFakeRevit2026();
        var unresolved = new RevitProcess(Process.GetProcessById(process.Id), revitProduct: null!);
        RevitController.RevitProcessSource = () => new List<RevitProcess> { unresolved };

        var error = Assert.Throws<PyRevitException>(() => PyRevitCaches.ClearCache(2026));

        Assert.That(error!.Message, Does.Contain($"PID: {process.Id}").And.Contain("cannot be read"));
        Assert.That(Directory.Exists(cache), Is.True);
    }

    [Test]
    public void ClearAllCachesWithoutACacheIgnoresARevitOfUnknownYear() {
        Directory.CreateDirectory(_appData);
        var process = RunFakeRevit2026();
        var unresolved = new RevitProcess(Process.GetProcessById(process.Id), revitProduct: null!);
        RevitController.RevitProcessSource = () => new List<RevitProcess> { unresolved };

        Assert.DoesNotThrow(() => PyRevitCaches.ClearAllCaches());

        Assert.That(process.HasExited, Is.False);
    }

    private string MakeCache(string name) => Directory.CreateDirectory(Path.Combine(_appData, name)).FullName;

    private Process RunFakeRevit2026() {
        var process = Process.Start(new ProcessStartInfo("ping.exe", "-n 60 127.0.0.1") {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true
        })!;
        _fakeRevits.Add(process);
        var revit = new RevitProcess(Process.GetProcessById(process.Id), TestRevitProducts.Fake2026());
        RevitController.RevitProcessSource = () => process.HasExited ? new List<RevitProcess>() : new List<RevitProcess> { revit };
        return process;
    }
}
