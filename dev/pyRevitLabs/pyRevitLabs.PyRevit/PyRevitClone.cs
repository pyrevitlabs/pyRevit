using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Linq;
using System.Reflection;

using pyRevitLabs.Common;
using pyRevitLabs.Common.Extensions;
using pyRevitLabs.TargetApps.Revit;

using Nett;
using pyRevitLabs.NLog;

namespace pyRevitLabs.PyRevit {
    public struct PyRevitCloneFromImageArgs {
        public string Url;
        public string BranchName;
        public string DeploymentName;

        public override string ToString() {
            return string.Format("Url: \"{0}\" | Branch: \"{1}\" | Deployment: \"{2}\"", Url, BranchName, DeploymentName);
        }
    }

    public class PyRevitClone {
        // private logger and data
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();

        private static readonly List<string> reservedNames = new List<string>()
        {
            "git", "pyrevit",
            "blog", "docs", "source", "youtube", "support", "env", "clone", "clones",
            "add", "forget", "rename", "delete", "branch", "commit", "version",
            "attach", "attatched", "detached",
            "extend", "extensions", "search", "install", "uninstall", "update", "paths", "revits",
            "config", "configs", "logs", "none", "verbose", "debug", "allowremotedll", "checkupdates",
            "autoupdate", "rocketmode", "filelogging", "loadbeta", "telemetry", "enable", "disable",
            "file", "server", "outputcss", "seed"
        };

        // constructors
        public PyRevitClone(string clonePath, string name = null) {
            var _clonePath = FindValidClonePathAbove(clonePath) ?? throw new PyRevitException(
                    $"Path does not point to a valid clone \"{clonePath}\"");
            ClonePath = _clonePath.NormalizeAsPath();

            if (name == null) {
                Name = string.Format("Unnamed-{0}", ClonePath.GenerateMD5Hash().GetHashShort());
            }
            else if (reservedNames.Contains(name)) {
                throw new PyRevitException(string.Format("Name \"{0}\" is reserved.", name));
            }
            else {
                Name = name;
            }
        }

        // properties
        public string Name { get; private set; }

        public string ClonePath { get; private set; }

        public string ExtensionsPath => GetExtensionsPath(ClonePath);

        public override string ToString() {
            var deployName = IsRepoDeploy ? null : Deployment?.Name;
            var deploy = string.IsNullOrEmpty(deployName) ? "" : $"| Deploy: \"{deployName}\" ";
            return $"{Name} {deploy}| Branch: \"{Branch}\" | Version: \"{ModuleVersion}\" | Path: \"{ClonePath}\"";
        }

        public bool IsRepoDeploy {
            get {
                try {
                    return IsDeployedWithRepo(ClonePath);
                }
                catch {
                    return false;
                }
            }
        }

        public bool IsValid => IsCloneValid(ClonePath);

        public bool HasDeployments => VerifyHasDeployments(ClonePath);

        public string ModuleVersion => GetDeployedVersion(ClonePath);

        public string Branch => IsRepoDeploy ? GetBranch(ClonePath) : GetDeployedBranch(ClonePath);

        public string Tag => GetTag(ClonePath);

        public string Commit => GetCommit(ClonePath);

        public string ShortCommit => Commit?.GetHashShort();

        public string Origin => GetOrigin(ClonePath);

        public PyRevitDeployment Deployment => GetCurrentDeployment(ClonePath);

        // equality checks
        public override bool Equals(object obj) {
            if (ReferenceEquals(this, obj))
                return true;
            return obj is PyRevitClone other && ClonePath.IsSamePathAs(other.ClonePath);
        }

        public override int GetHashCode() {
            return StringComparer.OrdinalIgnoreCase.GetHashCode(ClonePath.ToComparablePath() ?? ClonePath);
        }

        public bool Matches(string copyNameOrPath) {
            if (Name.ToLower() == copyNameOrPath.ToLower())
                return true;
            try {
                return ClonePath.IsSamePathAs(copyNameOrPath);
            }
            catch {
                return false;
            }
        }

        public void Rename(string newName) {
            if (newName != null)
                Name = newName;
        }

        public List<PyRevitEngine> GetEngines() => GetEngines(ClonePath);

        public List<PyRevitEngine> GetEngines(bool isNetCore) => GetEngines(ClonePath, isNetCore);

        public PyRevitEngine GetEngine(int revitYear, PyRevitEngineVersion engineVer) => GetEngine(revitYear, ClonePath, engineVer: engineVer);

        public PyRevitEngine GetCPythonEngine(PyRevitEngineVersion engineVer) => GetCPythonEngine(ClonePath, engineVer);

        public IEnumerable<PyRevitEngine> GetCPythonEngines() => GetCPythonEngines(ClonePath);

        public PyRevitEngine GetConfiguredEngine(string engineId) => GetConfiguredEngine(ClonePath, engineId);

        public List<PyRevitEngine> GetConfiguredEngines() => GetConfiguredEngines(ClonePath);

        public List<PyRevitDeployment> GetConfiguredDeployments() => GetConfiguredDeployments(ClonePath);

        public void SetBranch(string branchName) => SetBranch(ClonePath, branchName);

        public void SetTag(string tagName) => SetTag(ClonePath, tagName);

        public void SetCommit(string commitHash) => SetCommit(ClonePath, commitHash);

        public void SetOrigin(string originUrl) => SetOrigin(ClonePath, originUrl);

        public PyRevitCloneFromImageArgs DeploymentArgs => ReadDeploymentArgs(ClonePath);

        public List<PyRevitExtension> GetExtensions() => GetExtensions(ClonePath);

        public PyRevitExtension GetExtension(string searchPattern) => GetExtension(ClonePath, searchPattern);

        // static methods ============================================================================================
        // determine if this is a git repo
        /// <summary>
        /// True when the clone is a git checkout: its <c>.git</c> is a folder, or, in a git worktree
        /// or submodule, a file whose <c>gitdir:</c> line points at an existing folder.
        /// </summary>
        public static bool IsDeployedWithRepo(string clonePath) {
            var gitPath = Path.Combine(clonePath, PyRevitLabsConsts.DefaultGitDirName);
            if (CommonUtils.VerifyPath(gitPath))
                return true;
            if (!File.Exists(gitPath))
                return false;
            const string gitDirPrefix = "gitdir:";
            var pointer = File.ReadLines(gitPath).FirstOrDefault()?.Trim();
            if (pointer is null || !pointer.StartsWith(gitDirPrefix, StringComparison.Ordinal))
                return false;
            var gitDir = pointer.Substring(gitDirPrefix.Length).Trim();
            return gitDir.Length > 0 && Directory.Exists(Path.Combine(clonePath, gitDir));
        }

        // get extensions path
        public static string GetExtensionsPath(string clonePath) =>
            Path.Combine(clonePath, PyRevitConsts.ExtensionsDirName).NormalizeAsPath();

        // get pyrevitlib path
        public static string GetPyRevitLibPath(string clonePath) =>
            Path.Combine(clonePath, PyRevitConsts.LibDirName).NormalizeAsPath();

        // get pyrevitlib/pyrevit path
        public static string GetPyRevitPath(string clonePath) =>
            Path.Combine(GetPyRevitLibPath(clonePath), PyRevitConsts.ModuleDirName).NormalizeAsPath();

        // get pyrevitlib/pyrevit/version path
        public static string GetPyRevitVersionFilePath(string clonePath) =>
            Path.Combine(GetPyRevitPath(clonePath), PyRevitConsts.VersionFilename).NormalizeAsPath();

        // get pyRevitFile path
        public static string GetPyRevitFilePath(string clonePath) {
            var prFile = Path.Combine(clonePath, PyRevitConsts.PyRevitfileFilename);
            if (File.Exists(prFile))
                return prFile;

            return null;
        }

        // check if path is valid pyrevit clone
        // @handled @logs
        public static void VerifyCloneValidity(string clonePath) {
            if (string.IsNullOrEmpty(clonePath)) {
                throw new PyRevitException("Clone path can not be null.");
            }

            var normClonePath = clonePath.NormalizeAsPath();
            if (!CommonUtils.VerifyPath(normClonePath)) {
                throw new pyRevitResourceMissingException(normClonePath);
            }

            // determine clone validity based on directory availability
            var pyrevitDir = GetPyRevitPath(normClonePath);
            if (!CommonUtils.VerifyPath(pyrevitDir)) {
                throw new pyRevitInvalidPyRevitCloneException(normClonePath);
            }
            // if is a repo, and repo is NOT valid, throw an exception
            if (IsDeployedWithRepo(normClonePath) && !GitInstaller.IsValidRepo(normClonePath)) {
                throw new pyRevitInvalidGitCloneException(normClonePath);
            }

            logger.Debug("Valid pyRevit clone \"{0}\"", normClonePath);
        }

        // get clone from manifest file
        public static PyRevitClone GetCloneFromManifest(RevitAddonManifest manifest) {
            return new PyRevitClone(Path.GetDirectoryName(manifest.Assembly));
        }

        // return true of false for clone validity
        public static bool IsCloneValid(string clonePath) {
            try {
                VerifyCloneValidity(clonePath);
                return true;
            }
            catch (Exception ex) {
                logger.Debug("Invalid pyRevit clone. | {0}", ex.Message);
                return false;
            }
        }

        // get engine from clone path
        // returns latest with default engineVer value
        // @handled @logs
        public static PyRevitEngine GetEngine(int revitYear, string clonePath, PyRevitEngineVersion engineVer) {
            logger.Debug("Finding engine \"{0}\" path in \"{1}\"", engineVer, clonePath);
            var isNetCore = revitYear >= 2025;
            if (engineVer == PyRevitEngineVersion.Default) {
                return GetDefaultEngine(isNetCore, clonePath);
            }
            try {
                return GetEngines(clonePath, isNetCore).Single(x => x.Version == engineVer);
            }
            catch (InvalidOperationException) {
                throw new PyRevitException(
                    $"Can not find engine or more than one engine found with specified version \"{engineVer.Version}\"");
            }
        }

        public static PyRevitEngine GetCPythonEngine(string clonePath, PyRevitEngineVersion engineVer) {
            logger.Debug("Finding engine \"{0}\" path in \"{1}\"", engineVer, clonePath);
            try {
                return GetCPythonEngines(clonePath).Single(x => x.Version == engineVer);
            }
            catch (InvalidOperationException) {
                throw new PyRevitException(
                    $"Can not find engine or more than one CPython engine found with specified version \"{engineVer.Version}\"");
            }
        }

        /// <summary>
        /// The CPython engine that runs <c>#! python3</c> scripts of the clone: the one with the
        /// <paramref name="configuredVersion"/> when the clone has it, otherwise its newest, as
        /// <c>user_config.get_active_cpython_engine</c> picks it in a session.
        /// </summary>
        /// <returns>Null when the clone has no CPython engine.</returns>
        public static PyRevitEngine GetActiveCPythonEngine(string clonePath, int configuredVersion) {
            var engines = GetCPythonEngines(clonePath).ToList();
            return engines.FirstOrDefault(x => x.Version == configuredVersion)
                ?? engines.OrderByDescending(x => x.Version.Version).FirstOrDefault();
        }

        public static IEnumerable<PyRevitEngine> GetCPythonEngines(string clonePath) {
            return GetEngines(clonePath).Where(x => !x.Runtime);
        }

        private static PyRevitEngine GetDefaultEngine(bool isNetCore, string clonePath) {
            var eng = GetEngines(clonePath, isNetCore).FirstOrDefault(x => x.IsDefault);
            return eng is null ? throw new PyRevitException("Can not find default engine") : eng;
        }

        // get all engines from clone path
        // returns latest with default engineVer value
        // @handled @logs
        public static List<PyRevitEngine> GetEngines(string clonePath) {
            if (GetPyRevitFilePath(clonePath) != null) {
                return GetConfiguredEngines(clonePath);
            }
            logger.Debug("Finding engines in \"{0}\"", clonePath);
            return FindEngines(false, FindEnginesDirectory(PyRevitConsts.NetFxFolder, clonePath))
                .Union(FindEngines(true, FindEnginesDirectory(PyRevitConsts.NetCoreFolder, clonePath)))
                .ToList();
        }

        public static List<PyRevitEngine> GetEngines(string clonePath, bool isNetCore) {
            if (GetPyRevitFilePath(clonePath) != null) {
                return GetConfiguredEngines(clonePath).Where(e => e.IsNetCore == isNetCore).ToList();
            }
            logger.Debug("Finding engines in \"{0}\"", clonePath);
            var dir = isNetCore ? PyRevitConsts.NetCoreFolder : PyRevitConsts.NetFxFolder;
            return FindEngines(isNetCore, FindEnginesDirectory(dir, clonePath));
        }

        public static PyRevitEngine GetConfiguredEngine(string clonePath, string engineId) {
            var engine = GetEngines(clonePath).FirstOrDefault(eng => eng.Id.ToLower() == engineId.ToLower());
            if (engine is null) {
                throw new PyRevitException($"Can not find engine \"{engineId}\"");
            }
            return engine;
        }

        // extract deployment config from pyRevitfile inside the clone
        public static List<PyRevitEngine> GetConfiguredEngines(string clonePath) {
            var engines = new List<PyRevitEngine>();

            var prFile = GetPyRevitFilePath(clonePath);
            try {
                TomlTable table = Toml.ReadFile(prFile);
                var enginesCfgs = table.Get<TomlTable>("engines");
                foreach (var engineCfg in enginesCfgs) {
                    logger.Debug("Engine configuration found: {0}", engineCfg.Key);
                    var infoTable = engineCfg.Value as TomlTable;
                    foreach (KeyValuePair<string, TomlObject> entry in infoTable)
                        logger.Debug("\"{0}\" : \"{1}\"", entry.Key, entry.Value);

                    string kernel = infoTable["kernel"].Get<string>();
                    if (kernel.Equals("cpython", StringComparison.CurrentCultureIgnoreCase)) {
                        var cenginesDir = Path.Combine(
                            clonePath,
                            PyRevitConsts.BinDirName,
                            PyRevitConsts.BinCEnginesDirName);
                        AddEngine(engines, engineCfg, infoTable, cenginesDir, false);
                    }
                    else {
                        string enginesDir = Path.Combine(
                            clonePath,
                            PyRevitConsts.BinDirName,
                            PyRevitConsts.NetFxFolder,
                            PyRevitConsts.BinEnginesDirName);
                        AddEngine(engines, engineCfg, infoTable, enginesDir, false);

                        enginesDir = Path.Combine(
                            clonePath,
                            PyRevitConsts.BinDirName,
                            PyRevitConsts.NetCoreFolder,
                            PyRevitConsts.BinEnginesDirName);
                        AddEngine(engines, engineCfg, infoTable, enginesDir, true);
                    }
                }
            }
            catch (Exception ex) {
                logger.Debug(string.Format("Error parsing clone \"{0}\" engines configs from \"{1}\" | {2}",
                    clonePath, prFile, ex.Message));
            }

            return engines;
        }

        private static void AddEngine(List<PyRevitEngine> engines, KeyValuePair<string, TomlObject> engineCfg, TomlTable infoTable, string enginesDir, bool netcore) {
            engines.Add(
                new PyRevitEngine(
                    id: engineCfg.Key,
                    engineVer: new PyRevitEngineVersion(infoTable["version"].Get<int>()),
                    runtime: infoTable.TryGetValue("runtime") != null
                        ? infoTable["runtime"].Get<bool>()
                        : true, // be flexible since its a new feature
                    enginePath: Path.Combine(enginesDir, infoTable["path"].Get<string>()),
                    assemblyName: infoTable.TryGetValue("assembly") != null
                        ? infoTable["assembly"].Get<string>()
                        : PyRevitConsts.LegacyEngineDllName, // be flexible since its a new feature
                    kernelName: infoTable["kernel"].Get<string>(),
                    engineDescription: infoTable["description"].Get<string>(),
                    isDefault: engineCfg.Key.Contains("DEFAULT"),
                    isNetCore: netcore
                )
            );
        }

        // extract deployment config from pyRevitfile inside the clone
        public static List<PyRevitDeployment> GetConfiguredDeployments(string clonePath) {
            var deps = new List<PyRevitDeployment>();

            var prFile = GetPyRevitFilePath(clonePath);
            try {
                TomlTable table = Toml.ReadFile(prFile);
                var depCfgs = table.Get<TomlTable>("deployments");
                foreach (KeyValuePair<string, TomlObject> entry in depCfgs) {
                    logger.Debug("\"{0}\" : \"{1}\"", entry.Key, entry.Value);
                    deps.Add(
                        new PyRevitDeployment(entry.Key,
                            new List<string>(((TomlArray)entry.Value).To<string>()))
                    );
                }
            }
            catch (Exception ex) {
                logger.Debug(string.Format("Error parsing clone \"{0}\" deployment configs at \"{1}\" | {2}",
                    clonePath, prFile, ex.Message));
            }

            return deps;
        }

        // get currently deployed deployment
        public static PyRevitDeployment GetCurrentDeployment(string clonePath) {
            var cloneArgs = ReadDeploymentArgs(clonePath);
            foreach (var dep in GetConfiguredDeployments(clonePath))
                if (dep.Name == cloneArgs.DeploymentName)
                    return dep;
            return null;
        }

        public static bool VerifyHasDeployments(string clonePath) {
            return GetConfiguredDeployments(clonePath).Count > 0;
        }

        /// <summary>
        /// Gets the version of the build a deployed clone would actually run.
        /// </summary>
        /// <remarks>
        /// The clone's built assemblies are authoritative: a clone whose <c>bin/</c> came from a
        /// release image or from CI artifacts ships a source tree stamped with a different build
        /// number, and reporting that would misidentify the binaries the clone runs. The version
        /// file stays as the fallback for clones that were never built.
        /// <para>
        /// A clone serves Revit years from both the <c>netfx</c> and the <c>netcore</c> tree at
        /// once, so this year-agnostic form has no single host to answer for. Both trees are
        /// stamped from the single <c>&lt;Version&gt;</c> property in
        /// <c>dev/Directory.Build.props</c> by one build pipeline pass and therefore agree; the
        /// order below only decides the answer for a hand-assembled <c>bin/</c>, which no build
        /// produces. Callers that do know the host framework must use
        /// <see cref="GetDeployedVersion(string, bool?)"/>, and the surfaces that must identify
        /// one specific host read the Runtime assembly loaded for that host instead.
        /// </para>
        /// </remarks>
        /// <param name="clonePath">Root of the clone to report on.</param>
        /// <returns>
        /// Build version of the clone's assemblies, else the version file content, else
        /// "Unknown".
        /// </returns>
        public static string GetDeployedVersion(string clonePath) {
            return GetDeployedVersion(clonePath, null);
        }

        /// <summary>
        /// Gets the version of the build a deployed clone would actually run on one framework.
        /// </summary>
        /// <param name="clonePath">Root of the clone to report on.</param>
        /// <param name="isNetCore">
        /// Framework the reporting host runs on, or null when it is not known and any framework
        /// will do.
        /// </param>
        /// <returns>
        /// Build version of the clone's assemblies for that framework, else the version file
        /// content, else "Unknown".
        /// </returns>
        public static string GetDeployedVersion(string clonePath, bool? isNetCore) {
            VerifyCloneValidity(clonePath);

            foreach (var runtimeAssembly in GetBuiltRuntimeAssemblyPaths(clonePath, isNetCore)) {
                var buildVersion = PyRevitBuildVersion.FromAssemblyFile(runtimeAssembly);
                if (!string.IsNullOrEmpty(buildVersion))
                    return buildVersion;
            }

            var vesionFile = GetPyRevitVersionFilePath(clonePath);
            if (CommonUtils.VerifyFile(vesionFile))
                return File.ReadAllText(vesionFile).Trim();
            else
                return "Unknown";
        }

        private static IEnumerable<string> GetBuiltRuntimeAssemblyPaths(string clonePath, bool? isNetCore) {
            IEnumerable<string> frameworkFolders = isNetCore.HasValue
                ? new[] { isNetCore.Value ? PyRevitConsts.NetCoreFolder : PyRevitConsts.NetFxFolder }
                : new[] { PyRevitConsts.NetCoreFolder, PyRevitConsts.NetFxFolder };

            foreach (var frameworkFolder in frameworkFolders)
                yield return Path.Combine(
                    clonePath, PyRevitConsts.BinDirName, frameworkFolder, "pyRevitLabs.PyRevit.dll");
        }

        // get branch from deployed clone
        // @handled @logs
        public static string GetDeployedBranch(string clonePath) {
            var cloneArgs = ReadDeploymentArgs(clonePath);
            return cloneArgs.BranchName;
        }

        // get checkedout branch in git repo
        // @handled @logs
        public static string GetBranch(string clonePath) {
            VerifyCloneValidity(clonePath);
            return GitInstaller.GetCheckedoutBranch(clonePath);
        }

        // get checkedout version in git repo
        // @handled @logs
        public static string GetTag(string clonePath) {
            // TODO: implement get version
            throw new NotImplementedException();
        }

        // get checkedout branch in git repo
        // @handled @logs
        public static string GetCommit(string clonePath) {
            VerifyCloneValidity(clonePath);
            return GitInstaller.GetHeadCommit(clonePath);
        }

        // get origin remote url
        // @handled @logs
        public static string GetOrigin(string clonePath) {
            VerifyCloneValidity(clonePath);
            return GitInstaller.GetRemoteUrl(clonePath, PyRevitConsts.DefaultCloneRemoteName);
        }

        // checkout branch in git repo
        // @handled @logs
        public static void SetBranch(string clonePath, string branchName) {
            VerifyCloneValidity(clonePath);
            if (branchName != null)
                GitInstaller.CheckoutBranch(clonePath, branchName);
        }

        // rebase clone to specific tag
        // @handled @logs
        public static void SetTag(string clonePath, string tagName) {
            VerifyCloneValidity(clonePath);
            if (tagName != null)
                GitInstaller.RebaseToTag(clonePath, tagName);
        }

        // rebase clone to specific commit
        // @handled @logs
        public static void SetCommit(string clonePath, string commitHash) {
            VerifyCloneValidity(clonePath);
            if (commitHash != null)
                GitInstaller.RebaseToCommit(clonePath, commitHash);
        }

        // set origin url to new url
        // @handled @logs
        public static void SetOrigin(string clonePath, string originUrl) {
            VerifyCloneValidity(clonePath);
            if (originUrl != null)
                GitInstaller.SetRemoteUrl(clonePath, PyRevitConsts.DefaultCloneRemoteName, originUrl);
        }

        // get list of builtin extensions
        // @handled @logs
        public static List<PyRevitExtension> GetExtensions(string clonePath) {
            VerifyCloneValidity(clonePath);
            return PyRevitExtensions.FindExtensions(PyRevitClone.GetExtensionsPath(clonePath));
        }

        // get a specific builtin extension
        // @handled @logs
        public static PyRevitExtension GetExtension(string clonePath, string searchPattern) {
            VerifyCloneValidity(clonePath);
            return PyRevitExtensions.FindExtension(PyRevitClone.GetExtensionsPath(clonePath), searchPattern);
        }

        // check if given assembly belongs to pyrevit
        public static bool IsPyRevitAssembly(Assembly assm) {
            try {
                var clone = new PyRevitClone(Path.GetDirectoryName(assm.Location));
                return true;
            }
            catch {
                return false;
            }
        }

        // private:
        private static PyRevitCloneFromImageArgs ReadDeploymentArgs(string clonePath) {
            var cloneMemoryFilePath = Path.Combine(clonePath, PyRevitConsts.DeployFromImageConfigsFilename);
            logger.Debug("Reading image clone parmeters from \"{0}\"", cloneMemoryFilePath);

            try {
                var contents = File.ReadAllLines(cloneMemoryFilePath);
                logger.Debug("Image Path: \"{0}\"", contents[0]);
                logger.Debug("Branch: \"{0}\"", contents[1]);
                logger.Debug("Deployment: \"{0}\"", contents[2]);

                var args = new PyRevitCloneFromImageArgs {
                    Url = contents[0] == string.Empty ? PyRevitLabsConsts.OriginalRepoGitPath : contents[0],
                    BranchName = contents[1] == string.Empty ? PyRevitLabsConsts.TargetBranch : contents[1],
                    DeploymentName = contents[2] == string.Empty ? null : contents[2]
                };
                logger.Debug(args);

                return args;
            }
            catch (Exception ex) {
                throw new PyRevitException(string.Format("Error reading deployment arguments from \"{0}\" | {1}",
                    clonePath, ex.Message));
            }
        }

        // find valid clone directory upstream
        private static string FindValidClonePathAbove(string startingPath) {
            logger.Debug("Searching for valid clones above: {0}", startingPath);
            string testPath = startingPath;
            while (!IsCloneValid(testPath)) {
                testPath = Path.GetDirectoryName(testPath);
                if (testPath is null || testPath == string.Empty)
                    return null;
            }

            logger.Debug("Valid clone found at: {0}", testPath);
            return testPath;
        }

        // find all engines under a given engine path
        // @handled @logs
        private static List<PyRevitEngine> FindEngines(bool isNetCore, string enginesDir) {
            // engines are stored in directory named XXX based on engine version (e.g. 2711)
            var engines = new List<PyRevitEngine>();
            var engineFinder = new Regex(@"\d\d\d");

            if (CommonUtils.VerifyPath(enginesDir)) {
                foreach (string engineDir in Directory.GetDirectories(enginesDir)) {
                    var engineDirName = Path.GetFileName(engineDir);
                    var m = engineFinder.Match(engineDirName);
                    if (m.Success) {
                        logger.Debug("Engine found \"{0}\":\"{1}\"", engineDirName, engineDir);

                        // this method is for legacy repos. since engine configuration file is not available in
                        // legacy repos, it needs to decide whether an engine could be used for runtime or not
                        // assumes anything between python 2.7.* and 2.9.9 is IronPython
                        bool runtime = false;
                        if (int.TryParse(m.Value, out var engineVer))
                            if (engineVer > 270 && engineVer < 300)
                                runtime = true;

                        engines.Add(
                            new PyRevitEngine(
                                id: engineDirName,
                                engineVer: (PyRevitEngineVersion)engineVer,
                                runtime: runtime,
                                enginePath: engineDir,
                                isNetCore: isNetCore)
                        );
                    }
                }
            }
            else
                throw new pyRevitResourceMissingException(enginesDir);

            return engines;
        }

        // find engine path based on repo directory configs
        // @handled @logs
        private static string FindEnginesDirectory(string netFolder, string clonePath) {
            // determine repo version based on directory availability
            string enginesDir = Path.Combine(clonePath,
                PyRevitConsts.BinDirName,
                netFolder,
                PyRevitConsts.BinEnginesDirName);
            if (!CommonUtils.VerifyPath(enginesDir)) {
                enginesDir = Path.Combine(clonePath,
                    PyRevitConsts.LibDirName,
                    PyRevitConsts.ModuleDirName,
                    PyRevitConsts.ModuleLoaderDirName,
                    PyRevitConsts.ModuleLegacyAddinDirName);
                if (!CommonUtils.VerifyPath(enginesDir))
                    throw new pyRevitInvalidGitCloneException(clonePath);
            }

            return enginesDir;
        }
    }
}
