using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;

// cpython
using Python.Runtime;
using CpyRuntime = Python.Runtime.Runtime;

using pyRevitLabs.Common;
using pyRevitLabs.Common.Extensions;
using pyRevitLabs.Json;
using pyRevitLabs.NLog;
using pyRevitLabs.PyRevit;

namespace PyRevitLabs.PyRevit.Runtime {
    public class CPythonEngineConfigs : ScriptEngineConfigs {
        public bool clean = false;
    }

    /// <summary>
    /// Runs <c>#! python3</c> commands on the process-wide CPython interpreter via pythonnet.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The interpreter and its pythonnet metatype are a process-wide singleton that outlives the
    /// engine object: a Reload drops the engine from the session cache and the next CPython command
    /// re-attaches to the still-running interpreter instead of starting a new one. See
    /// <see cref="Shutdown"/> for why the interpreter is never torn down mid-session.
    /// </para>
    /// <para>
    /// Invariant: <see cref="PythonEngine.Initialize"/> is only ever called on the first CPython
    /// command of the Revit process. Everything pythonnet treats as initialize-only configuration
    /// (<see cref="CpyRuntime.PythonDLL"/>, <see cref="PythonEngine.ProgramName"/>) must stay
    /// behind the same guard, because pythonnet rejects those assignments once the runtime is up.
    /// </para>
    /// <para>
    /// Invariant: <see cref="PythonEngine.Initialize"/> runs inside a <see cref="CrtLocale"/> scope
    /// for <c>LC_CTYPE</c>. CPython switches that process-wide CRT category to the user locale while
    /// initializing, and Revit's own code misbehaves once it has moved off <c>C</c> (pyRevit#4074).
    /// </para>
    /// <para>
    /// Consequence: the <c>clean</c> engine config yields a fresh engine object but not a fresh
    /// interpreter, so <c>sys.modules</c> entries imported before a Reload survive it, as do the
    /// CLR type wrappers the metatype holds for the pre-Reload runtime assembly.
    /// </para>
    /// </remarks>
    public class CPythonEngine : ScriptEngine {
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();

        public CPythonEngineConfigs ExecEngineConfigs = new CPythonEngineConfigs();
        private List<string> _sysPaths = new List<string>();

        private const string InterpreterSearchPathsKey = "PyRevitCPythonInterpreterSearchPaths";

        private const string FormsBindingAssemblyName = "pyRevitLabs.PyRevit.Forms.Binding";

        private static bool _pythonConversionsRegistered;
        private static bool _pythonConversionFailureLogged;

        public override void Init(ref ScriptRuntime runtime) {
            base.Init(ref runtime);

            try {
                ExecEngineConfigs = JsonConvert.DeserializeObject<CPythonEngineConfigs>(
                    runtime.ScriptRuntimeConfigs.EngineConfigs
                ) ?? ExecEngineConfigs;
            }
            catch { }

            // If the user is asking to refresh the cached engine for the command,
            UseNewEngine = ExecEngineConfigs.clean || runtime.ScriptRuntimeConfigs.RefreshEngine;
        }

        /// <summary>
        /// Prepares the interpreter for one script run: registers conversions, then points
        /// <c>sys.stdout</c>, <c>sys.argv</c> and <c>sys.path</c> at this run.
        /// </summary>
        /// <remarks>
        /// Invariant: the <c>Setup*</c> calls run inside <c>Py.GIL()</c>. pythonnet releases the GIL
        /// around .NET calls, so a start reached from a CPython script's callback (a hook, an
        /// <c>Idling</c> handler, a nested command) would otherwise touch <c>sys</c> without it and
        /// crash Revit. Nothing that can block runs while it is held.
        /// <para>
        /// Invariant: a cached engine sets the interpreter up again while it is not up, which is the
        /// case after a start that failed before it came up. Skipping that would hand pythonnet no
        /// Python DLL, and pythonnet then binds to any Python DLL another add-in loaded.
        /// </para>
        /// </remarks>
        public override void Start(ref ScriptRuntime runtime) {
            // if this is the first run
            if (!RecoveredFromCache || !PythonEngine.IsInitialized) {
                if (!PythonEngine.IsInitialized) {
                    // load Python DLL
                    CpyRuntime.PythonDLL = PythonDllLoader.Prepare(GetPythonDll(runtime));
                    // initialize
                    PythonEngine.ProgramName = "pyrevit";
                    try {
                        using (CrtLocale.Preserve(CrtLocale.LcCtype)) {
                            PythonEngine.Initialize();
                        }
                    }
                    catch (Exception ex) when (
                        ex.ToString().IndexOf("DesktopConnector", StringComparison.OrdinalIgnoreCase) >= 0) {
                        // Pythonnet scans all AppDomain assemblies during Initialize().
                        // If a Revit document was opened, ADC assemblies are loaded but
                        // DesktopConnectorInterop may be missing (ADC not installed).
                        // Pythonnet may still have initialized successfully despite this.
                        logger.Warn(ex, "CPython init encountered missing DesktopConnector assembly: {0}", ex.Message);
                        if (!PythonEngine.IsInitialized) {
                            throw new Exception(
                                "CPython engine failed to initialize. "
                                + "DesktopConnectorInterop assembly could not be loaded. "
                                + "Install Autodesk Desktop Connector or retry before opening a document.",
                                ex);
                        }
                        CompleteClrModuleSync();
                    }
                }
                else {
                    logger.Debug(
                        "CPython engine {0} re-attaching to the interpreter already up in this process.",
                        Id
                        );
                    WarnOnPythonVersionChange(ref runtime);
                }
                // if this is a new engine, save the syspaths
                StoreSearchPaths();
            }

            RegisterPythonConversions();

            using (Py.GIL()) {
                SetupStreams(ref runtime);
                SetupCaching(ref runtime);
                SetupSearchPaths(ref runtime);
                SetupArguments(ref runtime);
            }
        }

        /// <summary>
        /// Repeats the <c>clr</c> module sync that an interrupted <see cref="PythonEngine.Initialize"/>
        /// skipped, so CLR namespaces import on the first CPython command (pyRevit#4110).
        /// </summary>
        /// <remarks>
        /// pythonnet marks the runtime initialized before it copies <c>_available_namespaces</c>
        /// onto the <c>clr</c> module. When an assembly fails to load past that point, as Revit's
        /// <c>AcDbMgd</c> does without <c>DesktopConnectorInterop</c>, every later
        /// <c>import System</c> fails until something calls <c>clr.AddReference</c>, which re-runs
        /// that sync. Failures are logged, never thrown: the engine still serves scripts that
        /// import no CLR namespace.
        /// </remarks>
        private static void CompleteClrModuleSync() {
            using (Py.GIL()) {
                try {
                    PythonEngine.Exec("import clr\nclr.AddReference('System')");
                    using (var clrModule = Py.Import("clr")) {
                        if (!clrModule.HasAttr("_available_namespaces")) {
                            logger.Error("CPython clr module has no _available_namespaces; CLR imports will fail.");
                        }
                    }
                }
                catch (Exception ex) {
                    logger.Warn(ex, "CPython engine could not re-sync the clr module after a partial init.");
                }
            }
        }

        /// <summary>
        /// Installs the <c>PythonBinding</c> conversions before the first script runs, so how a
        /// Python list or object converts to a CLR argument never depends on whether an earlier
        /// command imported <c>pyrevit.forms</c>.
        /// </summary>
        /// <remarks>
        /// Uses the forms binding assembly already loaded in the process if there is one, as
        /// <c>clr.AddReference</c> would, so scripts and the engine share the same registration.
        /// Registered once per runtime assembly. A failure is logged once with its exception and retried on
        /// the next engine start; until then <c>pyrevit.forms</c> registers them on import.
        /// </remarks>
        private static void RegisterPythonConversions() {
            if (_pythonConversionsRegistered)
                return;
            try {
                var assembly = AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(loaded => loaded.GetName().Name == FormsBindingAssemblyName)
                    ?? Assembly.LoadFrom(Path.Combine(
                        Path.GetDirectoryName(typeof(PyRevitConsts).Assembly.Location),
                        FormsBindingAssemblyName + ".dll"));
                assembly
                    .GetType("PyRevitLabs.PyRevit.Forms.Binding.PythonBinding", throwOnError: true)
                    .GetMethod("RegisterConversions", BindingFlags.Public | BindingFlags.Static)
                    .Invoke(null, null);
                _pythonConversionsRegistered = true;
            }
            catch (Exception ex) {
                if (!_pythonConversionFailureLogged) {
                    _pythonConversionFailureLogged = true;
                    logger.Warn(ex, "CPython engine could not register the forms binding conversions.");
                }
            }
        }

        public override int Execute(ref ScriptRuntime runtime) {
            int result = ScriptExecutorResultCodes.Succeeded;

            using (Py.GIL()) {
                // read script
                var scriptContents = File.ReadAllText(runtime.ScriptSourceFile, encoding: System.Text.Encoding.UTF8);

                // create new scope and set globals
                var scope = Py.CreateScope("__main__");
                scope.Set("__file__", runtime.ScriptSourceFile);
                // set up builtins
                SetupBuiltins(ref runtime, scope);
                // execute
                try {
                    scope.Exec(scriptContents);
                }
                catch (PythonException cpyex) when (CPythonExit.IsSystemExit(cpyex)) {
                    result = ScriptExecutorResultCodes.SysExited;
                }
                catch (PythonException cpyex) {
                    string cleanedPyTraceback = string.Empty;
                    string pyNetTraceback = string.Empty;
                    if (cpyex.StackTrace != null && cpyex.StackTrace != string.Empty) {
                        var traceBackParts = cpyex.StackTrace.Split(']');
                        int nextIdx = 0;
                        // if stack trace contains file info, clean it up
                        if (traceBackParts.Count() == 2) {
                            nextIdx = 1;
                            string pyTraceback = traceBackParts[0].Trim() + "]";
                            cleanedPyTraceback = string.Empty;
                            foreach (string tbLine in pyTraceback.ConvertFromTomlListString()) {
                                if (tbLine.Contains("File \"<string>\"")) {
                                    var fixedTbLine = tbLine.Replace("File \"<string>\"", string.Format("File \"{0}\"", runtime.ScriptSourceFile));
                                    cleanedPyTraceback += fixedTbLine;
                                    var lineNo = new Regex(@"\,\sline\s(?<lineno>\d+)\,").Match(tbLine).Groups["lineno"].Value;
                                    cleanedPyTraceback += scriptContents.Split('\n')[int.Parse(lineNo.Trim()) - 1] + "\n";
                                }
                                else {
                                    cleanedPyTraceback += tbLine;
                                }
                            }
                        }
                        // grab the dotnet cpython stack trace
                        pyNetTraceback = traceBackParts[nextIdx].Trim();
                    }

                    string traceMessage = string.Join(
                        "\n",
                        cpyex.Message,
                        cleanedPyTraceback,
                        cpyex.Source,
                        pyNetTraceback
                        );

                    // Print all errors to stdout and return cancelled to Revit.
                    // This is to avoid getting window prompts from Revit.
                    // Those pop ups are small and errors are hard to read.
                    traceMessage = traceMessage.NormalizeNewLine();
                    runtime.TraceMessage = traceMessage;
                    runtime.OutputStream.WriteError(traceMessage, ScriptEngineType.CPython);
                    result = ScriptExecutorResultCodes.ExecutionException;
                }
                catch (Exception ex) {
                    runtime.OutputStream.WriteError(ex.Message, ScriptEngineType.CPython);
                    result = ScriptExecutorResultCodes.ExecutionException;
                }
                finally {
                    // remove scope
                    scope.Dispose();
                }
            }

            return result;
        }

        public override void Stop(ref ScriptRuntime runtime) {
        }

        /// <summary>
        /// Releases the engine back to the session cache, on Reload or on Refresh Engine.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The CPython interpreter is deliberately left running. pythonnet's
        /// <c>PythonEngine.Shutdown</c> is a soft shutdown: it disposes the CLR metatype, import
        /// hook and managed type wrappers while the interpreter stays alive, and stashes that state
        /// as a <c>BinaryFormatter</c> blob in <c>sys.clr_data</c> for the next
        /// <c>PythonEngine.Initialize</c> to read back. Reload duplicates assemblies into Revit's
        /// assembly load context, so deserializing that blob fails with "Invalid BinaryFormatter
        /// stream" and leaves pythonnet flagged as initialized but missing the metatype it skipped
        /// re-creating, wedging every later CPython command for the rest of the Revit session.
        /// </para>
        /// <para>
        /// Leaving the interpreter up skips the stash entirely, so post-Reload commands reuse the
        /// live runtime. Final process shutdown is unaffected: pythonnet subscribes to
        /// <see cref="AppDomain"/>'s process-exit notification on initialize and tears the runtime
        /// down there with <c>Runtime.ProcessIsTerminating</c> set, so nothing is stashed at Revit
        /// exit. That hook is also the reason this path must not call
        /// <c>PythonEngine.Shutdown</c>: doing so unsubscribes it.
        /// </para>
        /// <para>
        /// Invariant: never call <c>PythonEngine.Shutdown</c> from this path. It is the single
        /// funnel for both Reload (<c>ScriptEngineManager.ClearEngines</c>) and Refresh Engine
        /// (<c>ScriptEngineManager.SetCachedEngine</c>), so a single call here would break every
        /// post-Reload CPython command, not just the reloaded one.
        /// </para>
        /// </remarks>
        public override void Shutdown() {
            CleanupBuiltins();
            CleanupStreams();
            logger.Debug(
                "CPython engine {0} released; interpreter left up for the lifetime of the Revit process.",
                Id
                );
        }

        private void SetupBuiltins(ref ScriptRuntime runtime, PyModule module) {
            var builtins = new PyDict(module.Variables()["__builtins__"]);

            foreach (var variable in ScriptBuiltins.CreateRuntimeVariables(
                runtime, RecoveredFromCache, TypeId)) {
                SetVariable(builtins, variable.Key, variable.Value);
                module.Set(variable.Key, variable.Value);
            }

            foreach (var variable in ScriptBuiltins.FilterUserVariables(runtime.ScriptRuntimeConfigs?.Variables))
                SetVariable(builtins, variable.Key, variable.Value);

            module.SetBuiltins(builtins);
        }

        private void SetupStreams(ref ScriptRuntime runtime) {
            // set output stream
            PyObject sys = PyModule.Import("sys");
            var baseStream = PyObject.FromManagedObject(runtime.OutputStream);
            sys.SetAttr("stdout", baseStream);
            sys.SetAttr("stdin", baseStream);
            sys.SetAttr("stderr", baseStream);
        }

        private void SetupCaching(ref ScriptRuntime runtime) {
            // set output stream
            PyObject sys = PyModule.Import("sys");
            // dont write bytecode (__pycache__)
            // https://docs.python.org/3.7/library/sys.html?highlight=pythondontwritebytecode#sys.dont_write_bytecode
            sys.SetAttr("dont_write_bytecode", PyObject.FromManagedObject(true));
        }

        private void SetupSearchPaths(ref ScriptRuntime runtime) {
            // set sys paths
            PyList sysPaths = RestoreSearchPaths();

            // manually add each path in PYTHONPATH since we are overwriting the sys paths
            var pythonPath = Environment.GetEnvironmentVariable("PYTHONPATH");
            if (!string.IsNullOrEmpty(pythonPath)) {
                var paths = pythonPath.Split(Path.PathSeparator);
                foreach (var path in paths) {
                    if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path)) {
                        sysPaths.Append(new PyString(path));
                    }
                }
            }

            // now add the search paths for the script bundle
            foreach (string searchPath in runtime.ScriptRuntimeConfigs.SearchPaths) {
                sysPaths.Append(new PyString(searchPath));
            }
        }

        private void SetupArguments(ref ScriptRuntime runtime) {
            // setup arguments (sets sys.argv)
            PyObject sys = PyModule.Import("sys");

            var pythonArgv = new PyList();

            // for python make sure the first argument is the script
            var scriptSourceStr = new PyString(runtime.ScriptSourceFile);
            pythonArgv.Append(scriptSourceStr);

            // add the rest of the args
            foreach (string arg in runtime.ScriptRuntimeConfigs.Arguments) {
                var argStr = new PyString(arg);
                pythonArgv.Append(argStr);
            }

            sys.SetAttr("argv", pythonArgv);
        }

        private void CleanupBuiltins() {

        }

        private void CleanupStreams() {

        }

        /// <summary>
        /// Warn when the configured CPython version is not the one this process is running.
        /// </summary>
        /// <remarks>
        /// The interpreter is initialized once per process, so a version change only takes effect
        /// after Revit restarts. Silently keeping the old interpreter would run every tool on a
        /// version the user no longer asked for.
        /// </remarks>
        private void WarnOnPythonVersionChange(ref ScriptRuntime runtime) {
            string configured = null;
            try {
                configured = GetPythonDll(runtime);
                if (!string.IsNullOrEmpty(CpyRuntime.PythonDLL)
                        && !PythonDllLoader.Matches(configured, CpyRuntime.PythonDLL)) {
                    logger.Warn(
                        "CPython is configured for \"{0}\" but this Revit process is running \"{1}\". "
                            + "The change takes effect the next time Revit starts.",
                        configured, CpyRuntime.PythonDLL);
                }
            }
            catch (Exception ex) {
                logger.Warn(ex, "Could not resolve the configured CPython version \"{0}\"; this process keeps running the interpreter it started with", configured);
            }
        }

        /// <summary>
        /// The interpreter's own <c>sys.path</c>, captured once and kept where a session reload
        /// cannot replace it.
        /// </summary>
        /// <remarks>
        /// A reload brings a new copy of this assembly, so a field or a static on it starts empty
        /// while the interpreter it describes keeps running. The baseline therefore lives in
        /// AppDomain data, which every copy of this assembly reads and writes alike; capturing it
        /// per engine would snapshot the live <c>sys.path</c> and let each session inherit the
        /// previous one's bundle paths.
        /// </remarks>
        private static List<string> InterpreterSearchPaths {
            get { return AppDomain.CurrentDomain.GetData(InterpreterSearchPathsKey) as List<string>; }
            set { AppDomain.CurrentDomain.SetData(InterpreterSearchPathsKey, value); }
        }

        private void StoreSearchPaths() {
            var baseline = InterpreterSearchPaths;
            if (baseline == null) {
                baseline = new List<string>();
                foreach (var path in GetSysPaths()) {
                    baseline.Add(path.As<string>());
                }

                InterpreterSearchPaths = baseline;
            }

            _sysPaths = new List<string>(baseline);
        }

        private PyList RestoreSearchPaths() {
            var newList = new PyList();
            foreach (var searchPath in _sysPaths) {
                newList.Append(new PyString(searchPath));
            }
            SetSysPaths(newList);
            return newList;
        }

        private PyList GetSysPaths() {
            // set sys paths
            PyObject sys = PyModule.Import("sys");
            PyObject sysPathsObj = sys.GetAttr("path");
            return PyList.AsList(sysPathsObj);
        }

        private void SetSysPaths(PyList sysPaths) {
            PyObject sys = PyModule.Import("sys");
            sys.SetAttr("path", sysPaths);
        }

        private static void SetVariable(PyDict container, string key, object value) {
            container.SetItem(key.ToPython(), value.ToPython());
        }

        private string GetPythonDll(ScriptRuntime runtime) {
            // PyRevitConfigs.GetCPythonEngineVersion()
            var engineVersion = new PyRevitEngineVersion(int.Parse(runtime.EngineVersion));
            var clonePath = ResolveEngineClonePath(int.Parse(runtime.App.VersionNumber))
                ?? throw new PyRevitException("Cannot resolve the CPython engine: pyRevit is not attached to this Revit version, and the running clone could not be found.");
            var engine = PyRevitClone.GetCPythonEngine(clonePath, engineVersion);
            var dllPath = engine.AssemblyPath;
            if (!File.Exists(dllPath)) {
                throw new Exception(string.Format("Python DLL not found at {0}", dllPath));
            }
            return dllPath;
        }

        /// <summary>
        /// Returns the clone whose CPython engines this session uses: the one attached to
        /// <paramref name="revitYear"/>, or else the clone this runtime was loaded from, so a
        /// session pyRevit isn't attached to (for example one loaded from a hand-installed
        /// manifest) can still run CPython. Null when neither resolves.
        /// </summary>
        internal static string ResolveEngineClonePath(int revitYear) {
            var attached = PyRevitAttachments.GetAttachedCached(revitYear)?.Clone?.ClonePath;
            return !string.IsNullOrEmpty(attached) ? attached : FindLoadedClonePath();
        }

        private static string FindLoadedClonePath() {
            const int maxLevels = 4;
            var location = typeof(CPythonEngine).Assembly.Location;
            if (string.IsNullOrEmpty(location))
                return null;
            var directory = Path.GetDirectoryName(location);
            for (var level = 0; level < maxLevels && !string.IsNullOrEmpty(directory); level++) {
                if (PyRevitClone.GetPyRevitFilePath(directory) != null)
                    return directory;
                directory = Path.GetDirectoryName(directory);
            }
            return null;
        }
    }
}
