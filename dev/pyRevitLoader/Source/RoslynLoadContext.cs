#if !NETFRAMEWORK
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;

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
    /// The assemblies served are <c>RoslynAssemblyNames</c>;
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
    /// Invariant: when the host context already holds an assembly of the same
    /// name and exactly the same version as pyRevit's file, that assembly is
    /// returned instead of a second copy. It has the same identity and API, and
    /// a private copy would split Roslyn types between pyRevitLabs.Common,
    /// which binds in the host, and the assemblies served from here.
    ///
    /// Important: any other version the host holds, older or newer, is never
    /// substituted for pyRevit's copy, because Roslyn minor versions are not
    /// backward compatible. This isolates pyRevit's Roslyn from an add-in that
    /// loads a newer Roslyn after pyRevit. The default context only asks this
    /// context when it cannot bind Roslyn itself, so when an add-in's newer
    /// Roslyn is already in the default context, pyRevitLabs.Common and the
    /// assembly builder, which bind there, use that Roslyn, and a Visual Basic
    /// compile through the CLR engine can fail with a MissingMethodException
    /// because the Visual Basic assembly served from this context needs the
    /// pyRevit core. An older Roslyn in the default context does not conflict.
    ///
    /// Invariant: no code that runs in the default context touches a Roslyn
    /// type.
    /// The runtime binds a reference to an assembly the default context
    /// already holds at the same or a higher version without raising the
    /// Resolving event, so an add-in's newer Roslyn would capture the Roslyn
    /// references of pyRevitLabs.Common and the assembly builder. Their
    /// Roslyn-using code therefore runs on a copy of pyRevitLabs.Common loaded
    /// into this context, reached through <c>pyRevitLabs.Common.IsolatedRoslyn</c>
    /// with simple values and framework collections. The command line tool
    /// and .NET Framework have no such context and run the code directly.
    ///
    /// Invariant: <see cref="Install(string[])"/> also binds all three
    /// assemblies through the default context before returning when their
    /// files are present, so a later add-in cannot place a different version
    /// first for the Roslyn assemblies that pyRevit's scripts load by name.
    /// Revit's journal can still list a version conflict warning for an add-in
    /// that ships a newer Roslyn; the add-in starts. A missing or unloadable
    /// file is traced and startup continues, so a later compile can fail with
    /// a load error.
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

        private static object _installLock = new object();
        private static bool _installInitialized;
        private static RoslynLoadContext _installed;

        private readonly AssemblyLoadContext _host;
        private readonly IReadOnlyList<string> _isolatedNames;
        private readonly string[] _assemblyDirectories;
        private readonly ConcurrentDictionary<string, Version> _shippedVersions =
            new ConcurrentDictionary<string, Version>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, bool> _servedNames =
            new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        private RoslynLoadContext(
            AssemblyLoadContext host,
            IReadOnlyList<string> isolatedNames,
            string[] assemblyDirectories)
            : base(ContextName, isCollectible: false)
        {
            _host = host;
            _isolatedNames = isolatedNames;
            _assemblyDirectories = assemblyDirectories;
        }

        /// <summary>
        /// Creates the process-wide context on first call, makes the default
        /// load context resolve Roslyn through it and binds every Roslyn
        /// assembly pyRevit ships.
        /// </summary>
        /// <param name="assemblyDirectories">
        /// Folders searched in order for the Roslyn assemblies. Only the first
        /// call defines them; later calls return the same context.
        /// </param>
        public static RoslynLoadContext Install(params string[] assemblyDirectories)
        {
            return LazyInitializer.EnsureInitialized(
                ref _installed,
                ref _installInitialized,
                ref _installLock,
                () =>
                {
                    var context = Install(Default, RoslynAssemblyNames.All, assemblyDirectories);
                    context.BindAll();
                    return context;
                });
        }

        internal static RoslynLoadContext Install(
            AssemblyLoadContext host,
            IReadOnlyList<string> isolatedNames,
            string[] assemblyDirectories)
        {
            var context = new RoslynLoadContext(host, isolatedNames, assemblyDirectories);
            host.Resolving += (_, name) => context.Resolve(name);
            return context;
        }

        protected override Assembly Load(AssemblyName assemblyName)
        {
            return Resolve(assemblyName);
        }

        /// <summary>
        /// Binds every Roslyn assembly pyRevit ships through the host context
        /// at the shipped version, so all of them are resolved before an
        /// add-in can place a different version of any of them in the host.
        /// A failure is traced and never thrown.
        /// </summary>
        internal void BindAll()
        {
            _isolatedNames.ToList().ForEach(Bind);
        }

        private void Bind(string name)
        {
            try
            {
                var version = ShippedVersion(FindShippedFile(name));
                _host.LoadFromAssemblyName(new AssemblyName(name) { Version = version });
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Failed to bind '{name}' for the '{ContextName}' load context: {ex.Message}");
            }
        }

        private string FindShippedFile(string name)
        {
            return _assemblyDirectories
                .Where(directory => !string.IsNullOrEmpty(directory))
                .Select(directory => Path.Combine(directory, name + ".dll"))
                .FirstOrDefault(File.Exists);
        }

        private Version ShippedVersion(string path)
        {
            return _shippedVersions.GetOrAdd(path, p => AssemblyName.GetAssemblyName(p).Version);
        }

        internal Assembly Resolve(AssemblyName assemblyName)
        {
            var name = assemblyName.Name;
            if (!_isolatedNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                return null;

            try
            {
                var path = FindShippedFile(name);
                if (path == null)
                {
                    Trace.WriteLine(
                        $"'{name}' was not found for the '{ContextName}' load context in: "
                        + string.Join("; ", _assemblyDirectories));
                    return null;
                }

                var shipped = ShippedVersion(path);
                if (assemblyName.Version != null && assemblyName.Version > shipped)
                    return null;

                var hostAssembly = _host.Assemblies.FirstOrDefault(a =>
                    string.Equals(a.GetName().Name, name, StringComparison.OrdinalIgnoreCase)
                    && a.GetName().Version == shipped);
                if (hostAssembly != null)
                    return hostAssembly;

                var assembly = LoadFromAssemblyPath(path);
                if (_servedNames.TryAdd(name, true))
                    Trace.WriteLine($"Serving '{name}' {shipped} from the '{ContextName}' load context ('{path}').");
                return assembly;
            }
            catch (Exception ex)
            {
                Trace.WriteLine(
                    $"Failed to load '{name}' into the '{ContextName}' load context from "
                    + $"{string.Join("; ", _assemblyDirectories)}: {ex.Message}");
                return null;
            }
        }
    }
}
#endif
