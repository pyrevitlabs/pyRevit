using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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
    /// MissingMethodException. The compile methods below reach the
    /// Roslyn-using code through <c>RoslynEntryPoints</c> on a copy of this
    /// assembly loaded into the load context named <see cref="ContextName"/>,
    /// so its Roslyn references resolve there.
    ///
    /// Invariant: this class and the callers of its compile methods never
    /// reference a Roslyn type, and the Roslyn-using types are named by string
    /// only, so the default load context never binds Roslyn through them.
    /// Only framework types cross the boundary: the copy in the isolated
    /// context has its own type identities, so no interface is shared.
    ///
    /// Important: code that runs in the isolated copy must not touch static
    /// state shared with the default copy, such as logging or configuration.
    ///
    /// Important: when that context does not exist, as in the command line
    /// tool and on .NET Framework, the same code runs directly in this
    /// assembly. The entry points are resolved on first use and kept; a
    /// failure to load the copy, which happens when this assembly has no file
    /// location because it was loaded from bytes, is thrown on every compile.
    /// </summary>
    public static class IsolatedRoslyn {
        /// <summary>
        /// Name of the load context that serves pyRevit's Roslyn. It is also
        /// the key under which this class finds that context.
        /// </summary>
        public const string ContextName = "pyRevit.Roslyn";

        private static Lazy<EntryPoints> _entries = DefaultEntries();

        private static Lazy<EntryPoints> DefaultEntries() {
            return new Lazy<EntryPoints>(() => EntryPoints.Bind(HomeAssembly()));
        }

        /// <summary>
        /// Replaces the entry points the compile methods use, so a test can
        /// pass its own load context instead of relying on the context lookup
        /// by name. Null restores the lookup.
        /// </summary>
        internal static void UseEntries(EntryPoints entries) {
            _entries = entries == null ? DefaultEntries() : new Lazy<EntryPoints>(() => entries);
        }

        internal static Assembly HomeAssembly() {
            var home = typeof(IsolatedRoslyn).Assembly;
#if NET8_0_OR_GREATER
            home = CopyIn(AssemblyLoadContext.All.FirstOrDefault(c => c.Name == ContextName), home);
#endif
            return home;
        }

#if NET8_0_OR_GREATER
        /// <summary>
        /// Returns the copy of an assembly that lives in the given context,
        /// loading it from the same file on first use. Returns the assembly
        /// itself when the context is null or already holds it.
        /// </summary>
        /// <exception cref="ArgumentException">The assembly has no file location.</exception>
        internal static Assembly CopyIn(AssemblyLoadContext context, Assembly assembly) {
            return context == null || AssemblyLoadContext.GetLoadContext(assembly) == context
                ? assembly
                : context.LoadFromAssemblyPath(assembly.Location);
        }
#endif

        /// <summary>
        /// Creates a delegate for a static method of an assembly, looked up by
        /// type and method name. Exceptions thrown by the method surface
        /// unwrapped.
        /// </summary>
        internal static T Bind<T>(Assembly assembly, string typeName, string methodName) where T : class {
            var method = assembly.GetType(typeName, throwOnError: true)
                .GetMethod(methodName, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (method == null)
                throw new MissingMethodException(typeName, methodName);
            return (T)(object)Delegate.CreateDelegate(typeof(T), method);
        }

        internal sealed class EntryPoints {
            private const string TypeName = "pyRevitLabs.Common.RoslynEntryPoints";

            internal Func<IEnumerable<string>, string, IEnumerable<string>, IEnumerable<string>, bool, Tuple<byte[], byte[], List<string>>> CompileCSharp;
            internal Func<IEnumerable<string>, string, IEnumerable<string>, IEnumerable<KeyValuePair<string, object>>, bool, Tuple<byte[], byte[], List<string>>> CompileVisualBasic;
            internal Func<string, string, string, IEnumerable<string>, Tuple<bool, List<string>>> CompileExtension;

            internal static EntryPoints Bind(Assembly home) {
                return new EntryPoints {
                    CompileCSharp = IsolatedRoslyn.Bind<Func<IEnumerable<string>, string, IEnumerable<string>, IEnumerable<string>, bool, Tuple<byte[], byte[], List<string>>>>(home, TypeName, "CompileCSharp"),
                    CompileVisualBasic = IsolatedRoslyn.Bind<Func<IEnumerable<string>, string, IEnumerable<string>, IEnumerable<KeyValuePair<string, object>>, bool, Tuple<byte[], byte[], List<string>>>>(home, TypeName, "CompileVisualBasic"),
                    CompileExtension = IsolatedRoslyn.Bind<Func<string, string, string, IEnumerable<string>, Tuple<bool, List<string>>>>(home, TypeName, "CompileExtension"),
                };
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
            var result = _entries.Value.CompileCSharp(sourceFiles, assemblyName, references, defines, debug);
            messages = result.Item3;
            return Load(result.Item1, result.Item2);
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
            var result = _entries.Value.CompileVisualBasic(sourceFiles, assemblyName, references, defines, debug);
            messages = result.Item3;
            return Load(result.Item1, result.Item2);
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
            var result = _entries.Value.CompileExtension(code, assemblyName, outputPath, references);
            errors = result.Item2;
            return result.Item1;
        }

        private static Assembly Load(byte[] image, byte[] pdb) {
            if (image == null)
                return null;

            return pdb == null ? Assembly.Load(image) : Assembly.Load(image, pdb);
        }
    }
}
