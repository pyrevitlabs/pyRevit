using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using IronPython.Runtime.Exceptions;
using IronPython.Compiler;
using Microsoft.Scripting;
using Microsoft.Scripting.Hosting;
using pyRevitAssemblyBuilder.UIManager;

namespace PyRevitLoader
{
    /// <summary>
    /// Executes ComboBox event handler scripts using IronPython directly.
    /// Supports: __cmb_on_change__, __cmb_dropdown_close__, __cmb_dropdown_open__
    /// </summary>
    /// <remarks>
    /// Note: all ComboBoxes share one engine, so they share <c>sys.path</c> and <c>sys.modules</c>.
    /// Each script run and handler call therefore enters its ComboBox's bundle of a
    /// <see cref="BundleModuleIsolation"/>: it starts from that ComboBox's own search paths and modules
    /// and hands them back when it ends. Two bundles can therefore ship <c>lib</c> modules with the same
    /// name, while pyRevit and the standard library are still imported once for all ComboBoxes.
    /// </remarks>
    public class ComboBoxExecutor
    {
        private readonly UIApplication _revit;
        private readonly Action<string> _logger;
        private ScriptEngine _engine;
        private ScriptExecutor _scriptExecutor;
        private string _pyrevitLibPath;
        private HashSet<string> _baseSearchPaths;
        private BundleModuleIsolation _isolation;
        private object _engineOps;
        private bool _released;
        private bool _sessionSlotClaimed;
        private readonly List<Action> _handlerDetachers = new List<Action>();
        private readonly List<ComboBox> _wiredComboBoxes = new List<ComboBox>();

        // Keep shared runtime objects alive once and keep per-combo references attached
        // to each ComboBox instance. This prevents event handler callables from being
        // garbage-collected while avoiding duplicate references for shared objects.
        private static readonly object _aliveReferencesLock = new object();
        private static readonly HashSet<object> _sharedAliveReferences = new HashSet<object>();
        private static readonly ConditionalWeakTable<ComboBox, List<object>> _comboBoxAliveReferences =
            new ConditionalWeakTable<ComboBox, List<object>>();

        private const string SessionSlotName = "ComboBoxExecutor";

        public ComboBoxExecutor(UIApplication uiApplication, Action<string> logger = null)
        {
            _revit = uiApplication;
            _logger = logger;
        }

        /// <summary>
        /// Releases the engine and event handlers that the previous session load's executor left
        /// behind, whether or not this session load creates an executor of its own.
        /// </summary>
        /// <param name="onError">Receives the failure of the previous release, if it threw.</param>
        /// <remarks>
        /// Called by reflection from <c>ComboBoxScriptInitializer</c> at the start of every
        /// session load; keep the name and signature.
        /// </remarks>
        public static void ReleasePreviousSession(Action<string> onError)
        {
            SessionResourceRegistry.Release(SessionSlotName, onError);
        }

        /// <summary>
        /// Why the last <see cref="ExecuteEventHandlerSetup"/> call failed; null when it did not.
        /// </summary>
        /// <remarks>
        /// Invariant: read by reflection from <c>ComboBoxScriptInitializer</c>; keep the name.
        /// </remarks>
        public string Message { get; private set; } = null;

        private void Log(string message)
        {
            _logger?.Invoke(message);
        }

        /// <summary>
        /// Ensures the IronPython engine is initialized. Called once, reused for all ComboBoxes.
        /// </summary>
        private LoggerStream _outputStream;

        private void EnsureEngineInitialized()
        {
            if (_engine != null)
                return;

            if (!_sessionSlotClaimed)
            {
                SessionResourceRegistry.Replace(SessionSlotName, ReleaseSessionResources, _logger);
                _sessionSlotClaimed = true;
            }

            Log("Initializing shared IronPython engine for ComboBoxes");
            _scriptExecutor = new ScriptExecutor(_revit, false);
            _engine = _scriptExecutor.CreateEngine();

            // Keep reference to prevent GC
            _outputStream = new LoggerStream(_logger);

            // Redirect runtime IO - this sets sys.stdout/sys.stderr via IronPython internals
            _engine.Runtime.IO.SetOutput(_outputStream, Encoding.UTF8);
            _engine.Runtime.IO.SetErrorOutput(_outputStream, Encoding.UTF8);

            // Cache base search paths
            _baseSearchPaths = new HashSet<string>(_engine.GetSearchPaths());
            _isolation = new BundleModuleIsolation(_engine, _logger);
        }

        /// <summary>
        /// Executes event handler setup for a ComboBox script file.
        /// </summary>
        /// <param name="scriptPath">Path to the Python script file.</param>
        /// <param name="context">The ComboBoxContext to pass to event handlers.</param>
        /// <param name="comboBox">The Revit ComboBox to wire event handlers to.</param>
        /// <param name="additionalSearchPaths">The bundle's ancestor <c>lib</c> folders and the installed library
        /// extensions' paths; they go before <c>pyrevitlib</c> and <c>site-packages</c>.</param>
        /// <returns>True if setup succeeded.</returns>
        /// <remarks>
        /// Note: all ComboBoxes share one engine, whose <c>sys.path</c> and <c>sys.modules</c> hold what
        /// the script or handler that ran last left there. The script and each wired handler therefore
        /// run as this ComboBox's bundle of a <see cref="BundleModuleIsolation"/>, so imports inside them
        /// find this bundle's <c>lib</c> folder and its own modules, and the paths and modules one
        /// handler adds stay for this ComboBox's later calls.
        /// </remarks>
        public bool ExecuteEventHandlerSetup(
            string scriptPath,
            ComboBoxContext context,
            ComboBox comboBox,
            IEnumerable<string> additionalSearchPaths = null)
        {
            Message = null;

            if (string.IsNullOrEmpty(scriptPath) || !File.Exists(scriptPath))
            {
                return true;
            }

            // Only process Python scripts
            if (!scriptPath.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (_released)
            {
                return true;
            }

            bool handlersWired = false;

            try
            {
                // Reuse the engine instead of creating new one each time
                EnsureEngineInitialized();

                // Create a fresh scope for this script (but reuse engine)
                RecursionLimitGuard.Reset(_engine);
                var scope = _scriptExecutor.SetupEnvironment(_engine);

                // Re-apply stdout/stderr redirect after SetupEnvironment
                // (SetupEnvironment may reset sys.stdout via embedded lib init)
                _engine.Runtime.IO.SetOutput(_outputStream, Encoding.UTF8);
                _engine.Runtime.IO.SetErrorOutput(_outputStream, Encoding.UTF8);

                // Setup search paths for this specific component
                SetupSearchPathsForComponent(_engine, context.directory, additionalSearchPaths);

                // Set __file__ variable
                scope.SetVariable("__file__", scriptPath);
                var bundle = _isolation.CreateBundle(context.name);

                // Execute the script file to define event handlers
                var script = _engine.CreateScriptSourceFromFile(scriptPath, Encoding.UTF8, SourceCodeKind.File);

                // Compile with proper options
                var compilerOptions = (PythonCompilerOptions)_engine.GetCompilerOptions(scope);
                compilerOptions.ModuleName = "__main__";
                compilerOptions.Module |= IronPython.Runtime.ModuleOptions.Initialize;

                var errors = new ErrorReporter();
                var compiled = script.Compile(compilerOptions, errors);
                if (compiled == null)
                {
                    Message = string.Join("\r\n", "Compilation failed:", string.Join("\r\n", errors.Errors.ToArray()));
                    Log(Message);
                    return false;
                }

                try
                {
                    using (_isolation.Enter(bundle))
                    {
                        script.Execute(scope);
                    }
                }
                catch (SystemExitException)
                {
                    return true;
                }
                catch (Exception ex)
                {
                    Message = $"Script execution error: {ex.Message}";
                    Log(Message);
                    return false;
                }

                // Check for event handlers
                bool hasOnChange = scope.ContainsVariable("__cmb_on_change__");
                bool hasDropdownClose = scope.ContainsVariable("__cmb_dropdown_close__");
                bool hasDropdownOpen = scope.ContainsVariable("__cmb_dropdown_open__");

                if (!hasOnChange && !hasDropdownClose && !hasDropdownOpen)
                {
                    Log($"No event handlers found in script for ComboBox '{context.name}'.");
                    return true;
                }

                Log($"Found event handlers for ComboBox '{context.name}', wiring up...");
                var ops = _engine.Operations;

                // Keep Python handler objects alive so GC doesn't collect them
                var handlerObjects = new List<object>();

                // Capture engine and output stream for use in event handler lambdas.
                // Event handlers fire later when sys.stdout may have been set to None
                // by session cleanup, so we restore it before each invocation.
                var engine = _engine;
                var outStream = _outputStream;
                var isolation = _isolation;

                // Wire up __cmb_on_change__ handler
                if (hasOnChange)
                {
                    var handler = scope.GetVariable("__cmb_on_change__");
                    if (handler != null)
                    {
                        handlerObjects.Add(handler);
                        EventHandler<ComboBoxCurrentChangedEventArgs> onChangeHandler = (sender, args) =>
                        {
                            try
                            {
                                // Restore stdout in case session cleanup set it to None
                                RecursionLimitGuard.Reset(engine);
                                engine.Runtime.IO.SetOutput(outStream, Encoding.UTF8);
                                using (isolation.Enter(bundle))
                                {
                                    ops.Invoke(handler, sender, args, context);
                                }
                            }
                            catch (Exception ex)
                            {
                                Log($"Error in __cmb_on_change__: {ex.Message}");
                            }
                        };
                        comboBox.CurrentChanged += onChangeHandler;
                        TrackHandler(comboBox, () => comboBox.CurrentChanged -= onChangeHandler);
                        Log("Wired __cmb_on_change__ handler");
                        handlersWired = true;
                    }
                }

                // Wire up __cmb_dropdown_close__ handler
                if (hasDropdownClose)
                {
                    var handler = scope.GetVariable("__cmb_dropdown_close__");
                    if (handler != null)
                    {
                        handlerObjects.Add(handler);
                        EventHandler<ComboBoxDropDownClosedEventArgs> dropdownCloseHandler = (sender, args) =>
                        {
                            try
                            {
                                RecursionLimitGuard.Reset(engine);
                                engine.Runtime.IO.SetOutput(outStream, Encoding.UTF8);
                                using (isolation.Enter(bundle))
                                {
                                    ops.Invoke(handler, sender, args, context);
                                }
                            }
                            catch (Exception ex)
                            {
                                Log($"Error in __cmb_dropdown_close__: {ex.Message}");
                            }
                        };
                        comboBox.DropDownClosed += dropdownCloseHandler;
                        TrackHandler(comboBox, () => comboBox.DropDownClosed -= dropdownCloseHandler);
                        Log("Wired __cmb_dropdown_close__ handler");
                        handlersWired = true;
                    }
                }

                // Wire up __cmb_dropdown_open__ handler
                if (hasDropdownOpen)
                {
                    var handler = scope.GetVariable("__cmb_dropdown_open__");
                    if (handler != null)
                    {
                        handlerObjects.Add(handler);
                        EventHandler<ComboBoxDropDownOpenedEventArgs> dropdownOpenHandler = (sender, args) =>
                        {
                            try
                            {
                                RecursionLimitGuard.Reset(engine);
                                engine.Runtime.IO.SetOutput(outStream, Encoding.UTF8);
                                using (isolation.Enter(bundle))
                                {
                                    ops.Invoke(handler, sender, args, context);
                                }
                            }
                            catch (Exception ex)
                            {
                                Log($"Error in __cmb_dropdown_open__: {ex.Message}");
                            }
                        };
                        comboBox.DropDownOpened += dropdownOpenHandler;
                        TrackHandler(comboBox, () => comboBox.DropDownOpened -= dropdownOpenHandler);
                        Log("Wired __cmb_dropdown_open__ handler");
                        handlersWired = true;
                    }
                }

                // Keep engine, scope, Python handler objects, and context alive.
                // This prevents GC from collecting the Python callables and
                // their parent scope, which would silently break event delivery.
                if (handlersWired)
                {
                    lock (_aliveReferencesLock)
                    {
                        _engineOps = ops;
                        _sharedAliveReferences.Add(_engine);
                        _sharedAliveReferences.Add(ops);
                        _sharedAliveReferences.Add(outStream);

                        if (!_comboBoxAliveReferences.TryGetValue(comboBox, out var comboAliveReferences))
                        {
                            comboAliveReferences = new List<object>();
                            _comboBoxAliveReferences.Add(comboBox, comboAliveReferences);
                        }

                        comboAliveReferences.Add(scope);
                        comboAliveReferences.Add(context);
                        comboAliveReferences.AddRange(handlerObjects);
                    }
                    Log($"Event handlers set up successfully for ComboBox '{context.name}'.");
                }

                return true;
            }
            catch (Exception ex)
            {
                Message = $"ComboBox executor error: {ex.Message}";
                Log(Message);
                return false;
            }
        }

        /// <summary>
        /// Detaches the handlers this executor wired, drops its references and shuts its engine down.
        /// Registered with <see cref="SessionResourceRegistry"/> so the next session load runs it.
        /// </summary>
        private void ReleaseSessionResources()
        {
            Log("Releasing ComboBox engine of the previous session");
            lock (_aliveReferencesLock)
            {
                _released = true;

                foreach (var detach in _handlerDetachers)
                {
                    try
                    {
                        detach();
                    }
                    catch (Exception ex)
                    {
                        Log($"Failed to detach ComboBox handler: {ex.Message}");
                    }
                }
                _handlerDetachers.Clear();

                foreach (var comboBox in _wiredComboBoxes)
                    _comboBoxAliveReferences.Remove(comboBox);
                _wiredComboBoxes.Clear();

                if (_engine != null)
                    _sharedAliveReferences.Remove(_engine);
                if (_engineOps != null)
                    _sharedAliveReferences.Remove(_engineOps);
                if (_outputStream != null)
                    _sharedAliveReferences.Remove(_outputStream);
            }

            var engine = _engine;
            _engine = null;
            _engineOps = null;
            _outputStream = null;
            _scriptExecutor = null;
            _baseSearchPaths = null;
            _isolation?.Release();
            _isolation = null;

            try
            {
                engine?.Runtime.Shutdown();
            }
            catch (Exception ex)
            {
                Log($"Failed to shut down ComboBox engine: {ex.Message}");
            }
        }

        private void TrackHandler(ComboBox comboBox, Action detach)
        {
            lock (_aliveReferencesLock)
            {
                _handlerDetachers.Add(detach);
                _wiredComboBoxes.Add(comboBox);
            }
        }

        /// <summary>
        /// Points the engine's search paths at one ComboBox: the engine's base paths, the bundle folder and its
        /// <c>lib</c>, <paramref name="additionalSearchPaths"/>, then <c>pyrevitlib</c> and <c>site-packages</c>.
        /// </summary>
        /// <remarks>
        /// Invariant: same order as commands and <see cref="CheckBoxExecutor"/>, so modules in the bundle's
        /// <c>lib</c> folders and in installed library extensions win over same-named ones in <c>pyrevitlib</c>
        /// and <c>site-packages</c>.
        /// Invariant: only <c>pyrevitlib</c> and <c>site-packages</c> are added as shared roots of the
        /// <see cref="BundleModuleIsolation"/>. pyRevit is then imported once for all ComboBoxes, while each
        /// ComboBox keeps its own copies of the modules it loads from its other paths, library extensions included.
        /// </remarks>
        private void SetupSearchPathsForComponent(ScriptEngine engine, string componentDirectory, IEnumerable<string> additionalSearchPaths)
        {
            var paths = new List<string>(_baseSearchPaths);

            void AddPath(string path)
            {
                if (!string.IsNullOrEmpty(path) && !paths.Contains(path))
                    paths.Add(path);
            }

            if (!string.IsNullOrEmpty(componentDirectory) && Directory.Exists(componentDirectory))
            {
                AddPath(componentDirectory);
                var libPath = Path.Combine(componentDirectory, "lib");
                if (Directory.Exists(libPath))
                    AddPath(libPath);
            }

            if (additionalSearchPaths != null)
            {
                foreach (var path in additionalSearchPaths)
                    AddPath(path);
            }

            if (_pyrevitLibPath == null)
                _pyrevitLibPath = FindPyRevitLib(componentDirectory) ?? string.Empty;

            if (_pyrevitLibPath.Length > 0)
            {
                AddPath(_pyrevitLibPath);
                _isolation.AddSharedRoot(_pyrevitLibPath);
                var pyrevitRoot = Path.GetDirectoryName(_pyrevitLibPath);
                var sitePackages = string.IsNullOrEmpty(pyrevitRoot) ? null : Path.Combine(pyrevitRoot, "site-packages");
                if (sitePackages != null && Directory.Exists(sitePackages))
                {
                    AddPath(sitePackages);
                    _isolation.AddSharedRoot(sitePackages);
                }
            }

            engine.SetSearchPaths(paths);
        }

        private string FindPyRevitLib(string componentDirectory)
        {
            // Strategy 1: Navigate up from component directory
            if (!string.IsNullOrEmpty(componentDirectory))
            {
                var current = new DirectoryInfo(componentDirectory);
                int depth = 0;
                while (current != null && depth < 20)
                {
                    var pyrevitLibPath = Path.Combine(current.FullName, "pyrevitlib");
                    if (Directory.Exists(pyrevitLibPath))
                    {
                        return pyrevitLibPath;
                    }
                    current = current.Parent;
                    depth++;
                }
            }

            // Strategy 2: Find from this assembly location
            try
            {
                var assemblyPath = Assembly.GetExecutingAssembly().Location;
                if (!string.IsNullOrEmpty(assemblyPath))
                {
                    var assemblyDir = new DirectoryInfo(Path.GetDirectoryName(assemblyPath));
                    // Navigate up: engines -> netfx -> bin -> pyRevit root
                    var current = assemblyDir?.Parent?.Parent?.Parent?.Parent;
                    if (current != null)
                    {
                        var pyrevitLibPath = Path.Combine(current.FullName, "pyrevitlib");
                        if (Directory.Exists(pyrevitLibPath))
                        {
                            return pyrevitLibPath;
                        }
                    }
                }
            }
            catch { }

            return null;
        }
    }

    /// <summary>
    /// Stream implementation that forwards Write calls to a logger Action.
    /// Used to redirect IronPython print() output to the pyRevit logger.
    /// </summary>
    internal class LoggerStream : Stream
    {
        private readonly Action<string> _logger;
        private readonly StringBuilder _buffer = new StringBuilder();

        public LoggerStream(Action<string> logger)
        {
            _logger = logger;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            var text = Encoding.UTF8.GetString(buffer, offset, count);
            _buffer.Append(text);

            // Flush complete lines
            int newlineIdx;
            while ((newlineIdx = _buffer.ToString().IndexOf('\n')) >= 0)
            {
                var line = _buffer.ToString(0, newlineIdx).TrimEnd('\r');
                _buffer.Remove(0, newlineIdx + 1);
                _logger?.Invoke(line);
            }
        }

        public override void Flush()
        {
            if (_buffer.Length > 0)
            {
                var remaining = _buffer.ToString();
                _logger?.Invoke(remaining);
                _buffer.Clear();
            }
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
