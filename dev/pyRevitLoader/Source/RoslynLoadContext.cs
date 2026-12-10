#if !NETFRAMEWORK
using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;

namespace PyRevitLoader
{
    /// <summary>
    /// Load context that keeps pyRevit's Roslyn out of the host process
    /// default load context.
    ///
    /// Revit does not isolate add-ins, so a Roslyn that pyRevit loads into the
    /// default context stays there. An add-in compiled against a newer Roslyn
    /// then fails to start, because the host refuses a second version of the
    /// same assembly. Roslyn is therefore served from this context, and the
    /// default context hands requests for it over through its Resolving event.
    ///
    /// Invariant: only the assemblies in <see cref="IsolatedAssemblyNames"/>
    /// are served from here. Everything else, notably
    /// System.Collections.Immutable and System.Reflection.Metadata, falls back
    /// to the default context so type identity with the host is kept.
    ///
    /// Important: the default context only asks this context for Roslyn when it
    /// cannot bind it itself. An add-in that already brought a newer Roslyn
    /// into the default context therefore wins, and pyRevit binds to that one.
    /// </summary>
    public sealed class RoslynLoadContext : AssemblyLoadContext
    {
        /// <summary>
        /// Name of the load context, as it appears in diagnostics.
        /// </summary>
        public const string ContextName = "pyRevit.Roslyn";

        /// <summary>
        /// Simple names of the assemblies served from the isolated context.
        /// </summary>
        public static readonly string[] IsolatedAssemblyNames = {
            "Microsoft.CodeAnalysis",
            "Microsoft.CodeAnalysis.CSharp",
            "Microsoft.CodeAnalysis.VisualBasic",
        };

        private static readonly object InstallLock = new object();
        private static RoslynLoadContext _installed;

        private readonly string[] _assemblyDirectories;

        private RoslynLoadContext(string[] assemblyDirectories)
            : base(ContextName, isCollectible: false)
        {
            _assemblyDirectories = assemblyDirectories;
        }

        /// <summary>
        /// Creates the process-wide context on first call and makes the
        /// default load context resolve Roslyn through it.
        /// </summary>
        /// <param name="assemblyDirectories">
        /// Folders searched in order for the Roslyn assemblies. Only the first
        /// call defines them; later calls return the same context.
        /// </param>
        public static RoslynLoadContext Install(params string[] assemblyDirectories)
        {
            lock (InstallLock)
            {
                if (_installed != null)
                    return _installed;

                var context = new RoslynLoadContext(assemblyDirectories);
                Default.Resolving += (_, name) => context.LoadIsolated(name);
                _installed = context;
                return context;
            }
        }

        protected override Assembly Load(AssemblyName assemblyName)
        {
            return LoadIsolated(assemblyName);
        }

        private Assembly LoadIsolated(AssemblyName assemblyName)
        {
            if (!IsIsolatedAssembly(assemblyName == null ? null : assemblyName.Name))
                return null;

            foreach (var directory in _assemblyDirectories)
            {
                var path = Path.Combine(directory, assemblyName.Name + ".dll");
                if (File.Exists(path))
                    return LoadFromAssemblyPath(path);
            }

            return null;
        }

        private static bool IsIsolatedAssembly(string assemblyName)
        {
            foreach (var isolated in IsolatedAssemblyNames)
            {
                if (string.Equals(isolated, assemblyName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }
    }
}
#endif
