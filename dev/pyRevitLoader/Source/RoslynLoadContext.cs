#if !NETFRAMEWORK
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
    /// The assemblies served are <c>AssemblyLoadPolicy.RoslynAssemblyNames</c>;
    /// everything else, notably System.Collections.Immutable and
    /// System.Reflection.Metadata, falls back to the default context so type
    /// identity with the host is kept.
    ///
    /// Invariant: a request for a higher version than the one pyRevit ships is
    /// never answered. The runtime accepts whatever a Resolving handler
    /// returns, so answering with the older copy would hand an add-in that
    /// brings its own newer Roslyn an assembly it cannot use. Leaving the
    /// request unanswered lets that add-in's own resolution take over.
    ///
    /// Important: the default context only asks this context for Roslyn when it
    /// cannot bind it itself. An add-in that already brought a Roslyn into the
    /// default context therefore wins, and pyRevit binds to that one.
    ///
    /// Important: the Resolving handler runs on the default context, so it
    /// never throws. A failure is traced and answered with null, which lets the
    /// runtime raise its usual FileNotFoundException for the requester.
    /// </summary>
    public sealed class RoslynLoadContext : AssemblyLoadContext
    {
        /// <summary>
        /// Name of the load context, as it appears in diagnostics.
        /// </summary>
        public const string ContextName = "pyRevit.Roslyn";

        private static readonly object InstallLock = new object();
        private static RoslynLoadContext _installed;

        private readonly IReadOnlyList<string> _isolatedNames;
        private readonly string[] _assemblyDirectories;
        private readonly ConcurrentDictionary<string, Version> _shippedVersions =
            new ConcurrentDictionary<string, Version>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, bool> _servedNames =
            new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        private RoslynLoadContext(IReadOnlyList<string> isolatedNames, string[] assemblyDirectories)
            : base(ContextName, isCollectible: false)
        {
            _isolatedNames = isolatedNames;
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
                if (_installed == null)
                {
                    _installed = Install(
                        Default,
                        AssemblyLoadPolicy.RoslynAssemblyNames,
                        assemblyDirectories);
                }

                return _installed;
            }
        }

        internal static RoslynLoadContext Install(
            AssemblyLoadContext host,
            IReadOnlyList<string> isolatedNames,
            string[] assemblyDirectories)
        {
            var context = new RoslynLoadContext(isolatedNames, assemblyDirectories);
            host.Resolving += (_, name) => context.Resolve(name);
            return context;
        }

        protected override Assembly Load(AssemblyName assemblyName)
        {
            return Resolve(assemblyName);
        }

        internal Assembly Resolve(AssemblyName assemblyName)
        {
            var name = assemblyName == null ? null : assemblyName.Name;
            if (string.IsNullOrEmpty(name) || !_isolatedNames.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
                return null;

            try
            {
                foreach (var directory in _assemblyDirectories.Where(d => !string.IsNullOrEmpty(d)))
                {
                    var path = Path.Combine(directory, name + ".dll");
                    if (!File.Exists(path))
                        continue;

                    var shipped = _shippedVersions.GetOrAdd(path, p => AssemblyName.GetAssemblyName(p).Version);
                    if (assemblyName.Version != null && assemblyName.Version > shipped)
                        return null;

                    var assembly = LoadFromAssemblyPath(path);
                    if (_servedNames.TryAdd(name, true))
                        Trace.WriteLine($"Serving '{name}' {shipped} from the '{ContextName}' load context ('{path}').");
                    return assembly;
                }

                Trace.WriteLine(
                    $"'{name}' was not found for the '{ContextName}' load context in: "
                    + string.Join("; ", _assemblyDirectories));
            }
            catch (Exception ex)
            {
                Trace.WriteLine(
                    $"Failed to load '{name}' into the '{ContextName}' load context from "
                    + $"{string.Join("; ", _assemblyDirectories)}: {ex.Message}");
            }

            return null;
        }
    }
}
#endif
