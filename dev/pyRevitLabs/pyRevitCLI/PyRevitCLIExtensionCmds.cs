using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Drawing;

using pyRevitLabs.Common;
using pyRevitLabs.CommonCLI;
using pyRevitLabs.Common.Extensions;
using pyRevitLabs.TargetApps.Revit;
using pyRevitLabs.PyRevit;
using pyRevitLabs.Language.Properties;

using pyRevitLabs.NLog;
using pyRevitLabs.Json;
using pyRevitLabs.Json.Serialization;

using Console = Colorful.Console;

namespace pyRevitCLI {
    internal static class PyRevitCLIExtensionCmds {
        static Logger logger = LogManager.GetCurrentClassLogger();

        internal static void
        PrintExtensions(IEnumerable<PyRevitExtension> extList = null, string headerPrefix = "Installed") {
            if (extList is null)
                extList = PyRevitExtensions.GetInstalledExtensions();

            PyRevitCLIAppCmds.PrintHeader(string.Format("{0} Extensions", headerPrefix));
            foreach (PyRevitExtension ext in extList.OrderBy(x => x.Name))
                Console.WriteLine(ext);
        }

        internal static void
        PrintExtensionDefinitions(string searchPattern, string headerPrefix = "Registered") {
            PyRevitCLIAppCmds.PrintHeader(string.Format("{0} Extensions", headerPrefix));
            foreach (PyRevitExtensionDefinition ext in PyRevitExtensions.LookupRegisteredExtensions(searchPattern))
                Console.WriteLine(ext);
        }

        internal static void
        PrintExtensionSearchPaths() {
            PyRevitCLIAppCmds.PrintHeader("Default Extension Search Path");
            Console.WriteLine(PyRevitConsts.DefaultExtensionsPath);
            PyRevitCLIAppCmds.PrintHeader("Extension Search Paths");
            foreach (var searchPath in PyRevitExtensions.GetRegisteredExtensionSearchPaths())
                Console.WriteLine(searchPath);
        }

        internal static void
        PrintExtensionLookupSources() {
            PyRevitCLIAppCmds.PrintHeader("Extension Sources - Default");
            Console.WriteLine(PyRevitExtensions.GetDefaultExtensionLookupSource());
            PyRevitCLIAppCmds.PrintHeader("Extension Sources - Additional");
            foreach (var extLookupSrc in PyRevitExtensions.GetRegisteredExtensionLookupSources())
                Console.WriteLine(extLookupSrc);
        }

        internal static void
        Extend(string extName, string destPath, string branchName) {
            var ext = PyRevitExtensions.FindRegisteredExtension(extName);
            if (ext != null) {
                logger.Debug("Matching extension found \"{0}\"", ext.Name);
                PyRevitExtensions.InstallExtension(ext, destPath, branchName);
            }
            else {
                if (Errors.LatestError == ErrorCodes.MoreThanOneItemMatched)
                    throw new PyRevitException(
                        string.Format("More than one extension matches the name \"{0}\"",
                                        extName));
                else
                    throw new PyRevitException(
                        string.Format("Not valid extension name or repo url \"{0}\"",
                                        extName));
            }

        }

        internal static void
        Extend(bool ui, bool lib, string extName, string destPath, string repoUrl, string branchName, GitInstallerCredentials credentials, bool persistCredentials = false) {
            PyRevitExtensionTypes extType = PyRevitExtensionTypes.Unknown;
            if (ui)
                extType = PyRevitExtensionTypes.UIExtension;
            else if (lib)
                extType = PyRevitExtensionTypes.LibraryExtension;

            PyRevitExtensions.InstallExtension(extName, extType, repoUrl, destPath, branchName, credentials);

            if (persistCredentials) {
                if (credentials is null)
                    logger.Warn("No credentials provided. Skipping saving credentials to config file.");
                else {
                    try {
                        PyRevitExtensions.SaveExtensionCredentials(extName, extType, credentials, repoUrl);
                        logger.Debug("Credentials for \"{0}\" are sealed with Windows DPAPI and stored in the "
                                     + "pyRevit config file. They are readable only by this Windows user, and "
                                     + "are lost if the user profile is rebuilt without a backup.", extName);
                    }
                    catch (Exception ex) {
                        logger.Warn(ex, "Failed to save credentials to the pyRevit config file. Extension was installed but credentials were not persisted.");
                    }
                }
            }
        }

        internal static void
        ProcessExtensionInfoCommands(string extName, bool info, bool help) {
            if (extName != null) {
                PyRevitExtensionDefinition extDef;
                try {
                    extDef = PyRevitExtensions.FindRegisteredExtension(extName, exactName: IsInstalledName(extName));
                }
                catch (PyRevitException notRegistered) {
                    var installed = PyRevitExtensions.FindInstalledExtensions(extName);
                    if (installed.Count == 0)
                        throw new PyRevitException(string.Format(
                            "{0} in the extension sources, and no installed extension matches it", notRegistered.Message));
                    if (installed.Count > 1)
                        Console.WriteLine(string.Format("More than one installed extension matches \"{0}\": {1}",
                                                        extName, string.Join(", ", installed.Select(ext => ext.Name))));
                    else
                        PrintOrOpenInstalledExtension(installed[0], info, help);
                    return;
                }

                if (Errors.LatestError == ErrorCodes.MoreThanOneItemMatched)
                    logger.Warn("More than one extension matches the search pattern \"{0}\"", extName);
                else {
                    if (info && extDef != null)
                        Console.WriteLine(extDef.ToString());
                    else if (help && extDef != null) {
                        if (string.IsNullOrWhiteSpace(extDef.Website))
                            logger.Error("Extension \"{0}\" has no website to open", extName);
                        else
                            CommonUtils.OpenWithShell(extDef.Website);
                    }
                }
            }
        }

        private static void PrintOrOpenInstalledExtension(PyRevitExtension installed, bool info, bool help) {
            if (info)
                Console.WriteLine(installed.ToString());
            else if (help) {
                if (string.IsNullOrWhiteSpace(installed.Website))
                    logger.Error("Extension \"{0}\" has no website to open", installed.Name);
                else
                    CommonUtils.OpenWithShell(installed.Website);
            }
        }

        internal static void
        ProcessExtensionOpenCommand(string cloneName, string extName) {
            if (extName != null) {
                PyRevitClone clone = null;
                if (cloneName != null)
                    clone = PyRevitClones.GetRegisteredClone(cloneName);

                PyRevitExtension ext;
                if (clone != null)
                    ext = PyRevitExtensions.GetShippedExtension(clone, extName);
                else
                    ext = PyRevitExtensions.GetInstalledExtension(extName);

                if (ext != null)
                    CommonUtils.OpenInExplorer(ext.InstallPath);
            }
        }

        internal static void
        DeleteExtension(string extName) {
            PyRevitExtensions.UninstallExtension(extName);
        }

        internal static void
        GetSetExtensionOrigin(string extName, string originUrl, bool reset) {
            if (extName != null) {
                var extension = PyRevitExtensions.GetInstalledExtension(extName);
                if (extension != null) {
                    if (reset) {
                        var ext = PyRevitExtensions.FindRegisteredExtension(extension.Name, exactName: true);
                        if (ext != null)
                            extension.SetOrigin(ext.Url);
                        else
                            throw new PyRevitException(
                                string.Format("Can not find the original url in the extension " +
                                              "database for extension \"{0}\"",
                                              extension.Name));
                    }
                    else if (originUrl != null) {
                        extension.SetOrigin(originUrl);
                    }
                    else {
                        Console.WriteLine(string.Format("Extension \"{0}\" origin is at \"{1}\"",
                                                        extension.Name, extension.Origin));
                    }
                }
            }
        }

        internal static void
        ForgetAllExtensionPaths(bool all, string searchPath) {
            if (all)
                foreach (string regSearchPath in PyRevitExtensions.GetRegisteredExtensionSearchPaths())
                    PyRevitExtensions.UnregisterExtensionSearchPath(regSearchPath);
            else
                PyRevitExtensions.UnregisterExtensionSearchPath(searchPath);
        }

        internal static void
        AddExtensionPath(string searchPath) {
            if (searchPath != null)
                PyRevitExtensions.RegisterExtensionSearchPath(searchPath);
        }

        internal static void
        ToggleExtension(bool enable, string cloneName, string extName) {
            if (extName != null) {
                PyRevitClone clone = null;
                if (cloneName != null)
                    clone = TryResolveShippedClone(cloneName);
                else if (!IsInstalledName(extName)) {
                    clone = FindAttachedCloneShipping(extName, exactName: true);
                    if (clone == null && !IsInstalledExtension(extName))
                        clone = FindAttachedCloneShipping(extName, exactName: false)
                                ?? throw new PyRevitException(string.Format(
                                    "Extension \"{0}\" is neither installed nor shipped with an attached clone. " +
                                    "To {1} an extension shipped with another clone, name the clone: " +
                                    "pyrevit extensions {1} <clone_name> {0}",
                                    extName, enable ? "enable" : "disable"));
                }

                if (enable) {
                    if (clone != null)
                        PyRevitExtensions.EnableShippedExtension(clone, extName);
                    else
                        PyRevitExtensions.EnableInstalledExtension(extName);
                }
                else {
                    if (clone != null)
                        PyRevitExtensions.DisableShippedExtension(clone, extName);
                    else
                        PyRevitExtensions.DisableInstalledExtension(extName);
                }
            }
        }

        private static bool HasName(PyRevitExtension ext, string extName) =>
            string.Equals(ext.Name, extName, StringComparison.OrdinalIgnoreCase);

        private static bool IsInstalledName(string extName) {
            try {
                return PyRevitExtensions.FindInstalledExtensions(extName).Any(ext => HasName(ext, extName));
            }
            catch (Exception unreadable) {
                logger.Debug("Can not read the name of every installed extension | {0}", unreadable.Message);
                return false;
            }
        }

        private static bool IsInstalledExtension(string extName) {
            try {
                PyRevitExtensions.GetInstalledExtension(extName);
                return true;
            }
            catch (PyRevitException) {
                return false;
            }
        }

        private static PyRevitClone FindAttachedCloneShipping(string extName, bool exactName) {
            foreach (var attachment in PyRevitAttachments.GetAttachments()) {
                var clone = attachment.Clone;
                if (clone is null)
                    continue;
                try {
                    if (HasName(clone.GetExtension(extName), extName) || !exactName)
                        return clone;
                }
                catch (Exception exception) {
                    logger.Debug("Clone \"{0}\" attached to Revit {1} does not ship \"{2}\" | {3}",
                                 clone.Name, attachment.Product.ProductYear, extName, exception.Message);
                }
            }
            return null;
        }

        private static PyRevitClone TryResolveShippedClone(string cloneName) {
            try {
                return PyRevitClones.GetRegisteredClone(cloneName);
            }
            catch {
                PyRevitClone fallbackClone = null;
                foreach (var attachment in PyRevitAttachments.GetAttachments()) {
                    try {
                        var manifestClone = PyRevitClone.GetCloneFromManifest(attachment.Manifest);
                        if (manifestClone.Matches(cloneName))
                            return manifestClone;
                        if (fallbackClone == null)
                            fallbackClone = manifestClone;
                    }
                    catch {
                        continue;
                    }
                }
                if (fallbackClone != null)
                    return new PyRevitClone(fallbackClone.ClonePath, name: cloneName);
                return null;
            }
        }

        internal static void
        ForgetExtensionLookupSources(bool all, string lookupPath) {
            if (all)
                PyRevitExtensions.UnregisterAllExtensionLookupSources();
            else if (lookupPath != null)
                PyRevitExtensions.UnregisterExtensionLookupSource(lookupPath);
        }

        internal static void
        AddExtensionLookupSource(string lookupPath) {
            if (lookupPath == null)
                return;

            PyRevitExtensions.RegisterExtensionLookupSource(lookupPath);
            try {
                PyRevitExtensions.VerifyExtensionLookupSource(lookupPath);
            }
            catch (PyRevitException ex) {
                Console.WriteLine(string.Format("Warning: source \"{0}\" was added but can not be used yet: {1}", lookupPath, ex.Message));
            }
        }

        internal static void
        UpdateExtension(bool all, string extName, bool check, GitInstallerCredentials credentials) {
            if (check)
                CheckExtensionUpdates(all, extName, credentials);
            else if (all)
                UpdateAllExtensions(credentials);
            else if (extName != null)
                PyRevitExtensions.UpdateExtension(extName, credentials);
        }

        /// <summary>
        /// Force updates every installed extension that is on a branch tracking a remote branch, and sets the
        /// process exit code to -1 when at least one update fails.
        /// </summary>
        /// <remarks>
        /// Any other extension is reported as skipped and does not count as a failure. A failed update does not
        /// stop the others.
        /// </remarks>
        private static void
        UpdateAllExtensions(GitInstallerCredentials credentials) {
            foreach (var ext in PyRevitExtensions.GetInstalledExtensions().OrderBy(x => x.Name)) {
                try {
                    if (TracksRemoteBranch(ext))
                        PyRevitExtensions.UpdateExtension(ext, credentials);
                    else
                        PrintSkippedExtension(ext);
                }
                catch (Exception ex) {
                    logger.Error("{0}: could not update | {1}", ext.Name, ex.Message);
                    Environment.ExitCode = -1;
                }
            }
        }

        /// <summary>
        /// Tells whether the extension is on a branch that tracks a remote branch. A folder with no <c>.git</c>
        /// does not; a <c>.git</c> that is not a repository throws, so that a damaged clone is not skipped.
        /// </summary>
        private static bool
        TracksRemoteBranch(PyRevitExtension ext) {
            var gitPath = Path.Combine(ext.InstallPath, ".git");
            if ((Directory.Exists(gitPath) || File.Exists(gitPath)) && !GitInstaller.IsValidRepo(ext.InstallPath))
                throw new PyRevitException(string.Format("\"{0}\" is not a valid Git repository", gitPath));
            return GitInstaller.HasConfiguredUpstream(ext.InstallPath);
        }

        private static void
        PrintSkippedExtension(PyRevitExtension ext) =>
            Console.WriteLine(string.Format("{0}: skipped, not on a branch that tracks a remote branch", ext.Name));

        /// <summary>
        /// Prints how far each requested extension is behind its remote and sets the process exit code:
        /// 0 when none is behind, <see cref="PyRevitCLIUpdateCheck.ExitCodeUpdateAvailable"/> when at least one is, and -1 when
        /// an extension could not be checked.
        /// </summary>
        /// <remarks>
        /// With <paramref name="all"/>, an extension that is not on a branch tracking a remote branch is
        /// reported as skipped and does not count as a failure, and a failed check does not stop the
        /// others. A single named extension that cannot be checked fails the command.
        /// </remarks>
        private static void
        CheckExtensionUpdates(bool all, string extName, GitInstallerCredentials credentials) {
            var extensions = all
                ? PyRevitExtensions.GetInstalledExtensions().OrderBy(x => x.Name).ToList()
                : new List<PyRevitExtension> { PyRevitExtensions.GetInstalledExtension(extName) };

            int exitCode = 0;
            foreach (var ext in extensions) {
                try {
                    if (all && !TracksRemoteBranch(ext)) {
                        PrintSkippedExtension(ext);
                        continue;
                    }

                    var result = PyRevitExtensions.CheckExtensionUpdate(ext, credentials);
                    Console.WriteLine(PyRevitCLIUpdateCheck.Describe(ext.Name, result));
                    if (result.UpdateAvailable && exitCode == 0)
                        exitCode = PyRevitCLIUpdateCheck.ExitCodeUpdateAvailable;
                }
                catch (Exception ex) when (all) {
                    logger.Error("{0}: could not check for updates | {1}", ext.Name, ex.Message);
                    exitCode = -1;
                }
            }
            Environment.ExitCode = exitCode;
        }
    }
}
