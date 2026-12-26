namespace PyRevitLabs.PyRevit.Runtime.CPython.Tests;

/// <summary>
/// Pins the pythonnet behaviour <c>CPythonEngine</c> depends on, so a pythonnet upgrade that breaks
/// the interpreter-across-Reload contract fails here instead of in a Revit session.
/// </summary>
/// <remarks>
/// The engine only reaches the interpreter through the public pythonnet API, so these are the
/// strongest assertions available without a live Revit session. The pyRevit-side halves of the
/// contract are asserted in <see cref="CPythonEngineSourceTests"/>.
/// </remarks>
[Trait("Environment", "HostFree")]
[Trait("Level", "Integration")]
public class CPythonInterpreterLifecycleTests {
    /// <summary>
    /// A Reload drops the engine from the session cache and the next CPython command re-attaches:
    /// <c>CPythonEngine.Start</c> finds <c>PythonEngine.IsInitialized</c> already true, skips the
    /// guarded bring-up, and runs the script on the live interpreter. This walks that re-attach
    /// loop and requires the interpreter to keep its state, so a shutdown creeping back into the
    /// reload path would surface as lost state rather than as a silently broken engine.
    /// </summary>
    [Fact]
    public void ReattachingAcrossReloads_KeepsTheInterpreterUpAndItsState() {
        InterpreterLifecycleRecord record = InterpreterLifecycleProbe.Record;

        Assert.True(record.BroughtUp);
        Assert.Empty(record.ReattachFailures);
        Assert.Equal(InterpreterLifecycleProbe.ReattachCount + 1, record.MarkerAfterReattaches);
    }

    /// <summary>
    /// pythonnet caches the CLR type generated for a Python class that derives from a CLR type,
    /// so repeated commands reuse it instead of colliding. A redefinition with the same shape must
    /// reuse the cached type, while one that adds an explicit <c>clr.clrmethod</c> must get a fresh
    /// type that exposes it rather than the stale cached one.
    /// </summary>
    [Fact]
    public void RedefiningADerivedClass_ReusesItsTypeUnlessExplicitMembersChange() {
        string? record = InterpreterLifecycleProbe.Record.DerivedTypeRedefinition;

        Assert.Equal("True|False|True|False", record);
    }

    /// <summary>
    /// The generated CLR type keeps the Python class's visible name, so it stays importable from
    /// its <c>__namespace__</c> even when it derives from interfaces or generic types. Properties
    /// that differ only in having a setter, and classes placed in different <c>__assembly__</c>
    /// values, are different shapes and must not share a cached type.
    /// </summary>
    [Fact]
    public void DerivedClassTypes_KeepTheirNameAndSeparateEveryShape() {
        string? record = InterpreterLifecycleProbe.Record.DerivedTypeShapes;

        Assert.Equal(
            "pyrevit.tests.naming.NamedProbe|True|pyrevit.tests.naming.GenericProbe|False|True|pyrevit.tests.first|pyrevit.tests.second",
            record);
    }

    /// <summary>
    /// A Python class that only implements CLR interfaces needs no <c>__namespace__</c>, as under
    /// IronPython: pythonnet generates its CLR type, so CLR callers reach its Python methods, and
    /// redefining it with the same shape, as a re-run command does, reuses that type. Members an
    /// interface inherits from its base interfaces are implemented too, as Revit's
    /// <c>IDirectContext3DServer</c> requires for <c>IExternalServer.GetServerId</c>.
    /// </summary>
    [Fact]
    public void ImplementingAnInterface_WithoutANamespace_GeneratesAReusableType() {
        string? record = InterpreterLifecycleProbe.Record.ImplicitInterfaceTypes;

        Assert.Equal("True|7|7|3|False|base+derived", record);
    }

    /// <summary>
    /// A class whose CLR type pythonnet generates still runs the class-creation protocol of
    /// <c>type.__new__</c>, with or without a <c>__namespace__</c>: descriptors such as
    /// <c>functools.cached_property</c> receive <c>__set_name__</c>, and the parent's
    /// <c>__init_subclass__</c> runs with the class keywords.
    /// </summary>
    [Fact]
    public void GeneratedClassTypes_RunTheClassCreationProtocol() {
        string? record = InterpreterLifecycleProbe.Record.ClassCreationHooks;

        Assert.Equal("10|9|HookedChild|HookedChild:child|cached", record);
    }

    /// <summary>
    /// Every CPython command runs as <c>__main__</c>, so an interface-only class's generated type
    /// is keyed by the file that defines it too: same-named classes from two scripts get their own
    /// types, and instances .NET creates run their own script's Python, while re-running one script
    /// still reuses its type.
    /// </summary>
    [Fact]
    public void InterfaceOnlyClassesFromDifferentScripts_NeverShareAType() {
        string? record = InterpreterLifecycleProbe.Record.DefinitionSites;

        Assert.Equal("False|True|1|2", record);
    }

    /// <summary>
    /// The <c>__namespace__</c> rule for classes that implement .NET interfaces (issue 4449): a
    /// per-run value such as a base64 execution id, with <c>+</c> and <c>/</c> in it, generates a
    /// new CLR type on every run without a duplicate-name error, a literal value reuses its type,
    /// and a class that derives from a .NET class reaches .NET callers with its overrides only
    /// when it sets <c>__namespace__</c>.
    /// </summary>
    [Fact]
    [Trait("Purpose", "Regression")]
    public void NamespaceRules_MatchTheDocumentedBehavior() {
        string? record = InterpreterLifecycleProbe.Record.NamespaceRules;

        Assert.Equal("False|True|System.ComponentModel.Component|python override", record);
    }

    /// <summary>
    /// pythonnet asks codecs whether they can decode outside its registry lock, so a codec that
    /// runs Python, and with it lets the GIL go, cannot deadlock against another thread that holds
    /// the GIL and converts a value of its own.
    /// </summary>
    [Fact]
    public void CodecLookup_LetsOtherThreadsConvertWhileACodecRuns() {
        Assert.True(InterpreterLifecycleProbe.Record.DecoderLookupLetOtherThreadsConvert);
    }

    /// <summary>
    /// Like IronPython, a <see cref="bool"/> or <see cref="Nullable{Boolean}"/> property, field,
    /// parameter or delegate return accepts any Python value by truthiness, while <c>None</c> stays
    /// null for <see cref="Nullable{Boolean}"/>. A <see cref="bool"/> overload never wins over one
    /// that takes the value itself.
    /// </summary>
    [Fact]
    public void BooleanTargets_AcceptPythonTruthiness_WithoutStealingOverloads() {
        string? record = InterpreterLifecycleProbe.Record.TruthyBooleans;

        Assert.Equal("True|False|False|True|False|None|False|True|object|bool|True|False|True|False", record);
    }

    /// <summary>
    /// CPython reserves -1 as the <c>tp_hash</c> error value, so a CLR object whose
    /// <c>GetHashCode()</c> returns -1 must hash to -2 instead of raising <c>SystemError</c>
    /// (issue 4178), and stay usable as a dictionary key. Hashing a bound method or event of such an
    /// object goes through <c>MethodBinding</c> and <c>EventBinding</c>, which hash their target
    /// first, and must neither fail nor change between calls.
    /// </summary>
    [Fact]
    [Trait("Purpose", "Regression")]
    public void ClrObjectsHashingToMinusOne_HashToMinusTwo() {
        string? record = InterpreterLifecycleProbe.Record.MinusOneHashCodes;

        Assert.Equal("-2|1|True|True", record);
    }

    /// <summary>
    /// <c>script.exit()</c> and <c>forms.alert(..., exitscript=True)</c> raise <c>SystemExit</c>,
    /// which ends the script on purpose and is no failure (pyRevit#4577). Subclasses count, as they
    /// do for Python itself; other exceptions, also those that only mention the name, don't.
    /// </summary>
    [Theory]
    [Trait("Purpose", "Regression")]
    [InlineData("import sys; sys.exit()", true)]
    [InlineData("import sys; sys.exit(3)", true)]
    [InlineData("import sys; sys.exit('No sheet')", true)]
    [InlineData("raise type('Stop', (SystemExit,), {})()", true)]
    [InlineData("raise ValueError('SystemExit')", false)]
    [InlineData("raise KeyboardInterrupt()", false)]
    [InlineData("pass", null)]
    public void ScriptsThatExit_AreToldApartFromScriptsThatFail(string script, bool? exits) {
        Assert.Equal(exits, InterpreterLifecycleProbe.Record.ScriptExits[script]);
    }

    /// <summary>
    /// When <c>PythonEngine.Initialize</c> is cut short after the runtime is marked initialized,
    /// the <c>clr</c> module never receives <c>_available_namespaces</c> and every CLR namespace
    /// import fails (pyRevit#4110). <c>CPythonEngine</c> repairs it with
    /// <c>clr.AddReference</c>, so pythonnet must keep re-running that sync on every call.
    /// </summary>
    [Fact]
    [Trait("Purpose", "Regression")]
    public void ClrAddReference_RestoresTheNamespaceSyncAPartialInitSkipped() {
        string? record = InterpreterLifecycleProbe.Record.ClrModuleResync;

        Assert.Equal("AttributeError|True|Timer", record);
    }

    /// <summary>
    /// <c>CPythonEngine.Start</c> must only assign <c>Runtime.PythonDLL</c> while the runtime is
    /// down, because pythonnet rejects the assignment afterwards. Hoisting those initialize-only
    /// settings back out of the guard would make the first CPython command after a Reload fail with
    /// an <see cref="InvalidOperationException"/> instead of a real error.
    /// </summary>
    [Fact]
    public void AssigningPythonDll_OnceTheInterpreterIsUp_IsRejected() {
        Exception? failure = InterpreterLifecycleProbe.Record.PythonDllReassignment;

        Assert.NotNull(failure);
        Assert.IsType<InvalidOperationException>(failure);
    }

    /// <summary>
    /// Why the engine must never call <c>PythonEngine.Shutdown</c> at Reload time. Shutdown is a
    /// soft shutdown that stashes the CLR metatype state as a <c>BinaryFormatter</c> blob in the
    /// still-running interpreter, and on this target framework the stash itself throws because
    /// <c>BinaryFormatter</c> is gone. The teardown has already advanced past its own bookkeeping
    /// by then, so the engine keeps reporting itself initialized and every later
    /// <c>Initialize</c> silently no-ops: the permanent wedge reported in pyRevit#3510. On a
    /// framework where the stash does serialize, the same call instead leaves a blob that Revit's
    /// duplicated assembly load context cannot deserialize, which fails the same way.
    /// </summary>
    [Fact]
    public void Shutdown_Failing_LeavesTheEngineFlagSetSoLaterInitializesNoOp() {
        InterpreterLifecycleRecord record = InterpreterLifecycleProbe.Record;

        Assert.NotNull(record.Shutdown);
        Assert.Contains("BinaryFormatter", record.Shutdown.Message, StringComparison.Ordinal);
        Assert.True(
            record.IsInitializedAfterShutdown,
            "expected the engine to still report as initialized after Shutdown threw");
    }

    /// <summary>
    /// Regression for pyRevit#4074. CPython moves the process-wide CRT <c>LC_CTYPE</c> off
    /// <c>C</c> while initializing, and Revit then reports a healthy workshared central model as
    /// corrupt on Synchronize with Central. Bringing the interpreter up under a
    /// <see cref="CrtLocale"/> scope, as <c>CPythonEngine.Start</c> does, must leave the locale as
    /// it was.
    /// </summary>
    [Fact]
    public void Initializing_UnderACrtLocaleScope_LeavesLcCtypeUntouched() {
        InterpreterLifecycleRecord record = InterpreterLifecycleProbe.Record;

        Assert.NotNull(record.LcCtypeBeforeInitialize);
        Assert.Equal(record.LcCtypeBeforeInitialize, record.LcCtypeAfterInitialize);
    }

    /// <summary>
    /// The scope must undo a real CPython locale change, not just a no-op: the interpreter is
    /// told to adopt the user locale, which differs from <c>C</c> on any Windows machine that has
    /// a regional format, and disposing the scope has to put the captured value back.
    /// </summary>
    [Fact]
    public void CrtLocaleScope_RestoresLcCtypeThatCPythonChanged() {
        InterpreterLifecycleRecord record = InterpreterLifecycleProbe.Record;

        Assert.NotEqual(record.LcCtypeBeforeUserLocaleAdoption, record.LcCtypeWhileAdoptingUserLocale);
        Assert.Equal(record.LcCtypeBeforeUserLocaleAdoption, record.LcCtypeAfterScope);
    }
}
