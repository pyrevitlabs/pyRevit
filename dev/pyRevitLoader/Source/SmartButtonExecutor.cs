using System;
using System.Linq;
using System.Text;
using System.IO;
using System.Collections.Generic;
using System.Reflection;
using IronPython.Runtime.Exceptions;
using IronPython.Compiler;
using Microsoft.Scripting;
using Microsoft.Scripting.Hosting;
using Autodesk.Revit.UI;
using pyRevitAssemblyBuilder.UIManager;

namespace PyRevitLoader
{
    /// <summary>
    /// Executes SmartButton __selfinit__ scripts.
    /// Creating a new engine per button was the main performance bottleneck.
    /// </summary>
    /// <remarks>
    /// Note: all smart buttons share one engine, so they share <c>sys.path</c> and <c>sys.modules</c>.
    /// Each button's script run and its <c>__selfinit__</c> call therefore enter that button's bundle of
    /// a <see cref="BundleModuleIsolation"/>: they start from that button's own search paths and modules
    /// and hand them back when they end. Two bundles can therefore ship <c>lib</c> modules with the same
    /// name, while pyRevit and the standard library are still imported once for all buttons. Callbacks
    /// that <c>__selfinit__</c> subscribes itself, such as Revit event handlers, run outside the
    /// button's bundle.
    /// </remarks>
    public class SmartButtonExecutor
    {
        private readonly UIApplication _revit;
        private readonly Action<string> _logger;
        private ScriptEngine _engine;
        private ScriptExecutor _scriptExecutor;
        private BundleModuleIsolation _isolation;
        private string _pyrevitLibPath;
        private HashSet<string> _baseSearchPaths;

        public SmartButtonExecutor(UIApplication uiApplication, Action<string> logger = null)
        {
            _revit = uiApplication;
            _logger = logger;
        }

        /// <summary>
        /// Why the last <see cref="ExecuteSelfInit"/> call did not run its script or <c>__selfinit__</c>
        /// to completion; null when it did.
        /// </summary>
        /// <remarks>
        /// Invariant: read by reflection from <c>SmartButtonScriptInitializer</c>; keep the name.
        /// </remarks>
        public string Message { get; private set; } = null;

        private void Log(string message)
        {
            _logger?.Invoke(message);
        }

        /// <summary>
        /// Ensures the IronPython engine is initialized. Called once, reused for all buttons.
        /// </summary>
        private void EnsureEngineInitialized()
        {
            if (_engine != null)
                return;

            Log("Initializing shared IronPython engine for SmartButtons");
            _scriptExecutor = new ScriptExecutor(_revit, false);
            _engine = _scriptExecutor.CreateEngine();

            // Cache base search paths
            _baseSearchPaths = new HashSet<string>(_engine.GetSearchPaths());
            _isolation = new BundleModuleIsolation(_engine, _logger);
        }

        /// <summary>
        /// Executes the __selfinit__ function for a SmartButton.
        /// </summary>
        /// <param name="scriptPath">Path to the Python script file.</param>
        /// <param name="context">The SmartButtonContext to pass to the script.</param>
        /// <param name="additionalSearchPaths">The bundle's ancestor <c>lib</c> folders and the installed library
        /// extensions' paths; they go before <c>pyrevitlib</c> and <c>site-packages</c>.</param>
        /// <param name="scopeVariables">Values set in the script's own module scope before it runs, such as
        /// <c>__commandname__</c>, so <c>EXEC_PARAMS</c> resolves this button's identity while its module
        /// level and <c>__selfinit__</c> run. Without them <c>EXEC_PARAMS.command_name</c> is None.</param>
        /// <returns>True if initialization succeeded, false if the button should be deactivated.</returns>
        /// <remarks>
        /// Invariant: called by reflection from <c>SmartButtonScriptInitializer</c>; keep the name and signature.
        /// </remarks>
        public bool ExecuteSelfInit(
            string scriptPath,
            SmartButtonContext context,
            IEnumerable<string> additionalSearchPaths = null,
            IDictionary<string, object> scopeVariables = null)
        {
            Message = null;

            if (string.IsNullOrEmpty(scriptPath) || !File.Exists(scriptPath))
            {
                return true; // Don't deactivate
            }

            // Only process Python scripts for __selfinit__
            if (!scriptPath.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            try
            {
                // Reuse the engine instead of creating new one each time.
                EnsureEngineInitialized();

                // Create a fresh scope for this script (but reuse engine)
                RecursionLimitGuard.Reset(_engine);
                var scope = _scriptExecutor.SetupEnvironment(_engine);

                // Setup search paths for this specific component
                SetupSearchPathsForComponent(_engine, context.directory, additionalSearchPaths);

                // Set __file__ variable
                scope.SetVariable("__file__", scriptPath);
                if (scopeVariables != null)
                {
                    foreach (var variable in scopeVariables)
                        scope.SetVariable(variable.Key, variable.Value);
                }
                var bundle = _isolation.CreateBundle(context.name);

                // Execute the script file to define __selfinit__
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
                    return true;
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
                    return true;
                }

                // Check if __selfinit__ is defined
                if (!scope.ContainsVariable("__selfinit__"))
                {
                    return true;
                }

                // Get the __selfinit__ function
                var selfInitFunc = scope.GetVariable("__selfinit__");
                if (selfInitFunc == null)
                {
                    return true;
                }

                try
                {
                    // Call __selfinit__(script_cmp, ui_button_cmp, __rvt__)
                    var ops = _engine.Operations;
                    object result;
                    using (_isolation.Enter(bundle))
                    {
                        result = ops.Invoke(selfInitFunc, context, context, _revit);
                    }

                    // If __selfinit__ returns False, the button should be deactivated
                    if (result is bool boolResult && boolResult == false)
                    {
                        Log($"__selfinit__ returned False for '{context.name}' - deactivating button");
                        return false;
                    }

                    return true;
                }
                catch (Exception ex)
                {
                    Message = $"Error executing __selfinit__: {ex.Message}";
                    Log(Message);
                    return true;
                }
            }
            catch (Exception ex)
            {
                Message = $"SmartButton executor error: {ex.Message}";
                Log(Message);
                return true;
            }
            // NOTE: We no longer shutdown the engine after each execution
        }

        /// <summary>
        /// Points the engine's search paths at one smart button: the engine's base paths, the bundle folder and its
        /// <c>lib</c>, <paramref name="additionalSearchPaths"/>, then <c>pyrevitlib</c> and <c>site-packages</c>.
        /// </summary>
        /// <remarks>
        /// Invariant: same order as commands and <see cref="CheckBoxExecutor"/>, so modules in the bundle's
        /// <c>lib</c> folders and in installed library extensions win over same-named ones in <c>pyrevitlib</c>
        /// and <c>site-packages</c>.
        /// Invariant: only <c>pyrevitlib</c> and <c>site-packages</c> are added as shared roots of the
        /// <see cref="BundleModuleIsolation"/>. pyRevit is then imported once for all smart buttons, while each
        /// button keeps its own copies of the modules it loads from its other paths, library extensions included.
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

        private void LogSearchPaths(ScriptEngine engine)
        {
            try
            {
                var paths = engine.GetSearchPaths();
                Log($"Search paths ({paths.Count} total):");
                foreach (var p in paths)
                {
                    Log($"  - {p}");
                }
            }
            catch { }
        }
    }
}
