using pyRevitLabs.PyRevit;

namespace pyRevitLabs.PyRevit.Tests;

/// <summary>
///     Verifies how a <c>pyrevit run</c> starts Revit, what it keeps of the run and when it reports the run as
///     failed. Regression for #4544 and for a failed run exiting successfully (#4626).
/// </summary>
[TestFixture]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
[Category("HostFree")]
[Category("Integration")]
[Category("Regression")]
public class PyRevitRunnerExecEnvTests {
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pyRevitRunnerExecEnv_" + Guid.NewGuid().ToString("N"));
    private PyRevitRunnerExecEnv? _env;

    /// <summary>Deletes the run's working directory and the fake clone.</summary>
    [TearDown]
    public void Cleanup() {
        if (_env != null && Directory.Exists(_env.WorkingDirectory))
            Directory.Delete(_env.WorkingDirectory, recursive: true);
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private PyRevitRunnerExecEnv BeginRun() {
        _env = new PyRevitRunnerExecEnv(TestRevitProducts.MakeAttachment(_root, PyRevitAttachmentType.CurrentUser));
        _env.Begin("script.py", Array.Empty<string>(), new PyRevitRunnerOptions());
        return _env;
    }

    /// <summary>
    ///     Verifies that the journal path reaches Revit as one argument even when the temp folder has a space.
    /// </summary>
    [Test]
    public void TheJournalPathIsPassedToRevitQuoted() {
        var env = BeginRun();

        var startInfo = env.CreateStartInfo();

        Assert.That(startInfo.Arguments, Is.EqualTo($"\"{env.JournalFile}\""));
    }

    /// <summary>
    ///     Verifies that purging a run keeps the output the script logged.
    /// </summary>
    [Test]
    public void APurgedRunKeepsTheExecutionLog() {
        var env = BeginRun();
        File.WriteAllText(env.LogFile, "script output");

        env.End(new PyRevitRunnerOptions { PurgeTempFiles = true });

        Assert.That(Directory.Exists(env.WorkingDirectory), Is.False);
        Assert.That(env.ExecutionLog, Is.EqualTo("script output"));
    }

    /// <summary>
    ///     Verifies that a log another process still holds does not fail the end of the run.
    /// </summary>
    [Test]
    public void ALockedLogFileDoesNotFailTheRun() {
        var env = BeginRun();
        using var held = new FileStream(env.LogFile, FileMode.Create, FileAccess.Write, FileShare.None);

        env.End(new PyRevitRunnerOptions());

        Assert.That(env.ExecutionLog, Is.Null);
    }

    /// <summary>
    ///     Verifies that a run whose Revit wrote no log file reports no execution log.
    /// </summary>
    [Test]
    public void ARunWithoutALogFileHasNoExecutionLog() {
        var env = BeginRun();

        env.End(new PyRevitRunnerOptions());

        Assert.That(env.ExecutionLog, Is.Null);
    }

    /// <summary>
    ///     Verifies that a run whose Revit closed before the runner started the script is a failure.
    /// </summary>
    [Test]
    public void ARunWithoutALogFileFails() {
        var env = BeginRun();

        env.End(new PyRevitRunnerOptions());

        Assert.That(env.Failure, Does.StartWith("The script did not run"));
    }

    /// <summary>
    ///     Verifies what each status the runner records means for the run, also when the run is purged.
    /// </summary>
    [TestCase(PyRevitRunnerStatus.Succeeded, null)]
    [TestCase(PyRevitRunnerStatus.Failed, "The script failed. See the execution log.")]
    [TestCase(PyRevitRunnerStatus.Started, "Revit closed before the script finished.")]
    public void TheRunnerStatusDecidesWhetherTheRunFailed(PyRevitRunnerStatus status, string? failure) {
        var env = BeginRun();
        File.WriteAllText(env.LogFile, string.Empty);
        PyRevitRunnerStatusFile.Write(env.LogFile, status);

        env.End(new PyRevitRunnerOptions { PurgeTempFiles = true });

        Assert.That(env.Failure, Is.EqualTo(failure));
    }

    /// <summary>
    ///     Verifies that a status file left without a status, as by a failed write, is not a success.
    /// </summary>
    [Test]
    public void ARunWithAnEmptyStatusFileFails() {
        var env = BeginRun();
        File.WriteAllText(env.LogFile, "script output");
        File.WriteAllText(PyRevitRunnerStatusFile.PathFor(env.LogFile), string.Empty);

        env.End(new PyRevitRunnerOptions());

        Assert.That(env.Failure, Is.EqualTo("Revit closed before the script finished."));
    }

    /// <summary>
    ///     Verifies that a clone whose runner records no status does not fail a run that wrote its log.
    /// </summary>
    [Test]
    public void ARunWithALogFileAndNoStatusDoesNotFail() {
        var env = BeginRun();
        File.WriteAllText(env.LogFile, "script output");

        env.End(new PyRevitRunnerOptions());

        Assert.That(env.Failure, Is.Null);
    }
}
