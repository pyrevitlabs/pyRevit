using System;
using System.Linq;
using System.Text;
using System.IO;
using IronPython.Runtime.Exceptions;
using IronPython.Compiler;
using Microsoft.Scripting;
using Microsoft.Scripting.Hosting;
using Autodesk.Revit.UI;
using System.Collections.Generic;
using System.Reflection;
using System.Windows.Forms;
using IronPython.Runtime.Operations;

namespace PyRevitLoader
{
    // Executes a script
    public class ScriptExecutor
    {
        private bool _fullframe = false;
        private readonly UIApplication _revit = null;

        /// <summary>
        /// Creates an executor with no host application handle, usable only for
        /// <see cref="AddEmbeddedLib(ScriptEngine)"/>.
        /// </summary>
        /// <remarks>
        /// <b>Warning:</b> <see cref="SetupEnvironment(ScriptEngine, ScriptScope)"/>
        /// rejects an instance built this way, because it could only inject a null
        /// <c>__revit__</c>.
        /// </remarks>
        public ScriptExecutor()
        {
        }

        /// <summary>
        /// Creates an executor bound to a host application handle. This is the only
        /// overload that can run a script.
        /// </summary>
        public ScriptExecutor(UIApplication uiApplication, bool fullFrame = false)
        {
            _revit = uiApplication;
            _fullframe = fullFrame;
        }

        public string Message { get; private set; } = null;

#if PYREVITLABS_ENGINE
        public static string EnginePrefix => "pyRevitLabs.";
#else
        public static string EnginePrefix => "";
#endif

        public static string EngineVersion
        {
            get
            {
                var assmVersion = Assembly.GetAssembly(typeof(ScriptExecutor)).GetName().Version;
                return string.Format("{0}{1}{2}", assmVersion.Major, assmVersion.Minor, assmVersion.Build);
            }
        }

        public Result ExecuteScript(string sourcePath,
                                    IEnumerable<string> sysPaths = null,
                                    string logFilePath = null,
                                    IDictionary<string, object> variables = null)
        {
            try
            {
                var engine = CreateEngine();
                var scope = SetupEnvironment(engine);

                // Add script directory address to sys search paths
                if (sysPaths != null)
                {
                    var path = engine.GetSearchPaths();
                    foreach (var sysPath in sysPaths)
                        path.Add(sysPath);

                    engine.SetSearchPaths(path);
                }


                // set globals
                scope.SetVariable("__file__", sourcePath);

                if (variables != null)
                    foreach (var keyPair in variables)
                        scope.SetVariable(keyPair.Key, keyPair.Value);

                //var script = engine.CreateScriptSourceFromString(source, SourceCodeKind.Statements);
                var script = engine.CreateScriptSourceFromFile(sourcePath, Encoding.UTF8, SourceCodeKind.Statements);

                // setting module to be the main module so __name__ == __main__ is True
                var compiler_options = (PythonCompilerOptions)engine.GetCompilerOptions(scope);
                compiler_options.ModuleName = "__main__";
                compiler_options.Module |= IronPython.Runtime.ModuleOptions.Initialize;

                // Setting up error reporter and compile the script
                var errors = new ErrorReporter();
                var command = script.Compile(compiler_options, errors);
                if (command == null)
                {
                    // compilation failed, print errors and return
                    Message =
                        string.Join("\r\n", "IronPython Traceback:", string.Join("\r\n", errors.Errors.ToArray()));
                    if (logFilePath != null)
                        File.WriteAllText(logFilePath, Message);

                    return Result.Cancelled;
                }


                try
                {
                    script.Execute(scope);
                    return Result.Succeeded;
                }
                catch (SystemExitException)
                {
                    // ok, so the system exited. That was bound to happen...
                    return Result.Succeeded;
                }
                catch (Exception exception)
                {
                    string _dotnet_err_message = exception.ToString();
                    string _ipy_err_messages = engine.GetService<ExceptionOperations>().FormatException(exception);

                    _ipy_err_messages =
                        string.Join("\n", "IronPython Traceback:", _ipy_err_messages.Replace("\r\n", "\n"));
                    _dotnet_err_message =
                        string.Join("\n", "Script Executor Traceback:", _dotnet_err_message.Replace("\r\n", "\n"));

                    Message = _ipy_err_messages + "\n\n" + _dotnet_err_message;

                    // execution failed, log errors and return
                    if (logFilePath != null)
                        File.WriteAllText(logFilePath, Message);

                    return Result.Failed;
                }
                finally
                {
                    engine.Runtime.Shutdown();
                    engine = null;
                }

            }
            catch (Exception ex)
            {
                Message = ex.ToString();
                return Result.Failed;
            }
        }

        public ScriptEngine CreateEngine()
        {
            var flags = new Dictionary<string, object>();

            // default flags
            flags["LightweightScopes"] = true;

            if (_fullframe)
            {
                flags["Frames"] = true;
                flags["FullFrames"] = true;
            }

            var engine = IronPython.Hosting.Python.CreateEngine(flags);
            RecursionLimitGuard.Install(engine);

            return engine;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScriptEngine, object> _enginesWithEmbeddedLib =
            new System.Runtime.CompilerServices.ConditionalWeakTable<ScriptEngine, object>();

        /// <summary>
        /// Registers the embedded python library as an import source of <paramref name="engine"/>.
        /// </summary>
        /// <remarks>
        /// Idempotent per engine: smart buttons and combo boxes reuse one engine across calls to
        /// <see cref="SetupEnvironment(ScriptEngine, ScriptScope)"/>, and each extra registration
        /// would add another importer to <c>sys.meta_path</c>.
        /// </remarks>
        public void AddEmbeddedLib(ScriptEngine engine)
        {
            lock (_enginesWithEmbeddedLib)
            {
                object registered;
                if (_enginesWithEmbeddedLib.TryGetValue(engine, out registered))
                    return;

                RegisterEmbeddedLib(engine);
                _enginesWithEmbeddedLib.Add(engine, new object());
            }
        }

        private void RegisterEmbeddedLib(ScriptEngine engine)
        {
            // use embedded python lib
            var asm = this.GetType().Assembly;
#if PYREVITLABS_ENGINE
            string resName = string.Format("python_{0}pr_lib.zip", EngineVersion);
#else
            string resName = string.Format("python_{0}_lib.zip", EngineVersion);
#endif

            var resQuery = from name in asm.GetManifestResourceNames()
                           where name.ToLowerInvariant().EndsWith(resName)
                           select name;

            var importer = new IronPython.Modules.ResourceMetaPathImporter(asm, resQuery.Single());
            dynamic sys = IronPython.Hosting.Python.GetSysModule(engine);
            sys.meta_path.append(importer);
        }

        // Set up an IronPython environment
        public ScriptScope SetupEnvironment(ScriptEngine engine)
        {
            var scope = IronPython.Hosting.Python.CreateModule(engine, "__main__");

            SetupEnvironment(engine, scope);

            return scope;
        }

        /// <summary>
        /// Injects pyRevit's reserved builtins into the scope of
        /// <paramref name="engine"/>.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// This executor was built without a host application handle, so the only
        /// <c>__revit__</c> it could inject would be null.
        /// </exception>
        /// <remarks>
        /// <b>Invariant:</b> <c>__revit__</c> injected here is always a non-null
        /// <c>UIApplication</c>. This is the second place that builtin is injected
        /// - smart buttons and combo boxes run through here rather than through the
        /// runtime engines - and the pyrevit library resolves the host application
        /// through it, so a null or differently typed handle degrades every consumer
        /// silently instead of failing. Keep the contract in step with
        /// <c>PyRevitLabs.PyRevit.Runtime.RevitAppResolver</c>, which normalizes
        /// handles for command and event-hook execution.
        /// </remarks>
        public void SetupEnvironment(ScriptEngine engine, ScriptScope scope)
        {
            if (_revit == null)
                throw new InvalidOperationException(
                    "ScriptExecutor was created without a UIApplication handle and cannot set up a " +
                    "script environment. Construct it with the host UIApplication.");

            var builtin = IronPython.Hosting.Python.GetBuiltinModule(engine);
            builtin.SetVariable("__revit__", _revit);

            // add the search paths
            AddEmbeddedLib(engine);

            // reference RevitAPI and RevitAPIUI
            engine.Runtime.LoadAssembly(typeof(Autodesk.Revit.DB.Document).Assembly);
            engine.Runtime.LoadAssembly(typeof(Autodesk.Revit.UI.UIApplication).Assembly);
        }
    }
}
