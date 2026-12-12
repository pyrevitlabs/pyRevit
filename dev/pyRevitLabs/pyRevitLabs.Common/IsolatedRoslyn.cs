using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
#if NET8_0_OR_GREATER
using System.Runtime.Loader;
#endif

namespace pyRevitLabs.Common {
    /// <summary>
    /// Runs every Revit-hosted Roslyn consumer inside pyRevit's isolated
    /// Roslyn load context.
    ///
    /// The runtime binds a reference to an assembly the default load context
    /// already holds at the same or a higher version without raising any
    /// resolving event. An add-in that loaded a newer Roslyn into the default
    /// context would therefore capture the Roslyn references of any assembly
    /// bound there, and pyRevit's own compiles would fail with a
    /// MissingMethodException. The Roslyn-using code is reached through
    /// <see cref="Invoke(string, string, object[])"/>, which calls it on a
    /// copy of this assembly loaded into the load context named
    /// <see cref="ContextName"/>, so its Roslyn references resolve there.
    ///
    /// Invariant: this class and the callers of its compile methods never
    /// reference a Roslyn type, and the Roslyn-using types are named by string
    /// only, so the default load context never binds Roslyn through them.
    ///
    /// Important: when that context does not exist, as in the command line
    /// tool and on .NET Framework, the same code runs directly in this
    /// assembly. Only simple values and framework collections cross the
    /// boundary.
    /// </summary>
    public static class IsolatedRoslyn {
        /// <summary>
        /// Name of the load context that serves pyRevit's Roslyn.
        /// </summary>
        public const string ContextName = "pyRevit.Roslyn";

        /// <summary>
        /// Invokes a static method of this assembly on its copy in the
        /// isolated context, or on this assembly when no such context exists.
        /// </summary>
        /// <param name="typeName">Full name of the type declaring the method.</param>
        /// <param name="methodName">Name of the static method, public or not.</param>
        /// <param name="arguments">Arguments; out parameters are written back.</param>
        public static object Invoke(string typeName, string methodName, object[] arguments) {
            var home = typeof(IsolatedRoslyn).Assembly;
#if NET8_0_OR_GREATER
            home = CopyIn(AssemblyLoadContext.All.FirstOrDefault(c => c.Name == ContextName), home);
#endif
            return Call(home, typeName, methodName, arguments);
        }

#if NET8_0_OR_GREATER
        /// <summary>
        /// Returns the copy of an assembly that lives in the given context,
        /// loading it from the same file on first use. Returns the assembly
        /// itself when the context is null or already holds it.
        /// </summary>
        public static Assembly CopyIn(AssemblyLoadContext context, Assembly assembly) {
            return context == null || AssemblyLoadContext.GetLoadContext(assembly) == context
                ? assembly
                : context.LoadFromAssemblyPath(assembly.Location);
        }
#endif

        /// <summary>
        /// Calls a static method of an assembly by name and rethrows the
        /// original exception instead of a reflection wrapper.
        /// </summary>
        public static object Call(Assembly assembly, string typeName, string methodName, object[] arguments) {
            var method = assembly.GetType(typeName, throwOnError: true)
                .GetMethod(methodName, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            try {
                return method.Invoke(null, arguments);
            }
            catch (TargetInvocationException ex) {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        /// <summary>
        /// Compiles C# script sources and loads the result into the calling
        /// load context. Returns null when the compilation fails; the messages
        /// carry the defines, references and diagnostics.
        /// </summary>
        public static Assembly CompileCSharpToAssembly(
            IEnumerable<string> sourceFiles,
            string assemblyName,
            IEnumerable<string> references,
            IEnumerable<string> defines,
            bool debug,
            out List<string> messages) {
            return CompileScript("CompileCSharp", sourceFiles, assemblyName, references, defines, debug, out messages);
        }

        /// <summary>
        /// Compiles Visual Basic script sources and loads the result into the
        /// calling load context. Returns null when the compilation fails.
        /// </summary>
        public static Assembly CompileVisualBasicToAssembly(
            IEnumerable<string> sourceFiles,
            string assemblyName,
            IEnumerable<string> references,
            IEnumerable<KeyValuePair<string, object>> defines,
            bool debug,
            out List<string> messages) {
            return CompileScript("CompileVisualBasic", sourceFiles, assemblyName, references, defines, debug, out messages);
        }

        /// <summary>
        /// Compiles generated C# source into an extension assembly file.
        /// </summary>
        /// <param name="code">C# source text.</param>
        /// <param name="assemblyName">Simple name of the assembly.</param>
        /// <param name="outputPath">File the assembly is written to.</param>
        /// <param name="references">Paths of the referenced assemblies.</param>
        /// <param name="errors">The error diagnostics, one per entry.</param>
        /// <returns>True when the compilation succeeded.</returns>
        public static bool CompileExtensionAssembly(
            string code,
            string assemblyName,
            string outputPath,
            IEnumerable<string> references,
            out List<string> errors) {
            var arguments = new object[] { code, assemblyName, outputPath, references, null };
            var succeeded = (bool)Invoke("pyRevitLabs.Common.ExtensionAssemblyCompiler", "Compile", arguments);
            errors = (List<string>)arguments[4];
            return succeeded;
        }

        private static Assembly CompileScript(
            string method,
            IEnumerable<string> sourceFiles,
            string assemblyName,
            IEnumerable<string> references,
            object defines,
            bool debug,
            out List<string> messages) {
            var directory = Path.Combine(Path.GetTempPath(), "pyrevit-script-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try {
                var output = Path.Combine(directory, assemblyName);
                var arguments = new object[] { sourceFiles, output, references, defines, debug, null };
                var succeeded = (bool)Invoke("pyRevitLabs.Common.CodeCompiler", method, arguments);
                messages = (List<string>)arguments[5];
                if (!succeeded)
                    return null;

                var image = File.ReadAllBytes(output);
                return debug
                    ? Assembly.Load(image, File.ReadAllBytes(Path.ChangeExtension(output, ".pdb")))
                    : Assembly.Load(image);
            }
            finally {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
