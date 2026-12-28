using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

using pyRevitLabs.Common;
using pyRevitLabs.Common.Extensions;
using pyRevitLabs.Configurations.Abstractions;
using pyRevitLabs.Configurations.Ini;
using pyRevitLabs.Configurations.Sections;
using pyRevitLabs.Configurations.Security;
using pyRevitLabs.Json.Linq;
using pyRevitLabs.NLog;
using Environment = System.Environment;

/*
 * There are 3 types of extension functions here 
 *  - Shipped extensions are the ones shipped as part of a clone (builtin) and specific to a clone
 *  - Installed extensions are installed globally in paths. All clones will see these extension
 *  - Registered extensions are extension metadata registered in json files. They ar used to extract info about an extension and find the install source
 */

namespace pyRevitLabs.PyRevit {
    public static class PyRevitExtensions {
        private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

        // managing extensions =======================================================================================
        private static bool IsSameName(string extName, string name) =>
            !string.IsNullOrEmpty(name) && string.Equals(extName, name, StringComparison.OrdinalIgnoreCase);

        private static List<T> WithExactName<T>(List<T> extensions, Func<T, string> nameOf, string name) =>
            extensions.Where(ext => IsSameName(nameOf(ext), name)).ToList();

        private static List<T> WithMatchingName<T>(List<T> extensions, Func<T, string> nameOf, string searchPattern) {
            var named = WithExactName(extensions, nameOf, searchPattern);
            try {
                var matcher = new Regex(searchPattern,
                                        RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace);
                return extensions.Where(ext => named.Contains(ext)
                                               || nameOf(ext) is string name && matcher.IsMatch(name)).ToList();
            }
            catch (ArgumentException ex) {
                if (named.Count == 0)
                    _logger.Warn("\"{0}\" is not a valid search pattern | {1}", searchPattern, ex.Message);
                return named;
            }
        }

        private static PyRevitExtension FindByName(IEnumerable<string> extensionFolders, string searchPattern) {
            var folders = extensionFolders.ToList();
            return WithExactName(ReadableExtensions(folders), ext => ext.Name, searchPattern).FirstOrDefault()
                ?? WithMatchingName(ReadExtensions(folders), ext => ext.Name, searchPattern).FirstOrDefault();
        }

        /// <summary>
        /// Reads the UI extensions directly under a directory, and then the library extensions.
        /// </summary>
        /// <exception cref="PyRevitException">The metadata of one can't be read.</exception>
        public static List<PyRevitExtension> FindExtensions(string searchPath) =>
            ReadExtensions(FindExtensionFolders(searchPath));

        private static IEnumerable<string> FindExtensionFolders(string searchPath) {
            _logger.Debug("Looking for installed extensions under \"{0}\"...", searchPath);
            foreach (var extPostFix in PyRevitExtension.GetAllExtentionDirExts()) {
                if (string.IsNullOrEmpty(extPostFix))
                    continue;
                foreach (var subdir in Directory.EnumerateDirectories(searchPath, "*" + extPostFix)) {
                    if (PyRevitExtension.IsExtensionDirectory(subdir)) {
                        _logger.Debug("Found installed extension \"{0}\"...", subdir);
                        yield return subdir;
                    }
                }
            }
        }

        private static List<PyRevitExtension> ReadExtensions(IEnumerable<string> folders) =>
            folders.Select(ReadExtension).ToList();

        private static List<PyRevitExtension> ReadableExtensions(IEnumerable<string> folders) =>
            folders.Select(ReadExtensionOrSkip).Where(ext => ext != null).ToList();

        private static PyRevitExtension ReadExtension(string folder) {
            try {
                var extension = new PyRevitExtension(folder);
                _logger.Debug("Read extension \"{0}\" in \"{1}\"", extension.Name, folder);
                return extension;
            }
            catch (Exception ex) {
                throw new PyRevitException(
                    string.Format("Can not read the metadata of extension \"{0}\" | {1}", folder, ex.Message), ex);
            }
        }

        private static PyRevitExtension ReadExtensionOrSkip(string folder) {
            try {
                return ReadExtension(folder);
            }
            catch (PyRevitException ex) {
                _logger.Warn("Skipped an extension. {0}", ex.Message);
                return null;
            }
        }

        /// <summary>
        /// Finds an extension under a directory: the one with exactly this name, or else the first one whose name
        /// matches the pattern.
        /// </summary>
        /// <exception cref="PyRevitException">
        /// No name matches, or none does exactly and the metadata of an extension can't be read. That one may be meant.
        /// </exception>
        public static PyRevitExtension FindExtension(string searchPath, string searchPattern) =>
            FindByName(FindExtensionFolders(searchPath), searchPattern)
            ?? throw new PyRevitException(string.Format("Can not find extension matching \"{0}\"", searchPattern));

        /// <summary>
        /// Lists the extensions of the first source that has any whose name matches the pattern: pyRevit's own list,
        /// then the registered sources. Without a pattern, the first source that lists any extension.
        /// </summary>
        // @handled @logs
        public static List<PyRevitExtensionDefinition> LookupRegisteredExtensions(string searchPattern = null) =>
            FirstMatches(GetExtensionLookupSources().Select(ReadExtensionLookupSource), searchPattern);

        private static IEnumerable<string> GetExtensionLookupSources() =>
            new[] { GetDefaultExtensionLookupSource() }.Concat(GetRegisteredExtensionLookupSources());

        private static List<PyRevitExtensionDefinition> ReadExtensionLookupSource(string source) {
            try {
                return LookupExtensionInDefinitionFile(source);
            }
            catch (Exception ex) {
                _logger.Error("Error looking up extensions in source \"{0}\" | {1}", source, ex.Message);
                return new List<PyRevitExtensionDefinition>();
            }
        }

        private static List<PyRevitExtensionDefinition> FirstMatches(
                IEnumerable<List<PyRevitExtensionDefinition>> sources, string searchPattern) =>
            sources.Select(listed => searchPattern is null
                               ? listed
                               : WithMatchingName(listed, ext => ext.Name, searchPattern))
                   .FirstOrDefault(matches => matches.Count > 0)
            ?? new List<PyRevitExtensionDefinition>();

        /// <summary>
        /// Finds an extension in the extension sources: the one with exactly this name in any of them, or else the
        /// only one whose name matches it as a pattern in the first source that has a match.
        /// </summary>
        /// <returns>
        /// Null when several names match, with <see cref="ErrorCodes.MoreThanOneItemMatched"/> as the latest error.
        /// </returns>
        /// <exception cref="PyRevitException">No name matches.</exception>
        // @handled @logs
        public static PyRevitExtensionDefinition FindRegisteredExtension(string extensionName) =>
            FindRegisteredExtension(extensionName, exactName: false);

        /// <inheritdoc cref="FindRegisteredExtension(string)"/>
        /// <param name="exactName">Accepts no other name.</param>
        public static PyRevitExtensionDefinition FindRegisteredExtension(string extensionName, bool exactName) {
            _logger.Debug("Looking up registered extension \"{0}\"...", extensionName);
            var sources = new List<List<PyRevitExtensionDefinition>>();
            var matchingExts = new List<PyRevitExtensionDefinition>();
            foreach (var source in GetExtensionLookupSources()) {
                var listed = ReadExtensionLookupSource(source);
                sources.Add(listed);
                matchingExts = WithExactName(listed, ext => ext.Name, extensionName);
                if (matchingExts.Count > 0)
                    break;
            }
            if (matchingExts.Count == 0 && !exactName)
                matchingExts = FirstMatches(sources, extensionName);
            if (matchingExts.Count == 0) {
                throw new PyRevitException(string.Format("Can not find extension \"{0}\"", extensionName));
            }
            else if (matchingExts.Count == 1) {
                _logger.Debug("Extension found \"{0}\"...", matchingExts[0].Name);
                return matchingExts[0];
            }
            else if (matchingExts.Count > 1)
                Errors.LatestError = ErrorCodes.MoreThanOneItemMatched;

            return null;
        }

        // return a list of installed extensions found under registered search paths
        // @handled @logs
        public static List<PyRevitExtension> GetInstalledExtensions(string searchPath = null) {
            List<string> searchPaths;
            if (searchPath is null)
                searchPaths = GetRegisteredExtensionSearchPaths();
            else
                searchPaths = new List<string>() { searchPath };

            var installedExtensions = new List<PyRevitExtension>();
            foreach (var path in searchPaths)
                installedExtensions.AddRange(PyRevitExtensions.FindExtensions(path));

            return installedExtensions;
        }

        /// <summary>
        /// Finds an extension in the registered search paths: the one with exactly this name, or else the first one
        /// whose name matches the pattern.
        /// </summary>
        /// <exception cref="PyRevitException">
        /// No name matches, or none does exactly and the metadata of an extension can't be read. That one may be meant.
        /// </exception>
        // @handled @logs
        public static PyRevitExtension GetInstalledExtension(string searchPattern) {
            _logger.Debug("Looking up installed extension \"{0}\"...", searchPattern);
            var ext = FindByName(FindInstalledExtensionFolders(), searchPattern)
                ?? throw new PyRevitException(string.Format("Installed extension \"{0}\" not found.", searchPattern));
            _logger.Debug("\"{0}\" Matched installed extension \"{1}\"", searchPattern, ext.Name);
            return ext;
        }

        /// <summary>
        /// Finds extensions in the registered search paths: those with exactly this name, or else all whose name
        /// matches the pattern. Several can have the same name, since it comes from their metadata.
        /// </summary>
        /// <remarks>
        /// Important: one whose metadata can't be read is skipped with a warning, so this is only for showing
        /// extensions. What changes one uses <see cref="GetInstalledExtension"/>.
        /// </remarks>
        public static List<PyRevitExtension> FindInstalledExtensions(string searchPattern) {
            var readable = ReadableExtensions(FindInstalledExtensionFolders());
            var named = WithExactName(readable, ext => ext.Name, searchPattern);
            return named.Count > 0 ? named : WithMatchingName(readable, ext => ext.Name, searchPattern);
        }

        /// <summary>
        /// Tells whether an installed extension whose metadata can be read has exactly this name, ignoring case.
        /// </summary>
        public static bool IsInstalledName(string extensionName) =>
            WithExactName(ReadableExtensions(FindInstalledExtensionFolders()), ext => ext.Name, extensionName).Count > 0;

        private static IEnumerable<string> FindInstalledExtensionFolders() =>
            GetRegisteredExtensionSearchPaths().SelectMany(FindExtensionFolders);

        /// <summary>
        /// Finds the clone that ships the extension a name stands for. The exact name comes first, in the installed
        /// extensions and then in the clones, and then a match of the name as a pattern in the same order.
        /// </summary>
        /// <param name="clones">
        /// Clones to search, read only up to the first one with the exact name. One that is null or can't be read is
        /// skipped.
        /// </param>
        /// <param name="clone">Null when the name stands for an installed extension.</param>
        /// <returns>False when neither the installed extensions nor the clones have a match.</returns>
        /// <exception cref="PyRevitException">
        /// Nothing has exactly this name, and the metadata of an installed extension can't be read. That one may be
        /// meant.
        /// </exception>
        public static bool TryFindShippingClone(
                string extensionName, IEnumerable<PyRevitClone> clones, out PyRevitClone clone) {
            clone = null;
            if (IsInstalledName(extensionName))
                return true;
            PyRevitClone similar = null;
            foreach (var candidate in clones) {
                var shipped = FindShippedExtension(candidate, extensionName);
                if (shipped is null)
                    continue;
                if (IsSameName(shipped.Name, extensionName)) {
                    clone = candidate;
                    return true;
                }
                similar = similar ?? candidate;
            }
            if (FindByName(FindInstalledExtensionFolders(), extensionName) != null)
                return true;
            clone = similar;
            return clone != null;
        }

        private static PyRevitExtension FindShippedExtension(PyRevitClone clone, string extensionName) {
            try {
                return clone?.GetExtension(extensionName);
            }
            catch (Exception ex) {
                _logger.Debug("Clone \"{0}\" does not ship \"{1}\" | {2}", clone.Name, extensionName, ex.Message);
                return null;
            }
        }

        // return a list of installed extensions found under registered search paths
        // @handled @logs
        public static List<PyRevitExtension> GetShippedExtensions(PyRevitClone clone) => clone.GetExtensions();

        // find extension installed under registered search paths
        // @handled @logs
        public static PyRevitExtension GetShippedExtension(PyRevitClone clone, string searchPattern) => clone.GetExtension(searchPattern);

        // installs extension from repo url
        // @handled @logs
        public static void InstallExtension(string extensionName, PyRevitExtensionTypes extensionType,
                                            string repoPath, string destPath = null, string branchName = null,
                                            GitInstallerCredentials credentials = null) {
            // make sure extension is not installed already
            var existingInstallPath = FindInstalledExtensionByExactName(extensionName);
            if (existingInstallPath != null)
                throw new PyRevitException(string.Format("Extension \"{0}\" is already installed under \"{1}\"",
                                                         extensionName, existingInstallPath));

            // determine repo folder name
            // Name.extension for UI Extensions
            // Name.lib for Library Extensions
            string extDestDirName = PyRevitExtension.MakeConfigName(extensionName, extensionType);

            // determine destination
            destPath = destPath ?? PyRevitConsts.DefaultExtensionsPath;
            string finalExtRepoPath = Path.Combine(destPath, extDestDirName).NormalizeAsPath();

            _logger.Debug("Extension branch name determined as \"{0}\"", branchName ?? "(default branch of the repository)");
            _logger.Debug("Installing extension into \"{0}\"", finalExtRepoPath);

            // start the clone process
            var repo = GitInstaller.Clone(repoPath, branchName, finalExtRepoPath, credentials);

            // Check installation
            if (repo != null) {
                // make sure to delete the repo if error occured after cloning
                string clonedPath;
                using (repo)
                    clonedPath = repo.Info.WorkingDirectory;
                if (GitInstaller.IsValidRepo(clonedPath)) {
                    _logger.Debug("Clone successful \"{0}\"", clonedPath);
                    RegisterExtensionSearchPath(destPath.NormalizeAsPath());
                }
                else {
                    DeleteInvalidClone(clonedPath, repoPath);
                }
            }
            else
                throw new PyRevitException(string.Format("Error installing extension. Null repo error on \"{0}\"",
                                                         repoPath));

        }

        private static string FindInstalledExtensionByExactName(string extensionName) {
            foreach (var searchPath in GetRegisteredExtensionSearchPaths()) {
                if (!Directory.Exists(searchPath))
                    continue;
                foreach (var extPostFix in PyRevitExtension.GetAllExtentionDirExts()) {
                    if (string.IsNullOrEmpty(extPostFix))
                        continue;
                    foreach (var subdir in Directory.EnumerateDirectories(searchPath, "*" + extPostFix))
                        if (IsInstalledExtensionNamed(subdir, extPostFix, extensionName))
                            return subdir;
                }
            }
            return null;
        }

        private static bool IsInstalledExtensionNamed(string extensionDir, string extPostFix, string extensionName) {
            if (!PyRevitExtension.IsExtensionDirectory(extensionDir))
                return false;
            var dirName = Path.GetFileName(extensionDir);
            if (string.Equals(dirName.Substring(0, dirName.Length - extPostFix.Length),
                              extensionName, StringComparison.OrdinalIgnoreCase))
                return true;
            try {
                return string.Equals(new PyRevitExtension(extensionDir).Name,
                                     extensionName, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) {
                _logger.Warn("Skipping extension \"{0}\" with unreadable metadata | {1}", extensionDir, ex.Message);
                return false;
            }
        }

        internal static void DeleteInvalidClone(string clonedPath, string repoPath) {
            _logger.Debug("Invalid repo after cloning. Deleting clone \"{0}\"", clonedPath);
            try {
                CommonUtils.DeleteDirectory(clonedPath);
            }
            catch (Exception delEx) {
                _logger.Error(string.Format("Error post-install cleanup on \"{0}\" | {1}",
                                           clonedPath, delEx.Message));
            }
            throw new PyRevitException(string.Format(
                "Error installing extension. Cloned repository from \"{0}\" is not valid and was discarded.",
                repoPath));
        }

        /// <summary>
        /// Seal the credentials an extension was installed with, so a later update
        /// by the in-Revit extension manager or the CLI does not have to ask again.
        /// </summary>
        /// <remarks>
        /// The secret is sealed with DPAPI before it reaches the config file, and
        /// the username travels inside the same blob, so clearing a credential is
        /// always a single-key removal. The in-Revit extension manager writes the
        /// same key through pyrevit.coreutils.credentials, which is what lets
        /// either side read the other's value.
        /// <para>
        /// A token is stored against PyRevitConsts.ExtensionTokenDefaultUsername
        /// rather than the username the clone used: that one defaults to
        /// "pyrevit-cli", this process' own identity, and no CLI flag overrides
        /// what the in-Revit updater will authenticate with.
        /// </para>
        /// </remarks>
        /// <param name="repoUrl">
        /// Url of the repository the credentials are for. They are sent to no other host. Without it, they are
        /// tied to the first host that accepts them.
        /// </param>
        /// <exception cref="PyRevitException">
        /// The credentials are empty or can't be encrypted, or <paramref name="repoUrl"/> is not an http or https
        /// url, which is the only kind they are used for.
        /// </exception>
        // @handled @logs
        public static void SaveExtensionCredentials(string extensionName,
                                                    PyRevitExtensionTypes extensionType,
                                                    GitInstallerCredentials credentials,
                                                    string repoUrl = null) {
            if (credentials is null
                || !credentials.IsValid()
                || (credentials is GitInstallerUsernamePasswordCredentials upCreds
                    && (string.IsNullOrWhiteSpace(upCreds.Username) || string.IsNullOrWhiteSpace(upCreds.Password)))
                || (credentials is GitInstallerAccessTokenCredentials tokCreds
                    && string.IsNullOrWhiteSpace(tokCreds.AccessToken)))
                throw new PyRevitException("Can not save invalid or empty credentials.");

            var cfg = PyRevitConfigs.GetConfigFile();
            string extSection = PyRevitExtension.MakeConfigName(extensionName, extensionType);

            ExtensionCredential toStore =
                credentials is GitInstallerUsernamePasswordCredentials userpass
                    ? new ExtensionCredential(userpass.Username,
                                              userpass.Password,
                                              ExtensionCredentialKind.Password)
                    : new ExtensionCredential(PyRevitConsts.ExtensionTokenDefaultUsername,
                                              ((GitInstallerAccessTokenCredentials)credentials).AccessToken,
                                              ExtensionCredentialKind.Token);

            toStore.Host = ExtensionCredential.HostOf(repoUrl);
            if (repoUrl != null && toStore.Host.Length == 0)
                throw new PyRevitException("Can not save credentials for a repository without an http or https url.");

            _logger.Debug("Sealing credentials for extension \"{0}\" into config section \"{1}\"",
                          extensionName, extSection);

            string sealedCredential;
            try {
                sealedCredential = ExtensionCredentialProtector.Protect(toStore);
            }
            catch (Exception sealError) {
                throw new PyRevitException(
                    "Can not encrypt the credentials for this extension. They were not saved, so "
                    + "re-run with the credentials on the command line.", sealError);
            }

            cfg.SetSectionKeyValue(extSection, PyRevitConsts.ExtensionPrivateRepoKey, true);
            cfg.SetSectionKeyValue(extSection, PyRevitConsts.ExtensionCredentialKey, sealedCredential);

            RemoveLegacyCredentialKeys(cfg, extSection);
        }

        /// <summary>
        /// Drop the plaintext credential keys pyRevit wrote before they were sealed.
        /// </summary>
        /// <remarks>
        /// A re-persist has to clear whatever a previous run left behind, or a user
        /// who rotates their token keeps the old one usable from the file. Driven by
        /// the protector's key list so this and the admin-config merge cannot
        /// disagree about which keys are credential material. A key that cannot be
        /// removed is not fatal: the sealed blob is already stored, and the in-Revit
        /// migration clears leftovers on the next load.
        /// </remarks>
        private static void RemoveLegacyCredentialKeys(IConfigurationService cfg, string extSection) {
            bool removedAny = false;
            foreach (string credentialKey in ExtensionCredentialProtector.AllConfigKeyNames) {
                if (credentialKey == ExtensionCredentialProtector.ConfigKeyName)
                    continue;

                try {
                    if (cfg.GetSectionKeyValueOrDefault<string>(extSection, credentialKey, null) is null)
                        continue;

                    cfg.Configuration.RemoveOption(extSection, credentialKey);
                    removedAny = true;
                    _logger.Debug("Removed legacy plaintext key \"{0}\" from config section \"{1}\"",
                                  credentialKey, extSection);
                }
                catch (Exception removeError) {
                    _logger.Warn(removeError,
                                 "Could not remove legacy credential key \"{0}\" from config section \"{1}\"",
                                 credentialKey, extSection);
                }
            }

            if (removedAny)
                cfg.Configuration.SaveConfiguration();
        }

        // installs extension
        // @handled @logs
        public static void InstallExtension(PyRevitExtensionDefinition extDef,
                                            string destPath = null, string branchName = null) {
            _logger.Debug("Installing extension \"{0}\"", extDef.Name);
            InstallExtension(extDef.Name, extDef.Type, extDef.Url, destPath, branchName);
        }

        // uninstalls an extension by repo
        // @handled @logs
        public static void RemoveExtension(string repoPath, bool removeSearchPath = false) {
            if (repoPath != null) {
                _logger.Debug("Uninstalling extension at \"{0}\"", repoPath);
                CommonUtils.DeleteDirectory(repoPath);
                // remove search path if requested
                if (removeSearchPath)
                    UnregisterExtensionSearchPath(Path.GetDirectoryName(Path.GetDirectoryName(repoPath)));
            }
            else
                throw new pyRevitResourceMissingException(repoPath);
        }

        /// <summary>
        /// Deletes an installed extension and the credential stored for it. Its other settings stay in the config.
        /// </summary>
        // @handled @logs
        public static void UninstallExtension(PyRevitExtension ext, bool removeSearchPath = false) {
            RemoveExtension(ext.InstallPath, removeSearchPath: removeSearchPath);
            RemoveStoredCredential(ext);
        }

        /// <summary>
        /// Deletes the installed extension with this name and the credential stored for it. Its other settings
        /// stay in the config.
        /// </summary>
        /// <exception cref="PyRevitException">
        /// No installed extension has exactly this name, ignoring case, or more than one has. Nothing is deleted.
        /// </exception>
        // @handled @logs
        public static void UninstallExtension(string extensionName, bool removeSearchPath = false) {
            _logger.Debug("Uninstalling extension \"{0}\"", extensionName);
            var named = WithExactName(GetInstalledExtensions(), ext => ext.Name, extensionName);
            if (named.Count == 0)
                throw new PyRevitException(string.Format(
                    "No installed extension is named \"{0}\", so none was deleted. \"pyrevit extensions\" lists the "
                    + "full names.",
                    extensionName));
            if (named.Count > 1)
                throw new PyRevitException(string.Format(
                    "More than one installed extension is named \"{0}\", so none was deleted. Delete the folder you "
                    + "don't need: {1}",
                    extensionName, string.Join(", ", named.Select(ext => ext.InstallPath))));
            UninstallExtension(named[0], removeSearchPath);
        }

        private static void RemoveStoredCredential(PyRevitExtension ext) {
            string extSection = CredentialSectionOf(ext);
            var keys = ExtensionCredentialProtector.AllConfigKeyNames.Append(PyRevitConsts.ExtensionPrivateRepoKey);
            bool Has(IConfiguration config, string key) =>
                config.HasSection(extSection) && config.HasSectionKey(extSection, key);
            void RemoveKeys(IConfiguration config) {
                foreach (string key in keys.Where(key => Has(config, key)))
                    config.RemoveOption(extSection, key);
            }

            try {
                var loaded = PyRevitConfigs.GetConfigFile().Configuration;
                var file = IniConfiguration.Create(loaded.ConfigurationPath, readOnly: true);
                if (keys.Any(key => Has(file, key)))
                    ChangeConfigFile(RemoveKeys);
                else
                    RemoveKeys(loaded);
            }
            catch (Exception removeError) {
                _logger.Warn("Extension \"{0}\" is deleted, but its credential is still in config section \"{1}\" | {2}",
                             ext.Name, extSection, removeError.Message);
            }
        }

        /// <summary>
        /// Applies a change to the config file as it is now, and then to the loaded config. The loaded one can be
        /// older than the file, and saving it would undo what another process saved in the meantime.
        /// </summary>
        /// <remarks>
        /// Look for what is to be changed in a read-only <see cref="IniConfiguration"/> first. One that is opened
        /// for writing moves a broken file aside and starts empty, and reads as empty when it is read-only.
        /// </remarks>
        /// <exception cref="PyRevitException">The config is read-only.</exception>
        private static void ChangeConfigFile(Action<IConfiguration> change) {
            var loaded = PyRevitConfigs.GetConfigFile();
            string path = loaded.Configuration.ConfigurationPath;
            if (PyRevitConfigs.IsReadOnly(loaded))
                throw new PyRevitException(string.Format("\"{0}\" is read-only.", path));
            var file = IniConfiguration.Create(path);
            change(file);
            file.SaveConfiguration();
            change(loaded.Configuration);
        }

        private static string CredentialSectionOf(PyRevitExtension ext) =>
            Path.GetFileName(ext.InstallPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        /// <summary>
        /// Reads the credential stored for an installed extension, as written by
        /// <c>pyrevit extend --persist-credentials</c> or the in-Revit extension manager.
        /// </summary>
        /// <returns>
        /// The credential, or null when none is stored for the host that the extension updates from. That another
        /// host has one is logged as a warning. A token is returned as a username and password pair, which is what
        /// git hosts take for either kind.
        /// </returns>
        /// <exception cref="PyRevitException">
        /// A credential is stored but cannot be decrypted, because it was sealed for another Windows user or the
        /// value was altered. This is not reported as "no credential": an anonymous request would then fail with an
        /// authentication error that points at the wrong problem.
        /// </exception>
        public static GitInstallerCredentials GetStoredExtensionCredentials(PyRevitExtension ext) =>
            StoredCredentialsFor(ext, FetchUrlOf(ext));

        /// <summary>
        /// The stored credential, which knows what it was read for and whether the server asked for it.
        /// </summary>
        private sealed class StoredCredentials : GitInstallerUsernamePasswordCredentials {
            public StoredCredentials(ExtensionCredential stored, string sealedValue, string remoteUrl) {
                Stored = stored;
                SealedValue = sealedValue;
                RemoteHost = ExtensionCredential.HostOf(remoteUrl);
                Username = stored.Username;
                Password = stored.Secret;
            }

            public ExtensionCredential Stored { get; }
            public string SealedValue { get; }
            public string RemoteHost { get; }
            public bool WasSent { get; private set; }

            public override LibGit2Sharp.Credentials GetCredentials() {
                WasSent = true;
                return base.GetCredentials();
            }
        }

        private static StoredCredentials ReadStoredCredentials(PyRevitExtension ext, string remoteUrl) {
            string sealedCredential = PyRevitConfigs.GetConfigFile()
                .GetSectionKeyValueOrDefault<string>(CredentialSectionOf(ext), PyRevitConsts.ExtensionCredentialKey, null);
            if (string.IsNullOrWhiteSpace(sealedCredential))
                return null;

            try {
                return new StoredCredentials(ExtensionCredentialProtector.Unprotect(sealedCredential), sealedCredential, remoteUrl);
            }
            catch (ExtensionCredentialUnavailableException unreadable) {
                throw new PyRevitException(
                    string.Format("The stored credential for extension \"{0}\" cannot be read: {1} "
                                  + "Pass --token, or --username and --password, to use another one.",
                                  ext.Name, unreadable.Message),
                    unreadable);
            }
        }

        private static StoredCredentials StoredCredentialsFor(PyRevitExtension ext, string remoteUrl) {
            var credentials = ReadStoredCredentials(ext, remoteUrl);
            if (credentials == null)
                return null;

            string host = credentials.Stored.Host;
            if (host.Length == 0 || ExtensionCredential.IsHostOf(host, remoteUrl)) {
                _logger.Debug("Using the stored credential for extension \"{0}\"", ext.Name);
                return credentials;
            }
            _logger.Warn("{0}: the stored credential is for {1} and was not sent to {2}. "
                         + "Pass --token, or --username and --password, if the repository needs one.",
                         ext.Name, host,
                         credentials.RemoteHost.Length > 0 ? credentials.RemoteHost : "a remote without a web url");
            return null;
        }

        /// <summary>
        /// The credential to reach an extension's remote with: the one given, else the one stored for the
        /// extension, else none.
        /// </summary>
        /// <remarks>
        /// The stored credential is not used when the url of the remote being fetched already carries one, because git hosts answer
        /// both with "too many redirects or authentication replays". It is not used for another host than the one
        /// it was saved for either: that is reported, and the fetch goes on without it, since the new repository
        /// can be a public one.
        /// </remarks>
        internal static GitInstallerCredentials ResolveRemoteCredentials(PyRevitExtension ext, GitInstallerCredentials credentials) {
            if (credentials != null)
                return credentials;

            string remoteUrl = FetchUrlOf(ext);
            if (remoteUrl != null && remoteUrl.RedactUrlCredentials() != remoteUrl) {
                _logger.Debug("The remote of \"{0}\" carries credentials, so the stored credential is not used", ext.Name);
                return null;
            }

            return StoredCredentialsFor(ext, remoteUrl);
        }

        private static string FetchUrlOf(PyRevitExtension ext) {
            try {
                return GitInstaller.GetTrackingRemoteUrl(ext.InstallPath) ?? ext.Origin;
            }
            catch (PyRevitException remoteError) {
                _logger.Debug("Can not read the remote of \"{0}\" | {1}", ext.Name, remoteError.Message);
                return null;
            }
        }

        /// <summary>
        /// Ties a credential that was stored without its host to the host that just accepted it.
        /// </summary>
        private static void RememberHost(PyRevitExtension ext, GitInstallerCredentials used) {
            var sent = used as StoredCredentials;
            if (sent == null || !sent.WasSent)
                return;
            try {
                TieToRemoteHost(ext, sent);
            }
            catch (Exception storeError) {
                _logger.Debug("Can not store the host of the credential for \"{0}\" | {1}", ext.Name, storeError.Message);
            }
        }

        /// <summary>
        /// Ties a credential that was stored without its host to the host the extension updates from now. For use
        /// before the extension is pointed at another one, which would get the credential otherwise.
        /// </summary>
        /// <exception cref="PyRevitException">The host could not be stored.</exception>
        internal static void TieCredentialToCurrentHost(PyRevitExtension ext) {
            StoredCredentials stored;
            TakeOverCredentialFromFile(ext);
            try {
                stored = ReadStoredCredentials(ext, FetchUrlOf(ext));
            }
            catch (PyRevitException unreadable) {
                _logger.Debug("The credential for \"{0}\" can not be sent anywhere | {1}", ext.Name, unreadable.Message);
                return;
            }
            if (stored == null)
                return;
            try {
                TieToRemoteHost(ext, stored);
            }
            catch (Exception storeError) {
                throw new PyRevitException(
                    string.Format("Can not change the origin of \"{0}\". Its stored credential is for {1}, but that could not be "
                                  + "saved, so the new origin would get the credential. | {2}",
                                  ext.Name, stored.RemoteHost, storeError.Message),
                    storeError);
            }
        }

        private static void TakeOverCredentialFromFile(PyRevitExtension ext) {
            string extSection = CredentialSectionOf(ext);
            var loaded = PyRevitConfigs.GetConfigFile().Configuration;
            string sealedCredential = IniConfiguration.Create(loaded.ConfigurationPath, readOnly: true)
                .GetValueOrDefault<string>(extSection, PyRevitConsts.ExtensionCredentialKey);
            if (!string.IsNullOrWhiteSpace(sealedCredential))
                loaded.SetValue(extSection, PyRevitConsts.ExtensionCredentialKey, sealedCredential);
        }

        /// <remarks>
        /// Does nothing when the file holds another credential by now, for example because the user replaced it.
        /// </remarks>
        private static void TieToRemoteHost(PyRevitExtension ext, StoredCredentials credentials) {
            if (credentials.Stored.Host.Length > 0 || credentials.RemoteHost.Length == 0)
                return;
            string extSection = CredentialSectionOf(ext);
            var file = IniConfiguration.Create(
                PyRevitConfigs.GetConfigFile().Configuration.ConfigurationPath, readOnly: true);
            if (file.GetValueOrDefault<string>(extSection, PyRevitConsts.ExtensionCredentialKey) != credentials.SealedValue)
                return;
            credentials.Stored.Host = credentials.RemoteHost;
            string sealedCredential = ExtensionCredentialProtector.Protect(credentials.Stored);
            ChangeConfigFile(config => {
                if (config.GetValueOrDefault<string>(extSection, PyRevitConsts.ExtensionCredentialKey) == credentials.SealedValue)
                    config.SetValue(extSection, PyRevitConsts.ExtensionCredentialKey, sealedCredential);
            });
        }

        /// <summary>
        /// Fetches an installed extension's remote and reports how far behind it the extension is, without
        /// changing the extension's files.
        /// </summary>
        /// <param name="credentials">
        /// Credentials for a private repository. Without them, the credential stored for the extension is used.
        /// </param>
        /// <exception cref="PyRevitException">
        /// The extension is not on a branch that tracks a remote branch, the remote could not be reached, or the
        /// credentials were refused.
        /// </exception>
        public static UpdateCheckResult CheckExtensionUpdate(PyRevitExtension ext, GitInstallerCredentials credentials = null) {
            _logger.Debug("Checking extension \"{0}\" for updates", ext.Name);
            var used = ResolveRemoteCredentials(ext, credentials);
            var result = GitInstaller.CheckForUpdates(ext.InstallPath, used);
            RememberHost(ext, used);
            return result;
        }

        /// <summary>
        /// Force updates an installed extension from its remote.
        /// </summary>
        /// <param name="credentials">
        /// Credentials for a private repository. Without them, the credential stored for the extension is used.
        /// </param>
        // force update extension
        // @handled @logs
        public static void UpdateExtension(PyRevitExtension ext, GitInstallerCredentials credentials = null) {
            _logger.Debug("Updating extension \"{0}\"", ext.Name);
            _logger.Debug("Updating extension repo at \"{0}\"", ext.InstallPath);
            var used = ResolveRemoteCredentials(ext, credentials);
            var res = GitInstaller.ForcedUpdate(ext.InstallPath, used);
            RememberHost(ext, used);
            if (res <= UpdateStatus.Conflicts)
                throw new PyRevitException(
                    string.Format("Error updating extension \"{0}\" installed at \"{1}\"", ext.Name, ext.InstallPath)
                    );
        }

        public static void UpdateExtension(string extName, GitInstallerCredentials credentials = null) {
            var ext = GetInstalledExtension(extName);
            UpdateExtension(ext, credentials);
        }

        // enable extension in config
        // @handled @logs
        private static void ToggleExtension(PyRevitExtension ext, bool state) {
            _logger.Debug("{@State} extension \"{@ExtensionName}\"", state ? "Enabling" : "Disabling", ext.Name);

            IConfigurationService cfg = PyRevitConfigs.GetConfigFile();
            cfg.SetSectionKeyValue(ext.ConfigName, PyRevitConsts.ExtensionDisabledKey, !state);
        }

        // disable installed extension in config
        // @handled @logs
        public static void EnableInstalledExtension(string searchPattern) {
            var ext = GetInstalledExtension(searchPattern);
            ToggleExtension(ext, true);
        }

        // disable installed extension in config
        // @handled @logs
        public static void DisableInstalledExtension(string searchPattern) {
            var ext = GetInstalledExtension(searchPattern);
            ToggleExtension(ext, false);
        }

        // disable shipped extension in config
        // @handled @logs
        public static void EnableShippedExtension(PyRevitClone clone, string searchPattern) {
            var ext = GetShippedExtension(clone, searchPattern);
            ToggleExtension(ext, true);
        }

        // disable shipped extension in config
        // @handled @logs
        public static void DisableShippedExtension(PyRevitClone clone, string searchPattern) {
            var ext = GetShippedExtension(clone, searchPattern);
            ToggleExtension(ext, false);
        }

        /// <summary>
        /// Resolves the stored extension search paths for use: expands environment
        /// variables, normalizes, keeps only paths that exist, and dedups while
        /// preserving order. Does not modify stored configuration. Shared by the
        /// CLI search-path handling and the Python loader so both resolve the same
        /// paths from the same stored list.
        /// </summary>
        // @handled @logs
        public static List<string> ResolveUserExtensionPaths() {
            var resolvedPaths = new List<string>();

            foreach (var path in GetStoredExtensionSearchPaths()) {
                var expandedPath = Environment.ExpandEnvironmentVariables(path);
                var normPath = expandedPath.NormalizeAsPath();
                if (CommonUtils.VerifyPath(expandedPath) && !resolvedPaths.Contains(normPath)) {
                    _logger.Debug("Verified extension search path \"{@ExtensionsSource}\"", normPath);
                    resolvedPaths.Add(normPath);
                }
            }
            return resolvedPaths;
        }

        /// <summary>
        /// Returns the stored extension search path entries verbatim, detached from
        /// the cached section snapshot. Registration edits this list rather than the
        /// resolved one, so an entry written as an environment variable keeps its
        /// portable form and an entry that is only temporarily unreachable is not
        /// dropped from the config.
        /// </summary>
        // @handled @logs
        public static List<string> GetStoredExtensionSearchPaths() {
            var stored = PyRevitConfigs.GetConfigFile().Core.UserExtensions;
            return stored is null ? new List<string>() : new List<string>(stored);
        }

        // @handled @logs
        public static List<string> GetRegisteredExtensionSearchPaths() {
            // TODO: Make apply config to revit version
            return ResolveUserExtensionPaths();
        }

        /// <summary>
        /// Registers an extension search path. An entry that carries an environment
        /// variable is stored as the caller's original text so it stays portable;
        /// otherwise the normalized path is stored.
        /// </summary>
        // @handled @logs
        public static void RegisterExtensionSearchPath(string searchPath) {
            // TODO: Make apply config to revit version
            var expandedPath = Environment.ExpandEnvironmentVariables(searchPath);
            if (!CommonUtils.VerifyPath(expandedPath))
                throw new pyRevitResourceMissingException(searchPath);

            var storedForm = expandedPath == searchPath ? searchPath.NormalizeAsPath() : searchPath;
            var normPath = expandedPath.NormalizeAsPath();

            var storedPaths = GetStoredExtensionSearchPaths();
            if (storedPaths.Any(entry => ResolvesTo(entry, normPath))) {
                _logger.Debug("Extension search path already registered \"{@ExtensionSource}\"", storedForm);
                return;
            }

            _logger.Debug("Adding extension search path \"{@ExtensionSource}\"", storedForm);
            storedPaths.Add(storedForm);
            SaveExtensionSearchPaths(storedPaths);
        }

        /// <summary>
        /// Unregisters an extension search path, matching on the resolved form so an
        /// entry stored as an environment variable can still be removed by the path
        /// it expands to.
        /// </summary>
        // @handled @logs
        public static void UnregisterExtensionSearchPath(string searchPath) {
            var normPath = Environment.ExpandEnvironmentVariables(searchPath).NormalizeAsPath();
            _logger.Debug("Removing extension search path \"{@ExtensionSource}\"", normPath);

            var storedPaths = GetStoredExtensionSearchPaths();
            if (storedPaths.RemoveAll(entry => ResolvesTo(entry, normPath)) > 0)
                SaveExtensionSearchPaths(storedPaths);
        }

        /// <summary>
        /// Whether a stored entry points at the given normalized path once expanded.
        /// A malformed stored entry cannot match anything, and must not take down
        /// the caller.
        /// </summary>
        private static bool ResolvesTo(string storedPath, string normalizedPath) {
            try {
                return string.Equals(
                    Environment.ExpandEnvironmentVariables(storedPath).NormalizeAsPath(),
                    normalizedPath,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch {
                return false;
            }
        }

        private static void SaveExtensionSearchPaths(List<string> searchPaths) {
            PyRevitConfigs.GetConfigFile().SaveSection(
                new CoreSection() { UserExtensions = searchPaths });
        }

        // managing extension sources ================================================================================
        // get default extension lookup source
        // @handled @logs
        public static string GetDefaultExtensionLookupSource() {
            return PyRevitConsts.ExtensionsDefinitionFileUri;
        }

        // get extension lookup sources
        // @handled @logs
        public static List<string> GetRegisteredExtensionLookupSources() {
            var cfg = PyRevitConfigs.GetConfigFile();

            var normSources = new List<string>();
            foreach (var src in cfg.Environment.Sources ?? new List<string>()) {
                var normSrc = src.NormalizeAsPath();
                _logger.Debug("Extension lookup source \"{@ExtensionSource}\"", normSrc);
                normSources.Add(normSrc);
            }

            return normSources;
        }

        // register new extension lookup source
        // @handled @logs
        public static void RegisterExtensionLookupSource(string extLookupSource) {
            var normSource = extLookupSource.NormalizeAsPath();
            var sources = GetRegisteredExtensionLookupSources();
            if (!sources.Contains(normSource)) {
                _logger.Debug("Registering extension lookup source \"{0}\"", normSource);
                sources.Add(normSource);
                SaveExtensionLookupSources(sources);
            }
            else
                _logger.Debug("Extension lookup source already exists. Skipping registration.");
        }

        /// <summary>
        /// Reads an extension lookup source the way a search does and fails when it cannot be used.
        /// </summary>
        /// <param name="extLookupSource">Path or url of an extension definition json.</param>
        /// <exception cref="PyRevitException">
        /// The source is not a valid file or url, cannot be downloaded or read, is not valid json,
        /// or holds no <c>extensions</c> list.
        /// </exception>
        public static void VerifyExtensionLookupSource(string extLookupSource) {
            try {
                LookupExtensionInDefinitionFile(extLookupSource.NormalizeAsPath());
            }
            catch (PyRevitException) {
                throw;
            }
            catch (Exception ex) {
                _logger.Debug(ex, "Extension lookup source \"{0}\" can not be read as an extension list", extLookupSource);
                throw new PyRevitException(string.Format("Source \"{0}\" holds no list of extensions.", extLookupSource));
            }
        }

        // unregister extension lookup source
        // @handled @logs
        public static void UnregisterExtensionLookupSource(string extLookupSource) {
            var normSource = extLookupSource.NormalizeAsPath();
            var sources = GetRegisteredExtensionLookupSources();
            if (sources.Contains(normSource)) {
                _logger.Debug("Unregistering extension lookup source \"{0}\"", normSource);
                sources.Remove(normSource);
                SaveExtensionLookupSources(sources);
            }
            else
                _logger.Debug("Extension lookup source does not exist. Skipping unregistration.");
        }

        // unregister all extension lookup sources
        // @handled @logs
        public static void UnregisterAllExtensionLookupSources() {
            foreach (var src in GetRegisteredExtensionLookupSources())
                UnregisterExtensionLookupSource(src);
        }

        // other private helprs  =====================================================================================
        // read the extensions in an extension lookup resource (file or url to a remote file)
        // @handled @logs
        private static List<PyRevitExtensionDefinition> LookupExtensionInDefinitionFile(string fileOrUri) {

            var pyrevtExts = new List<PyRevitExtensionDefinition>();
            string filePath = null;

            // determine if path is file or uri
            _logger.Debug("Determining file or remote source \"{0}\"", fileOrUri);
            Uri uriResult;
            var validPath = Uri.TryCreate(fileOrUri, UriKind.Absolute, out uriResult);
            if (validPath) {
                if (uriResult.IsFile) {
                    filePath = fileOrUri;
                    _logger.Debug("Source is a file \"{0}\"", filePath);
                }
                else if (uriResult.HostNameType == UriHostNameType.Dns
                            || uriResult.HostNameType == UriHostNameType.IPv4
                            || uriResult.HostNameType == UriHostNameType.IPv6) {

                    _logger.Debug("Source is a remote resource \"{0}\"", fileOrUri);
                    _logger.Debug("Downloading remote resource \"{0}\"...", fileOrUri);
                    // download the resource into TEMP
                    try {
                        filePath =
                            CommonUtils.DownloadFile(fileOrUri,
                                                     Path.Combine(CommonUtils.GetUserTempDirectory(),
                                                                  PyRevitConsts.EnvConfigsExtensionDBFileName)
                            );
                    }
                    catch (Exception ex) {
                        throw new PyRevitException(
                            string.Format("Error downloading extension metadata file. | {0}", ex.Message)
                            );
                    }
                }
            }
            else
                throw new PyRevitException(
                    string.Format("Source is not a valid file or remote resource \"{0}\"", fileOrUri)
                    );

            // process file now
            if (filePath != null) {
                if (Path.GetExtension(filePath).ToLower() == ".json") {
                    _logger.Debug("Parsing extension metadata file...");

                    dynamic extensionsObj;
                    if (filePath != null) {
                        try {
                            extensionsObj = JObject.Parse(File.ReadAllText(filePath));
                        }
                        catch (Exception ex) {
                            throw new PyRevitException(string.Format("Error parsing extension metadata. | {0}", ex.Message));
                        }

                        // make extension list
                        foreach (JObject extObj in extensionsObj.extensions) {
                            var extDef = new PyRevitExtensionDefinition(extObj);

                            _logger.Debug("Registered extension \"{0}\"", extDef.Name);
                            pyrevtExts.Add(extDef);
                        }
                    }
                }
                else
                    throw new PyRevitException(
                        string.Format("Definition file is not a valid json file \"{0}\"", filePath)
                        );
            }

            return pyrevtExts;
        }


        // save list of source exensio
        private static void SaveExtensionLookupSources(IEnumerable<string> sources) {
            var cfg = PyRevitConfigs.GetConfigFile();
            cfg.SaveSection(
                new EnvironmentSection() { Sources = sources.ToList() });
        }
    }
}
