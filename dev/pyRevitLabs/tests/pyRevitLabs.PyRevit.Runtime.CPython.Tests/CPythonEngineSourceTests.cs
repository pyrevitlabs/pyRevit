namespace PyRevitLabs.PyRevit.Runtime.CPython.Tests;

/// <summary>
/// Guards the two pyRevit-side halves of the interpreter lifecycle contract. The runtime assembly
/// cannot be loaded outside a Revit host, so these read the engine source instead of calling it.
/// </summary>
[Trait("Environment", "HostFree")]
[Trait("Level", "Unit")]
public class CPythonEngineSourceTests {
    /// <summary>
    /// Releasing the engine at Reload or Refresh Engine must not tear down the process-wide
    /// interpreter. Doing so either writes a <c>BinaryFormatter</c> state blob that Revit's
    /// duplicated assembly load context cannot read back, or throws partway through and wedges
    /// pythonnet; either way every later CPython command in the Revit session fails. See
    /// pyRevit#3510 and <see cref="CPythonInterpreterLifecycleTests.Shutdown_Failing_LeavesTheEngineFlagSetSoLaterInitializesNoOp"/>.
    /// </summary>
    [Fact]
    public void Shutdown_LeavesTheInterpreterRunning() {
        string body = CSharpSource.MemberBody(
            CSharpSource.CPythonEngine, "public override void Shutdown()");

        Assert.DoesNotContain("PythonEngine.Shutdown(", body, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>Runtime.PythonDLL</c> and <c>PythonEngine.ProgramName</c> only take effect before the
    /// interpreter comes up, and pythonnet throws on them afterwards, so they have to stay inside
    /// the bring-up guard. Moving them out would fail the first CPython command after every Reload
    /// even with the interpreter correctly left running.
    /// </summary>
    [Fact]
    public void InterpreterBringUp_StaysBehindTheNotInitializedGuard() {
        string body = CSharpSource.MemberBody(
            CSharpSource.CPythonEngine, "public override void Start(ref ScriptRuntime runtime)");

        const string guard = "if (!PythonEngine.IsInitialized)";
        Assert.True(
            CSharpSource.IsInBlockOf(body, guard, "CpyRuntime.PythonDLL ="),
            "Runtime.PythonDLL must be assigned inside the !PythonEngine.IsInitialized guard");
        Assert.True(
            CSharpSource.IsInBlockOf(body, guard, "PythonEngine.ProgramName ="),
            "PythonEngine.ProgramName must be assigned inside the !PythonEngine.IsInitialized guard");
    }

    /// <summary>
    /// The forms binding conversions, which decide how Python lists and objects reach CLR
    /// parameters, are installed when the engine starts rather than on the first
    /// <c>import pyrevit.forms</c>, so a script converts the same way in a fresh session as after a
    /// forms tool ran. The call sits outside the bring-up guard so it also runs when pyRevit
    /// attaches to an interpreter something else brought up.
    /// </summary>
    [Fact]
    public void Start_RegistersTheFormsBindingConversions() {
        string body = CSharpSource.MemberBody(
            CSharpSource.CPythonEngine, "public override void Start(ref ScriptRuntime runtime)");

        Assert.Contains("RegisterPythonConversions();", body, StringComparison.Ordinal);
        Assert.False(
            CSharpSource.IsInBlockOf(body, "if (!PythonEngine.IsInitialized)", "RegisterPythonConversions();"),
            "the conversions must be registered whoever brought the interpreter up");
        Assert.Contains("GetMethod(\"RegisterConversions\"", CSharpSource.CPythonEngine, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>PythonEngine.Initialize</c> has to run inside the <c>CrtLocale</c> scope so the CPython
    /// locale switch never reaches Revit (pyRevit#4074). The behaviour itself is covered by
    /// <see cref="CPythonInterpreterLifecycleTests.Initializing_UnderACrtLocaleScope_LeavesLcCtypeUntouched"/>;
    /// this keeps the engine from dropping the scope.
    /// </summary>
    [Fact]
    public void InterpreterInitialize_RunsInsideACrtLocaleScope() {
        string body = CSharpSource.MemberBody(
            CSharpSource.CPythonEngine, "public override void Start(ref ScriptRuntime runtime)");

        Assert.True(
            CSharpSource.IsInBlockOf(
                body, "using (CrtLocale.Preserve(CrtLocale.LcCtype))", "PythonEngine.Initialize()"),
            "PythonEngine.Initialize() must run inside using (CrtLocale.Preserve(CrtLocale.LcCtype))");
    }

    /// <summary>
    /// A DesktopConnector load failure can cut <c>PythonEngine.Initialize</c> short after the
    /// runtime is marked initialized, leaving <c>clr</c> without <c>_available_namespaces</c>
    /// (pyRevit#4110). The engine must repair the module in that catch, with the
    /// <c>clr.AddReference</c> call whose sync
    /// <see cref="CPythonInterpreterLifecycleTests.ClrAddReference_RestoresTheNamespaceSyncAPartialInitSkipped"/>
    /// pins, and must not let the repair throw.
    /// </summary>
    [Fact]
    [Trait("Purpose", "Regression")]
    public void PartialInit_AfterADesktopConnectorFailure_ResyncsTheClrModule() {
        string start = CSharpSource.MemberBody(
            CSharpSource.CPythonEngine, "public override void Start(ref ScriptRuntime runtime)");
        string resync = CSharpSource.MemberBody(
            CSharpSource.CPythonEngine, "private static void CompleteClrModuleSync()");

        Assert.True(
            CSharpSource.IsInBlockOf(start, "if (!PythonEngine.IsInitialized)", "CompleteClrModuleSync();"),
            "the clr re-sync must stay inside the interpreter bring-up");
        Assert.True(
            CSharpSource.IsInBlockOf(start, "catch (Exception ex) when (", "CompleteClrModuleSync();"),
            "the clr re-sync must run in the DesktopConnector catch");
        Assert.Contains("clr.AddReference('System')", CSharpSource.CPythonEngine, StringComparison.Ordinal);
        Assert.True(
            CSharpSource.IsInBlockOf(resync, "try", "PythonEngine.Exec("),
            "the re-sync must not throw out of the engine start");
        Assert.True(
            CSharpSource.IsInBlockOf(resync, "try", "Py.Import("),
            "reading the clr module back must not throw out of the engine start");
    }

    /// <summary>
    /// A script that exits on purpose gets the result code IronPython gives it, and writes no
    /// traceback (pyRevit#4577). Which exceptions count is covered by
    /// <see cref="CPythonInterpreterLifecycleTests.ScriptsThatExit_AreToldApartFromScriptsThatFail"/>.
    /// </summary>
    [Fact]
    [Trait("Purpose", "Regression")]
    public void Execute_WhenTheScriptExits_ReportsAnExitInsteadOfAnError() {
        string body = CSharpSource.MemberBody(
            CSharpSource.CPythonEngine, "public override int Execute(ref ScriptRuntime runtime)");

        const string exit = "catch (PythonException cpyex) when (CPythonExit.IsSystemExit(cpyex))";
        Assert.True(
            CSharpSource.IsInBlockOf(body, exit, "result = ScriptExecutorResultCodes.SysExited;"),
            "SystemExit must end the script with the SysExited result code");
        Assert.False(
            CSharpSource.IsInBlockOf(body, exit, "WriteError("),
            "SystemExit must not write a traceback");
    }
}
