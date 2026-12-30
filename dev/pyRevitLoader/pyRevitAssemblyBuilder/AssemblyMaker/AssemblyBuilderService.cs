using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using pyRevitLabs.Common;
using pyRevitExtensionParser;
using pyRevitAssemblyBuilder.SessionManager;

namespace pyRevitAssemblyBuilder.AssemblyMaker
{
    /// <summary>
    /// Enumeration of available assembly build strategies.
    /// </summary>
    public enum AssemblyBuildStrategy
    {
        /// <summary>
        /// Build using Roslyn compiler (C# code generation).
        /// </summary>
        Roslyn
    }

    /// <summary>
    /// Service for building extension assemblies from parsed extensions.
    /// </summary>
    public class AssemblyBuilderService : IAssemblyBuilderService
    {
        private readonly ILogger _logger;
        private readonly string _revitVersion;
        private readonly AssemblyBuildStrategy _buildStrategy;
        private readonly string _pyRevitRoot;
        private static readonly string _executingAssemblyLocation = Assembly.GetExecutingAssembly().Location;
        private static readonly string _baseDir = Path.GetDirectoryName(_executingAssemblyLocation);

        /// <summary>
        /// Initializes a new instance of the <see cref="AssemblyBuilderService"/> class.
        /// </summary>
        /// <param name="revitVersion">The Revit version number (e.g., "2024").</param>
        /// <param name="buildStrategy">The build strategy to use for creating assemblies.</param>
        /// <param name="logger">The logger instance.</param>
        /// <exception cref="ArgumentNullException">Thrown when revitVersion or logger is null.</exception>
        public AssemblyBuilderService(string revitVersion, AssemblyBuildStrategy buildStrategy, ILogger logger)
            : this(revitVersion, buildStrategy, logger, RoslynCommandTypeGenerator.PyRevitRoot)
        {
        }

        internal AssemblyBuilderService(string revitVersion, AssemblyBuildStrategy buildStrategy, ILogger logger, string pyRevitRoot)
        {
            _pyRevitRoot = pyRevitRoot ?? string.Empty;
            _revitVersion = revitVersion ?? throw new ArgumentNullException(nameof(revitVersion));
            _buildStrategy = buildStrategy;
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        /// <summary>
        /// The folder that holds the generated assemblies of one Revit year. A session with its own pyRevit
        /// folder, as an isolated launch, keeps them there instead of sharing the user's.
        /// </summary>
        internal static string GetAssemblyFolder(string revitVersion) =>
            Path.GetFullPath(Path.Combine(PyRevitLabsConsts.PyRevitPath, revitVersion));

        /// <summary>
        /// Builds an assembly for the specified extension.
        /// </summary>
        /// <param name="extension">The parsed extension to build an assembly for.</param>
        /// <param name="libraryExtensions">Optional collection of library extensions to include as references.</param>
        /// <param name="rocketMode">Whether rocket mode is enabled globally.</param>
        /// <returns>Information about the built assembly.</returns>
        /// <exception cref="ArgumentNullException">Thrown when extension is null.</exception>
        /// <exception cref="Exception">Thrown when assembly building fails.</exception>
        public ExtensionAssemblyInfo BuildExtensionAssembly(ParsedExtension extension, IEnumerable<ParsedExtension> libraryExtensions = null, bool rocketMode = false)
        {
            if (extension == null)
                throw new ArgumentNullException(nameof(extension));

            // Check if any assembly for this extension is already loaded in the AppDomain.
            // This determines if we are reloading (extension was already loaded previously).
            // Matches pythonic loader's _is_any_ext_asm_loaded() check in asmmaker.py
            bool isReloading = IsAnyExtensionAssemblyLoaded(extension);
            if (isReloading)
            {
                _logger.Debug($"Extension '{extension.Name}' is being reloaded (assembly already loaded in AppDomain).");
            }

            // Pre-load module DLLs before building the assembly
            // This matches the pythonic loader's approach: collect modules and load them
            // so they're available in the AppDomain for CLREngine to reference
            LoadExtensionModules(extension);

            string fileName = GetAssemblyFileName(extension, libraryExtensions, rocketMode);

            string outputDir = GetAssemblyFolder(_revitVersion);
            Directory.CreateDirectory(outputDir);

            string outputPath = Path.Combine(outputDir, fileName);
            string assemblyPath = BuildOrReuse(extension, outputPath, libraryExtensions, rocketMode);
            return new ExtensionAssemblyInfo(extension.Name, assemblyPath, isReloading);
        }

        /// <summary>
        /// Builds the assembly unless it is there already. Another Revit session may be building it at
        /// this moment, so the check and the build are one turn of <see cref="AssemblyBuildLock"/>.
        /// A session that does not get its turn keeps off the shared file and builds its own.
        /// </summary>
        /// <returns>The path of the assembly to load.</returns>
        private string BuildOrReuse(ParsedExtension extension, string outputPath, IEnumerable<ParsedExtension> libraryExtensions, bool rocketMode)
        {
            using var turn = AssemblyBuildLock.Take(outputPath, AssemblyBuildLock.DefaultTimeout);
            if (!turn.IsHeld)
            {
                _logger.Debug($"Did not get the build lock, so this session uses its own copy of: {outputPath}");
                outputPath = OwnAssemblyPath(outputPath, extension.Name);
            }

            // Check if assembly file already exists (hash-based caching)
            if (File.Exists(outputPath))
            {
                _logger.Debug($"Found cached assembly: {outputPath}");
                try
                {
                    AssemblyName.GetAssemblyName(outputPath);
                    return outputPath;
                }
                catch (Exception ex)
                {
                    // If file is corrupted or invalid, delete it and rebuild
                    _logger.Debug($"Cached assembly file is corrupted or invalid: {outputPath}");
                    _logger.Debug($"Exception: {ex.Message}");
                    try
                    {
                        File.Delete(outputPath);
                        _logger.Debug($"Deleted corrupted assembly file: {outputPath}");
                    }
                    catch (Exception deleteEx)
                    {
                        _logger.Warning($"Failed to delete corrupted assembly file: {outputPath} | {deleteEx.Message}");
                        // Ignore delete errors, build will overwrite
                    }
                }
            }

            BuildWithRoslyn(extension, outputPath, libraryExtensions, rocketMode);
            return outputPath;
        }

        /// <summary>
        /// Names an assembly that only this process builds. It keeps the form of the shared name, by
        /// which reloads recognize the extension and the clean-up finds files that are left over.
        /// </summary>
        internal string OwnAssemblyPath(string sharedPath, string extensionName)
        {
            string hash = GetStableHash($"{sharedPath}|{Process.GetCurrentProcess().Id}").Substring(0, 16);
            return Path.Combine(Path.GetDirectoryName(sharedPath), $"pyRevit_{_revitVersion}_{hash}_{extensionName}.dll");
        }

        /// <summary>
        /// Names the cached DLL for the seeded parser hash, Revit version, extension location, and clone.
        /// </summary>
        /// <remarks>
        /// Uses full paths without trailing separators or junction resolution.
        /// Generated commands embed paths from the location used to parse the extension, and the pyrevitlib
        /// of the clone that builds them. An extension outside the clones is loaded by all of them.
        /// The seed includes generation-time settings and library search paths embedded in commands.
        /// </remarks>
        internal string GetAssemblyFileName(ParsedExtension extension, IEnumerable<ParsedExtension> libraryExtensions, bool rocketMode)
        {
            string strategySeed = string.Join("|",
                _buildStrategy.ToString(),
                $"rocket:{rocketMode}",
                $"rocket_compat:{extension.RocketModeCompatible}",
                $"python_engine:{extension.DeclaredPythonEngine}",
                $"builder:{GetAssemblyBuildFingerprint()}",
                $"runtime:{GetRuntimeBuildFingerprint()}",
                $"clone:{NormalizeFolder(_pyRevitRoot).ToUpperInvariant()}",
                $"libs:{LibraryExtensionSearchPaths.CacheSeed(libraryExtensions)}");
            string extensionDirectory = NormalizeFolder(extension.Directory);
            string hash = GetStableHash($"{extension.GetHash(strategySeed)}|{_revitVersion}|{extensionDirectory}").Substring(0, 16);
            return $"pyRevit_{_revitVersion}_{hash}_{extension.Name}.dll";
        }

        private static string NormalizeFolder(string folder) =>
            string.IsNullOrEmpty(folder)
                ? string.Empty
                : Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        /// <summary>
        /// Cached list of loaded pyRevit assembly names, built once per session on first access.
        /// </summary>
        /// <remarks>
        /// Perf fix for #3268 issue #4: The original code called
        /// <c>AppDomain.CurrentDomain.GetAssemblies()</c> and iterated every loaded assembly
        /// (hundreds in a typical Revit session) for <em>each</em> extension.  This field stores
        /// only the pyRevit-prefixed names (~10-20) so per-extension checks are O(N) over a
        /// tiny set instead of O(M) over the full AppDomain.
        /// </remarks>
        private List<string> _loadedPyRevitAssemblyNames;

        /// <summary>
        /// Guards <see cref="_loadedPyRevitAssemblyNames"/>. <see cref="BuildExtensionAssembly"/>
        /// runs concurrently across extensions when the session manager parallelizes the build
        /// pass, and this cache-fill/read is the only mutable state that method touches on the
        /// shared <see cref="AssemblyBuilderService"/> instance.
        /// </summary>
        private readonly object _loadedAssemblyNamesLock = new object();

        private void EnsureLoadedAssemblyNamesCached()
        {
            if (_loadedPyRevitAssemblyNames != null)
                return;

            const string PYREVIT_PREFIX = "pyRevit_";
            _loadedPyRevitAssemblyNames = new List<string>();

            foreach (var loadedAsm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    var asmName = loadedAsm.GetName().Name;
                    if (asmName != null && asmName.StartsWith(PYREVIT_PREFIX))
                        _loadedPyRevitAssemblyNames.Add(asmName);
                }
                catch
                {
                    // Some dynamic/collectible assemblies throw — skip silently
                }
            }
        }

        /// <summary>
        /// Checks if any assembly for this extension is already loaded in the AppDomain.
        /// This is used to detect if we are reloading an extension.
        /// </summary>
        /// <param name="extension">The extension to check.</param>
        /// <returns>True if an assembly for this extension is already loaded.</returns>
        private bool IsAnyExtensionAssemblyLoaded(ParsedExtension extension)
        {
            lock (_loadedAssemblyNamesLock)
            {
                EnsureLoadedAssemblyNamesCached();

                // Assembly names follow: pyRevit_{revitVersion}_{hash}_{extensionName}
                foreach (var name in _loadedPyRevitAssemblyNames)
                {
                    if (ExtensionAssemblyName.BelongsTo(name, extension.Name))
                    {
                        _logger.Debug($"Found loaded extension assembly: {name}");
                        return true;
                    }
                }

                return false;
            }
        }

        /// <summary>
        /// Pre-loads module DLLs for all commands in the extension.
        /// Mimics the pythonic loader's approach: assmutils.load_asm_files(ui_ext_modules)
        /// This makes the modules available in the AppDomain for CLREngine to reference.
        /// </summary>
        private void LoadExtensionModules(ParsedExtension extension)
        {
            var loadedModules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Collect all module DLLs from all commands
            foreach (var cmd in extension.CollectCommandComponents())
            {
                if (cmd.Modules == null || cmd.Modules.Count == 0)
                    continue;

                foreach (var moduleName in cmd.Modules)
                {
                    // Find the module DLL using binary paths
                    var modulePath = extension.FindModuleDll(moduleName, cmd);

                    if (string.IsNullOrEmpty(modulePath))
                        continue;

                    // Skip if already loaded
                    if (loadedModules.Contains(modulePath))
                        continue;

                    try
                    {
                        // Load the module DLL into the AppDomain
                        Assembly.LoadFrom(modulePath);
                        loadedModules.Add(modulePath);
                        _logger.Debug($"Loaded module: {modulePath}");
                    }
                    catch (Exception ex)
                    {
                        _logger.Error($"Failed to load module: {modulePath} | {ex.Message}");
                    }
                }
            }

            // Update the environment dictionary with loaded module paths
            // This matches pythonic loader's sessioninfo.update_loaded_pyrevit_referenced_modules()
            if (loadedModules.Count > 0)
                UpdateReferencedAssemblies(loadedModules);
        }

        /// <summary>
        /// Guards the shared AppDomain environment dictionary, which <see cref="BuildExtensionAssembly"/>
        /// may write to concurrently when extensions are built in parallel.
        /// </summary>
        private readonly object _envDictLock = new object();

        /// <summary>
        /// Updates the AppDomain's environment dictionary with referenced assemblies.
        /// Mimics pythonic loader's sessioninfo.update_loaded_pyrevit_referenced_modules()
        /// </summary>
        private void UpdateReferencedAssemblies(HashSet<string> newModulePaths)
        {
            try
            {
                // Get the environment dictionary from AppDomain
                const string envDictKey = SessionManager.Constants.ENV_DICT_KEY;
                const string refedAssmsKey = SessionManager.Constants.REFED_ASSMS_KEY;

                lock (_envDictLock)
                {
                    var envDict = AppDomain.CurrentDomain.GetData(envDictKey) as IDictionary<object, object>;
                    if (envDict == null)
                        return;

                    // Get existing referenced assemblies
                    var existingAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (envDict.ContainsKey(refedAssmsKey))
                    {
                        var existingValue = envDict[refedAssmsKey] as string;
                        if (!string.IsNullOrEmpty(existingValue))
                        {
                            foreach (var path in existingValue.Split(Path.PathSeparator))
                            {
                                if (!string.IsNullOrWhiteSpace(path))
                                    existingAssemblies.Add(path);
                            }
                        }
                    }

                    // Add new module paths
                    existingAssemblies.UnionWith(newModulePaths);

                    // Update the environment dictionary
                    var updatedValue = string.Join(Path.PathSeparator.ToString(), existingAssemblies);
                    envDict[refedAssmsKey] = updatedValue;
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"Failed to update referenced assemblies in AppDomain: {ex.Message}");
            }
        }

        /// <summary>
        /// Builds an extension assembly using the Roslyn compiler (C# code generation approach).
        /// </summary>
        /// <param name="extension">The parsed extension to build.</param>
        /// <param name="outputPath">The output path for the compiled assembly.</param>
        /// <param name="libraryExtensions">Optional library extensions to reference.</param>
        /// <param name="rocketMode">Whether rocket mode is enabled globally.</param>
        /// <exception cref="Exception">Thrown when Roslyn compilation fails.</exception>
        private void BuildWithRoslyn(ParsedExtension extension, string outputPath, IEnumerable<ParsedExtension> libraryExtensions, bool rocketMode)
        {
            var generator = new RoslynCommandTypeGenerator(_logger);
            string code = generator.GenerateExtensionCode(extension, _revitVersion, libraryExtensions, rocketMode);
            WriteSource(Path.Combine(Path.GetDirectoryName(outputPath), $"{extension.Name}.cs"), code);

            var succeeded = IsolatedRoslyn.CompileExtensionAssembly(
                code,
                Path.GetFileNameWithoutExtension(outputPath),
                outputPath,
                ResolveRoslynReferences(),
                out var errors);

            if (!succeeded)
            {
                _logger.Error($"Roslyn compilation failed for: {extension.Name}");
                foreach (var error in errors)
                    _logger.Error($"  {error}");
                throw new Exception("Roslyn compilation failed.");
            }
        }

        /// <summary>
        /// Keeps the generated source next to the assembly for inspection. Nothing reads it, and every
        /// session of this Revit year writes the same file, so a file in use is left alone.
        /// </summary>
        internal void WriteSource(string path, string code)
        {
            try
            {
                File.WriteAllText(path, code);
                _logger.Debug($"Generated C# code file: {path}");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _logger.Debug($"Did not write C# code file: {path} | {ex.Message}");
            }
        }

        /// <summary>
        /// Resolves and returns the reference paths required for Roslyn compilation.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Includes references to core .NET assemblies, Revit API assemblies, and pyRevit runtime.
        /// </para>
        /// <para>
        /// Perf fix for #3268 issue #3: these paths never change during a Revit session, so they
        /// are resolved once and cached statically.  A version guard ensures correctness if the
        /// static field somehow survives across different Revit version contexts (it won't in
        /// practice, but defensive coding costs nothing here).  The metadata read from them is
        /// cached by <c>ExtensionAssemblyCompiler</c>.  A missing file surfaces when the
        /// compilation reads it, not here.
        /// </para>
        /// </remarks>
        /// <returns>A list of reference assembly paths for the Roslyn compiler.</returns>
        private static List<string> _cachedRoslynRefs;
        private static string _cachedRoslynRefsVersion;
        private static readonly object _roslynRefsLock = new object();

        private List<string> ResolveRoslynReferences()
        {
            // Fast path — already cached for this Revit version
            if (_cachedRoslynRefs != null && _cachedRoslynRefsVersion == _revitVersion)
                return _cachedRoslynRefs;

            lock (_roslynRefsLock)
            {
                if (_cachedRoslynRefs != null && _cachedRoslynRefsVersion == _revitVersion)
                    return _cachedRoslynRefs;

                string baseDir = _baseDir;
                var refs = new List<string>
                {
                    typeof(object).Assembly.Location,
                    typeof(Console).Assembly.Location,
                    Path.Combine(AppContext.BaseDirectory, "RevitAPI.dll"),
                    Path.Combine(AppContext.BaseDirectory, "RevitAPIUI.dll"),
                    Path.Combine(baseDir, $"PyRevitLabs.PyRevit.Runtime.{_revitVersion}.dll")
                };
                string sys = Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location), "System.Runtime.dll");
                if (File.Exists(sys)) refs.Add(sys);

                _cachedRoslynRefs = refs;
                _cachedRoslynRefsVersion = _revitVersion;
                return _cachedRoslynRefs;
            }
        }

        /// <summary>
        /// Generates a stable SHA1 hash from the input string.
        /// </summary>
        /// <param name="input">The assembly cache inputs to hash.</param>
        /// <returns>A 40-character lowercase hexadecimal string representing the SHA1 hash.</returns>
        private static string GetStableHash(string input)
        {
            using var sha1 = System.Security.Cryptography.SHA1.Create();
            var hash = sha1.ComputeHash(Encoding.UTF8.GetBytes(input));
            return BitConverter.ToString(hash).Replace("-", string.Empty).ToLowerInvariant();
        }

        // Cache invalidation must trigger when emitted command types change, but not on
        // every local rebuild. Do not mix in the DLL file write time: that forced every
        // extension to recompile on each loader rebuild.
        // Bump CommandTypeGeneratorSchema when generation logic changes without a
        // pyRevit version bump. Library-extension directories are hashed separately
        // in strategySeed so adding/removing a .lib or nested lib/ also invalidates.
        private const string CommandTypeGeneratorSchema = "ancestor-search-paths-1";

        private static readonly string _assemblyBuildFingerprint = ComputeAssemblyBuildFingerprint();

        private static string GetAssemblyBuildFingerprint() => _assemblyBuildFingerprint;

        private string GetRuntimeBuildFingerprint()
        {
            try
            {
                var runtimePath = Path.Combine(_baseDir, $"pyRevitLabs.PyRevit.Runtime.{_revitVersion}.dll");
                return AssemblyName.GetAssemblyName(runtimePath).Version?.ToString() ?? "0";
            }
            catch
            {
                return "0";
            }
        }

        private static string ComputeAssemblyBuildFingerprint()
        {
            try
            {
                var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0";
                return version + "|" + CommandTypeGeneratorSchema;
            }
            catch
            {
                return "0|" + CommandTypeGeneratorSchema;
            }
        }

        /// <summary>
        /// Loads an assembly into the current AppDomain.
        /// </summary>
        /// <param name="info">Information about the assembly to load.</param>
        /// <exception cref="FileNotFoundException">Thrown when the assembly file is not found.</exception>
        /// <exception cref="Exception">Thrown when assembly loading fails.</exception>
        public void LoadAssembly(ExtensionAssemblyInfo info)
        {
            if (!File.Exists(info.Location))
                throw new FileNotFoundException("Assembly not found", info.Location);
            Assembly.LoadFrom(info.Location);
        }
    }
}
