using pyRevitLabs.PyRevit;

namespace pyRevitLabs.PyRevit.Tests;

/// <summary>
///     Verifies which CPython engine of a clone runs a <c>#! python3</c> script. Regression for
///     <c>pyrevit run</c> failing on such a script when no CPython engine was configured (#4626).
/// </summary>
[TestFixture]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
[Category("HostFree")]
[Category("Integration")]
[Category("Regression")]
public class PyRevitCloneCPythonEngineTests {
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pyRevitCPythonEngine_" + Guid.NewGuid().ToString("N"));

    /// <summary>Deletes the fake clone.</summary>
    [TearDown]
    public void Cleanup() {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private void WriteEngines(params int[] versions) {
        Directory.CreateDirectory(_root);
        File.WriteAllLines(
            Path.Combine(_root, PyRevitConsts.PyRevitfileFilename),
            versions.Select(version =>
                $"[engines.CPY{version}]\nkernel = 'CPython'\nversion = {version}\nruntime = false\n" +
                $"path = 'CPY{version}'\nassembly = 'python.dll'\ndescription = 'CPython'\n"));
    }

    /// <summary>
    ///     Verifies that the configured engine wins, and that the newest one stands in for a configured
    ///     version the clone does not have, including none at all.
    /// </summary>
    [TestCase(3123, 3123)]
    [TestCase(0, 3130)]
    [TestCase(385, 3130)]
    public void TheConfiguredEngineWinsOverTheNewest(int configuredVersion, int expectedVersion) {
        WriteEngines(3130, 3123);

        var engine = PyRevitClone.GetActiveCPythonEngine(_root, configuredVersion);

        Assert.That(engine.Version.Version, Is.EqualTo(expectedVersion));
    }

    /// <summary>
    ///     Verifies that a clone without CPython engines has no active one.
    /// </summary>
    [Test]
    public void ACloneWithoutCPythonEnginesHasNoActiveOne() {
        WriteEngines();

        Assert.That(PyRevitClone.GetActiveCPythonEngine(_root, 0), Is.Null);
    }
}
