using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Security.AccessControl;
using pyRevitLabs.Common;
using pyRevitLabs.Configurations;
using pyRevitLabs.Configurations.Abstractions;
using pyRevitLabs.Configurations.Ini;
using pyRevitLabs.Configurations.Ini.Extensions;
using pyRevitLabs.Configurations.Sections;
using pyRevitLabs.NLog;

namespace pyRevitLabs.PyRevit {
    public enum PyRevitLogLevels {
        Quiet,
        Verbose,
        Debug
    }

    public enum OutputCloseMode {
        CurrentCommand,
        CloseAll
    }

    public static class PyRevitConfigs {
        private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

        /// <summary>
        /// Routes the Configurations-layer diagnostics (discovery, migration,
        /// tolerant-read fallbacks) to the pyRevit log.
        /// </summary>
        static PyRevitConfigs() {
            ConfigurationDiagnostics.Warn = message => _logger.Warn(message);
            ConfigurationDiagnostics.Info = message => _logger.Info(message);
        }

        /// <summary>
        /// Returns the shared config service, built once and cached for the
        /// process. Call <see cref="ReloadConfig"/> after a settings change to
        /// force the next access to re-read from disk.
        /// </summary>
        public static IConfigurationService GetConfigFile()
            => PyRevitConfigService.GetShared();

        /// <summary>
        /// Drops the cached config service so the next <see cref="GetConfigFile"/>
        /// rebuilds from disk. Used when settings are edited and a reload is required.
        /// </summary>
        public static void ReloadConfig() => PyRevitConfigService.Reload();

        /// <summary>
        /// Returns the file the shared config service reads, building the service first if
        /// needed. Unlike <see cref="PyRevitConsts.ConfigFilePath"/>, this is the local clone
        /// config when one is active, so it is the file to watch for outside edits.
        /// </summary>
        public static string GetLoadedConfigFilePath() {
            GetConfigFile();
            return PyRevitConfigService.LoadedConfigPath ?? PyRevitConsts.ConfigFilePath;
        }

        /// <summary>
        /// Writes the disabled flag for shipped extensions whose definition sets
        /// default_enabled=false, so freshly installed clones honor the shipped
        /// default. An existing entry is never overwritten, preserving any explicit
        /// user choice.
        /// </summary>
        public static void SeedShippedExtensionDefaults(string clonePath = null) {
            string extensionsRoot = null;
            if (!string.IsNullOrWhiteSpace(clonePath)) {
                extensionsRoot = Path.Combine(clonePath, PyRevitConsts.ExtensionsDirName);
            }
            else {
                foreach (var clone in PyRevitClones.GetRegisteredClones(pruneStoredList: false)) {
                    if (CommonUtils.VerifyPath(clone.ExtensionsPath)) {
                        extensionsRoot = clone.ExtensionsPath;
                        break;
                    }
                }
            }

            if (!CommonUtils.VerifyPath(extensionsRoot)) {
                _logger.Debug("No shipped extensions directory found for seeding defaults.");
                return;
            }

            var cfg = GetConfigFile();
            foreach (var postfix in new[] { PyRevitConsts.ExtensionUIPostfix, PyRevitConsts.ExtensionLibraryPostfix }) {
                foreach (var extDir in Directory.GetDirectories(extensionsRoot, "*" + postfix)) {
                    try {
                        var ext = new PyRevitExtension(extDir);
                        if (ext.Definition != null && !ext.Definition.DefaultEnabled) {
                            string existing = cfg.GetSectionKeyValueOrDefault<string>(
                                ext.ConfigName, PyRevitConsts.ExtensionDisabledKey, null);
                            if (existing is null)
                                cfg.SetSectionKeyValue(
                                    ext.ConfigName, PyRevitConsts.ExtensionDisabledKey, true);
                        }
                    }
                    catch (Exception ex) {
                        _logger.Debug("Skipping shipped extension seed for \"{0}\" | {1}", extDir, ex.Message);
                    }
                }
            }
        }

        /// <summary>
        /// Deletes the user config file and drops the cached service, so the
        /// next access rebuilds from a fresh config. Does nothing when no file
        /// is present.
        /// </summary>
        /// <exception cref="PyRevitException">The file exists but could not be deleted.</exception>
        public static void DeleteConfig() {
            PyRevitConfigService.Reload();
            if (!File.Exists(PyRevitConsts.ConfigFilePath)) return;

            _logger.Info("Deleting config {@ConfigPath}...", PyRevitConsts.ConfigFilePath);

            try {
                File.Delete(PyRevitConsts.ConfigFilePath);
            }
            catch (Exception ex) {
                throw new PyRevitException($"Failed deleting config file \"{PyRevitConsts.ConfigFilePath}\"", ex);
            }
        }

        /// <summary>
        /// Returns the loaded config to its declared defaults by removing stored
        /// settings (see <see cref="IConfigurationService.ResetToDefaults"/>), so
        /// the defaults are never duplicated outside the section records. The
        /// config is copied to the Documents folder first, and nothing is changed
        /// when that copy fails. A reset of the whole config then re-seeds the
        /// shipped extension defaults, leaving a fresh-install state.
        /// </summary>
        /// <param name="sectionName">Section to reset, or null for every section.</param>
        /// <param name="dryRun">Report what would be removed without backing up or changing anything.</param>
        /// <param name="backupPath">Where the config was copied, or null when no copy was made.</param>
        /// <returns>What was (or with <paramref name="dryRun"/>, would be) removed.</returns>
        /// <exception cref="PyRevitException">The config is read-only or could not be backed up.</exception>
        public static IReadOnlyList<string> ResetConfig(string sectionName, bool dryRun, out string backupPath) {
            backupPath = null;
            var cfg = GetConfigFile();
            var planned = cfg.ResetToDefaults(sectionName, dryRun: true);
            if (dryRun || planned.Count == 0)
                return planned;

            if (IsReadOnly(cfg))
                throw new PyRevitException($"Config file \"{cfg.Configuration.ConfigurationPath}\" is read-only.");

            backupPath = BackUpConfig(cfg.Configuration.ConfigurationPath);
            var removed = cfg.ResetToDefaults(sectionName);
            ReloadConfig();
            if (sectionName is null)
                SeedShippedExtensionDefaults();
            return removed;
        }

        internal static bool IsReadOnly(IConfigurationService cfg) =>
            cfg.ReadOnly || cfg.Configuration.ReadOnly || HasReadOnlyAttribute(cfg.Configuration.ConfigurationPath);

        private static bool HasReadOnlyAttribute(string configPath) {
            return File.Exists(configPath) && (File.GetAttributes(configPath) & FileAttributes.ReadOnly) != 0;
        }

        private static string BackUpConfig(string configPath) {
            if (!File.Exists(configPath))
                return null;

            string backupFolder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrEmpty(backupFolder))
                backupFolder = Path.GetDirectoryName(Path.GetFullPath(configPath));
            string backupPath = Path.Combine(
                backupFolder,
                $"pyRevit_config.reset.{DateTime.Now:yyyyMMdd-HHmmss-fff}.ini");
            try {
                File.Copy(configPath, backupPath, overwrite: false);
            }
            catch (Exception ex) {
                throw new PyRevitException($"Failed backing up config file to \"{backupPath}\"; nothing was reset", ex);
            }
            _logger.Info("Backed up config to {@BackupPath}", backupPath);
            return backupPath;
        }

        /// <summary>
        /// Seeds the machine-wide config from the current config and optionally marks it read-only.
        /// </summary>
        /// <exception cref="PyRevitException">The configuration could not be seeded.</exception>
        public static void SeedConfig(bool lockSeedConfig = false) {
            TrySeedConfig(lockSeedConfig);
        }

        /// <summary>
        /// Seeds the machine-wide config when the current config resolves to a different path.
        /// If both paths resolve to the same file, the machine config is treated as already seeded.
        /// </summary>
        /// <remarks>
        /// Invariant: the machine config keeps its <c>[agent.admin]</c> pins, and pins in the
        /// current config are never copied (see <see cref="AgentAdminPolicy.SeedKeepingPins"/>).
        /// </remarks>
        /// <returns><see langword="true"/> when the machine config exists after the operation; otherwise, <see langword="false"/>.</returns>
        /// <exception cref="PyRevitException">
        /// The configuration could not be seeded, including when the machine config exists but
        /// can't be parsed, so its pins could be lost; it is then left untouched.
        /// </exception>
        public static bool TrySeedConfig(bool lockSeedConfig = false) {
            string sourceFile = PyRevitConsts.ConfigFilePath;
            string targetFile = PyRevitConsts.AdminConfigFilePath;

            _logger.Debug("Seeding config file \"{@SourceFile}\" to \"{@TargetFile}\"", sourceFile, targetFile);

            if (!File.Exists(sourceFile)) return false;

            try {
                if (PathsMatch(sourceFile, targetFile)) {
                    _logger.Debug("Machine config {@ConfigPath} is already seeded", targetFile);
                    if (lockSeedConfig)
                        ApplySeedConfigLock(targetFile);
                    return true;
                }

                string targetDir = Path.GetDirectoryName(targetFile);
                if (!string.IsNullOrEmpty(targetDir))
                    CommonUtils.EnsurePath(targetDir);

                AgentAdminPolicy.SeedKeepingPins(sourceFile, targetFile);

                if (lockSeedConfig)
                    ApplySeedConfigLock(targetFile);

                return true;
            }
            catch (Exception ex) {
                throw new PyRevitException("Failed seeding config file.", ex);
            }
        }

        private static bool PathsMatch(string firstPath, string secondPath) =>
            NormalizePath(firstPath).Equals(NormalizePath(secondPath), StringComparison.OrdinalIgnoreCase);

        private static string NormalizePath(string path) =>
            Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        private static void ApplySeedConfigLock(string targetFile) {
            try {
                FileAttributes attributes = File.GetAttributes(targetFile);
                File.SetAttributes(targetFile, attributes | FileAttributes.ReadOnly);
            }
            catch (InvalidOperationException ex) {
                using (var currentUser = WindowsIdentity.GetCurrent()) {
                    _logger.Error(ex,
                        $"You cannot assign ownership to user \"{currentUser.Name}\". "
                        + "Either you don't have TakeOwnership permissions, "
                        + "or it is not your user account.");
                }
            }
        }

        // create user config file based on a template
        // if admin config file exists, create initial config file from seed config
        public static void SetupConfig(string templateConfigFilePath = null) {
            PyRevitConfigService.Reload();
            string sourceFile = templateConfigFilePath;
            string targetFile = PyRevitConsts.ConfigFilePath;

            if (string.IsNullOrEmpty(sourceFile)) {
                CommonUtils.EnsureFile(targetFile);
                return;
            }


            _logger.Debug("Seeding config file \"{@SourceFile}\" to \"{@TargetFile}\"", sourceFile, targetFile);

            try {
                string targetDir = Path.GetDirectoryName(targetFile);
                if (!string.IsNullOrEmpty(targetDir))
                    CommonUtils.EnsurePath(targetDir);

                File.WriteAllText(targetFile, File.ReadAllText(sourceFile));
            }
            catch (Exception ex) {
                throw new PyRevitException($"Failed configuring config file from template at {sourceFile}...", ex);
            }
        }

        // specific configuration public access  ======================================================================
        // general telemetry
        public static bool GetUTCStamps() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Telemetry?.TelemetryUseUtcTimeStamps ?? false;
        }

        public static void SetUTCStamps(bool state) {
            _logger.Debug("Setting telemetry utc timestamps to {@UseUtc}...", state);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new TelemetrySection() { TelemetryUseUtcTimeStamps = state });
        }

        // routes
        public static bool GetRoutesServerStatus() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Routes.Status ?? false;
        }

        public static void SetRoutesServerStatus(bool state) {
            _logger.Debug("Setting routes server status to {@Status}...", state);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new RoutesSection() { Status = state });
        }

        public static void EnableRoutesServer()
            => SetRoutesServerStatus(true);

        public static void DisableRoutesServer()
            => SetRoutesServerStatus(false);

        public static string GetRoutesServerHost() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Routes.Host;
        }

        public static void SetRoutesServerHost(string host) {
            _logger.Debug("Setting routes server host to {@Host}...", host);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new RoutesSection() { Host = host });
        }

        public static int GetRoutesServerPort() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Routes.Port ?? 48884;
        }

        public static void SetRoutesServerPort(int port) {
            _logger.Debug("Setting routes server port to {@Port}...", port);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new RoutesSection() { Port = port });
        }

        public static bool GetRoutesLoadCoreAPIStatus() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Routes.LoadCoreApi ?? false;
        }

        public static void SetRoutesLoadCoreAPIStatus(bool state) {
            _logger.Debug("Setting routes load core API status to {@LoadCoreApi}...", state);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new RoutesSection() { LoadCoreApi = state });
        }

        /// <summary>
        /// The raw value an administrator pinned for <paramref name="key"/> (one of the
        /// <c>PyRevitConsts.ConfigsAgent*Key</c> names) in the machine config, or null when it is
        /// not pinned or is not a lockable key.
        /// </summary>
        public static string GetAgentPin(string key) {
            var admin = AgentAdminPolicy.Current;
            switch (key) {
                case PyRevitConsts.ConfigsAgentEnabledKey: return admin.Enabled;
                case PyRevitConsts.ConfigsAgentPolicyKey: return admin.Policy;
                case PyRevitConsts.ConfigsAgentEngineKey: return admin.Engine;
                case PyRevitConsts.ConfigsAgentUserSkillsEnabledKey: return admin.UserSkills;
                case PyRevitConsts.ConfigsAgentRecklessKey: return admin.Reckless;
                case PyRevitConsts.ConfigsAgentSessionStartKey: return admin.SessionStart;
                case PyRevitConsts.ConfigsAgentRecordingStartKey: return admin.RecordingStart;
                case PyRevitConsts.ConfigsAgentTerminalKey: return admin.Terminal;
                default: return null;
            }
        }

        /// <summary>
        /// True when an administrator pinned <paramref name="key"/>. A managed <c>policy</c> is a
        /// ceiling: users may still choose a stricter value.
        /// </summary>
        public static bool IsAgentKeyManaged(string key) => GetAgentPin(key) != null;

        /// <summary>
        /// The most permissive policy users may select, or null when no ceiling is pinned.
        /// A malformed ceiling reads as <c>readonly</c>.
        /// </summary>
        public static string GetAgentPolicyCeiling() {
            var raw = AgentAdminPolicy.Current.Policy;
            return raw == null ? null : NormalizeAgentPolicy(raw, PyRevitConsts.ConfigsAgentPolicyReadOnly);
        }

        /// <summary>
        /// Pins an agent setting for every user of the machine by writing it to the machine config.
        /// </summary>
        /// <param name="key">One of the <c>PyRevitConsts.ConfigsAgent*Key</c> names.</param>
        /// <param name="value">
        /// <c>true</c> or <c>false</c> for <c>enabled</c>, <c>user_skills</c> and <c>reckless</c>; a policy for
        /// <c>policy</c> (the most permissive one users may select); an engine for <c>engine</c>.
        /// </param>
        /// <param name="restrictAccess">
        /// Apply <see cref="RestrictAdminConfigAccess"/> before writing, so standard users cannot edit
        /// the pin. Every real lock passes true; false only suits test files the caller owns.
        /// </param>
        /// <remarks>
        /// Side effects: rewrites the machine config. Requires an elevated process in practice
        /// (checked by the caller).
        /// Invariant: the pin is written only after the value is validated and the permissions are
        /// restricted. A failed permission change must not leave a pin standard users can edit.
        /// Invariant: the file's owner is judged before the permissions change makes Administrators
        /// its owner, so loosening pins a standard user wrote into it are removed, not adopted
        /// (see <see cref="AgentAdminPolicy.SetPin"/>).
        /// </remarks>
        /// <exception cref="PyRevitException">
        /// <paramref name="key"/> or <paramref name="value"/> is not valid, or the permissions could not
        /// be restricted. Nothing is pinned in either case.
        /// </exception>
        public static void LockAgentKey(string key, string value, bool restrictAccess = false) {
            EnsureLockableKey(key);
            string normalized = NormalizeAgentLockValue(key, value);
            AgentAdminPolicy.SetPin(key, normalized, restrictAccess ? new Action(RestrictAdminConfigAccess) : null);
        }

        /// <summary>Removes the administrator pin on <paramref name="key"/>.</summary>
        /// <inheritdoc cref="LockAgentKey" path="/remarks"/>
        /// <exception cref="PyRevitException"><paramref name="key"/> is not a lockable setting.</exception>
        public static void UnlockAgentKey(string key) {
            EnsureLockableKey(key);
            AgentAdminPolicy.ClearPin(key);
        }

        /// <summary>Removes every administrator pin on the agent settings.</summary>
        /// <inheritdoc cref="LockAgentKey" path="/remarks"/>
        public static void UnlockAllAgentKeys() {
            AgentAdminPolicy.ClearAllPins();
        }

        /// <summary>
        /// Limits who can modify the machine config to Administrators and SYSTEM, leaving everyone
        /// else read access, and makes Administrators its owner.
        /// </summary>
        /// <remarks>
        /// Important: without this, the account that first created the machine config owns it and can
        /// rewrite its own ACL, which would make an admin pin advisory. Does not harden the containing
        /// folder; its inherited rights decide whether standard users can replace the file.
        /// Creates the file empty when missing, so a pin written afterwards lands in a restricted file;
        /// a file created here is removed again if the change fails. Requires an elevated process.
        /// </remarks>
        /// <exception cref="PyRevitException">The permissions could not be changed.</exception>
        public static void RestrictAdminConfigAccess() {
            string path = AgentAdminPolicy.MachineConfigPath;
            bool created = false;

            try {
                if (!File.Exists(path)) {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (new FileStream(path, FileMode.CreateNew)) { }
                    created = true;
                }

                var info = new FileInfo(path);
                var security = info.GetAccessControl();
                security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
                security.SetAccessRuleProtection(true, false);
                foreach (FileSystemAccessRule rule in security.GetAccessRules(true, false, typeof(SecurityIdentifier)))
                    security.RemoveAccessRule(rule);
                security.AddAccessRule(new FileSystemAccessRule(
                    new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                    FileSystemRights.FullControl, AccessControlType.Allow));
                security.AddAccessRule(new FileSystemAccessRule(
                    new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                    FileSystemRights.FullControl, AccessControlType.Allow));
                security.AddAccessRule(new FileSystemAccessRule(
                    new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                    FileSystemRights.ReadAndExecute, AccessControlType.Allow));
                info.SetAccessControl(security);
            }
            catch (Exception ex) {
                if (created)
                    TryDeleteFile(path);
                throw new PyRevitException($"Could not restrict permissions on \"{path}\"", ex);
            }
        }

        /// <summary>
        /// Describes how standard users could still remove an admin pin through the permissions of the
        /// machine config folder, or returns null when none is found.
        /// </summary>
        /// <remarks>
        /// <see cref="RestrictAdminConfigAccess"/> only hardens the file. A folder that standard users
        /// own, or on which they hold delete or permission-change rights, lets them delete or rename the
        /// file regardless. Merely being able to create files does not: every config-named ini in the
        /// folder is read, the strictest pin wins, and a file not owned by Administrators or SYSTEM
        /// can only tighten (see <see cref="AgentAdminPolicy.IsTrustedOwner"/>). Reports instead of
        /// changing the folder, because pyRevit and other tools may rely on its current permissions.
        /// </remarks>
        public static string GetAdminConfigFolderRisk() {
            string folder = Path.GetDirectoryName(AgentAdminPolicy.MachineConfigPath);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                return null;

            try {
                var security = new DirectoryInfo(folder).GetAccessControl();
                var problems = new List<string>();

                var owner = security.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
                if (!AgentAdminPolicy.IsTrustedOwner(owner))
                    problems.Add("it is owned by " + DescribeSid(owner) + ", who can change its permissions");

                const FileSystemRights removeRights = FileSystemRights.DeleteSubdirectoriesAndFiles
                    | FileSystemRights.Delete
                    | FileSystemRights.ChangePermissions
                    | FileSystemRights.TakeOwnership;
                foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier))) {
                    if (rule.AccessControlType != AccessControlType.Allow
                        || (rule.PropagationFlags & PropagationFlags.InheritOnly) != 0
                        || (rule.FileSystemRights & removeRights) == 0)
                        continue;

                    var sid = (SecurityIdentifier)rule.IdentityReference;
                    if (sid.IsWellKnown(WellKnownSidType.BuiltinUsersSid)
                        || sid.IsWellKnown(WellKnownSidType.WorldSid)
                        || sid.IsWellKnown(WellKnownSidType.AuthenticatedUserSid))
                        problems.Add(DescribeSid(sid) + " can delete files in it or change its permissions");
                }

                if (problems.Count == 0)
                    return null;

                return $"Standard users can still remove the lock, because {string.Join(" and ", problems)}. "
                    + $"Restrict \"{folder}\" to administrators for writing, for example: "
                    + $"icacls \"{folder}\" /inheritance:r /grant:r \"SYSTEM:(OI)(CI)F\" "
                    + "\"Administrators:(OI)(CI)F\" \"Users:(OI)(CI)RX\" /setowner Administrators "
                    + "(first check that nothing needs users to write there).";
            }
            catch (Exception ex) {
                return $"Could not check the permissions of \"{folder}\": {ex.Message}";
            }
        }

        private static string DescribeSid(SecurityIdentifier sid) {
            if (sid == null)
                return "an unknown account";
            try {
                return sid.Translate(typeof(NTAccount)).Value;
            }
            catch {
                return sid.Value;
            }
        }

        private static void TryDeleteFile(string path) {
            try {
                File.Delete(path);
            }
            catch (Exception ex) {
                _logger.Debug("Could not remove \"{@Path}\": {@Error}", path, ex.Message);
            }
        }

        private static void EnsureLockableKey(string key) {
            if (key != PyRevitConsts.ConfigsAgentEnabledKey
                && key != PyRevitConsts.ConfigsAgentPolicyKey
                && key != PyRevitConsts.ConfigsAgentEngineKey
                && key != PyRevitConsts.ConfigsAgentUserSkillsEnabledKey
                && key != PyRevitConsts.ConfigsAgentRecklessKey
                && key != PyRevitConsts.ConfigsAgentSessionStartKey
                && key != PyRevitConsts.ConfigsAgentRecordingStartKey
                && key != PyRevitConsts.ConfigsAgentTerminalKey)
                throw new PyRevitException($"\"{key}\" is not a lockable agent setting");
        }

        private static string NormalizeAgentLockValue(string key, string value) {
            switch (key) {
                case PyRevitConsts.ConfigsAgentPolicyKey:
                    return NormalizeAgentPolicy(value, null)
                        ?? throw new PyRevitException($"Unknown agent policy \"{value}\"");
                case PyRevitConsts.ConfigsAgentEngineKey:
                    if (string.Equals(value, PyRevitConsts.ConfigsAgentEngineIronPython, StringComparison.OrdinalIgnoreCase))
                        return PyRevitConsts.ConfigsAgentEngineIronPython;
                    if (string.Equals(value, PyRevitConsts.ConfigsAgentEngineCPython, StringComparison.OrdinalIgnoreCase))
                        return PyRevitConsts.ConfigsAgentEngineCPython;
                    throw new PyRevitException($"Unknown agent engine \"{value}\"");
                case PyRevitConsts.ConfigsAgentSessionStartKey:
                    if (string.Equals(value, PyRevitConsts.ConfigsAgentSessionStartUser, StringComparison.OrdinalIgnoreCase))
                        return PyRevitConsts.ConfigsAgentSessionStartUser;
                    if (string.Equals(value, PyRevitConsts.ConfigsAgentSessionStartAuto, StringComparison.OrdinalIgnoreCase))
                        return PyRevitConsts.ConfigsAgentSessionStartAuto;
                    throw new PyRevitException($"Unknown agent session start \"{value}\"");
                case PyRevitConsts.ConfigsAgentRecordingStartKey:
                    if (string.Equals(value, PyRevitConsts.ConfigsAgentRecordingStartUser, StringComparison.OrdinalIgnoreCase))
                        return PyRevitConsts.ConfigsAgentRecordingStartUser;
                    if (string.Equals(value, PyRevitConsts.ConfigsAgentRecordingStartAuto, StringComparison.OrdinalIgnoreCase))
                        return PyRevitConsts.ConfigsAgentRecordingStartAuto;
                    throw new PyRevitException($"Unknown agent recording start \"{value}\"");
                default:
                    if (bool.TryParse(value, out bool flag))
                        return flag ? "true" : "false";
                    throw new PyRevitException($"\"{key}\" must be true or false, not \"{value}\"");
            }
        }

        private static string NormalizeAgentPolicy(string policy, string fallback) {
            if (string.Equals(policy, PyRevitConsts.ConfigsAgentPolicyReadOnly, StringComparison.OrdinalIgnoreCase))
                return PyRevitConsts.ConfigsAgentPolicyReadOnly;
            if (string.Equals(policy, PyRevitConsts.ConfigsAgentPolicyAuto, StringComparison.OrdinalIgnoreCase))
                return PyRevitConsts.ConfigsAgentPolicyAuto;
            if (string.Equals(policy, PyRevitConsts.ConfigsAgentPolicyAsk, StringComparison.OrdinalIgnoreCase))
                return PyRevitConsts.ConfigsAgentPolicyAsk;
            return fallback;
        }

        private static int AgentPolicyRank(string policy) {
            if (policy == PyRevitConsts.ConfigsAgentPolicyReadOnly) return 0;
            if (policy == PyRevitConsts.ConfigsAgentPolicyAsk) return 1;
            return 2;
        }

        private static bool ParseAdminFlag(string raw) => bool.TryParse(raw, out bool value) && value;

        /// <summary>
        /// Whether the agent host starts on the next pyRevit load.
        /// </summary>
        /// <remarks>
        /// Invariant: a value pinned by an administrator wins over the user config. A malformed
        /// pin reads as <c>false</c>.
        /// </remarks>
        public static bool GetAgentEnabled() {
            var admin = AgentAdminPolicy.Current.Enabled;
            if (admin != null)
                return ParseAdminFlag(admin);

            IConfigurationService cfg = GetConfigFile();
            return cfg.GetSectionKeyValueOrDefault(
                PyRevitConsts.ConfigsAgentSection,
                PyRevitConsts.ConfigsAgentEnabledKey,
                PyRevitConsts.ConfigsAgentEnabledDefault);
        }

        /// <exception cref="PyRevitSettingManagedException">An administrator pinned <c>enabled</c>.</exception>
        public static void SetAgentEnabled(bool state) {
            if (IsAgentKeyManaged(PyRevitConsts.ConfigsAgentEnabledKey))
                throw new PyRevitSettingManagedException(PyRevitConsts.ConfigsAgentEnabledKey);

            _logger.Debug("Setting agent host status to {@Status}...", state);

            IConfigurationService cfg = GetConfigFile();
            cfg.SetSectionKeyValue(PyRevitConsts.ConfigsAgentSection, PyRevitConsts.ConfigsAgentEnabledKey, state);
        }

        /// <summary>
        /// Whether the agent panel offers a terminal, enabled by default.
        /// </summary>
        /// <remarks>
        /// Invariant: a value pinned by an administrator wins over the user config. A malformed
        /// pin reads as <c>false</c>.
        /// </remarks>
        public static bool GetAgentTerminalEnabled() {
            var admin = AgentAdminPolicy.Current.Terminal;
            if (admin != null)
                return ParseAdminFlag(admin);

            IConfigurationService cfg = GetConfigFile();
            return cfg.GetSectionKeyValueOrDefault(
                PyRevitConsts.ConfigsAgentSection,
                PyRevitConsts.ConfigsAgentTerminalKey,
                PyRevitConsts.ConfigsAgentTerminalDefault);
        }

        /// <exception cref="PyRevitSettingManagedException">An administrator pinned <c>terminal</c>.</exception>
        public static void SetAgentTerminalEnabled(bool state) {
            if (IsAgentKeyManaged(PyRevitConsts.ConfigsAgentTerminalKey))
                throw new PyRevitSettingManagedException(PyRevitConsts.ConfigsAgentTerminalKey);

            IConfigurationService cfg = GetConfigFile();
            cfg.SetSectionKeyValue(PyRevitConsts.ConfigsAgentSection, PyRevitConsts.ConfigsAgentTerminalKey, state);
        }

        /// <summary>
        /// The commands the agent panel's terminal offers besides a plain shell, as label and
        /// command. An unreadable value reads as none.
        /// </summary>
        public static Dictionary<string, string> GetAgentTerminalCommands() {
            return GetAgentTerminalEntries(PyRevitConsts.ConfigsAgentTerminalCommandsKey);
        }

        /// <summary>Persists the commands the agent panel's terminal offers.</summary>
        public static void SetAgentTerminalCommands(IDictionary<string, string> commands) {
            IConfigurationService cfg = GetConfigFile();
            cfg.SetSectionKeyValue(
                PyRevitConsts.ConfigsAgentSection,
                PyRevitConsts.ConfigsAgentTerminalCommandsKey,
                new Dictionary<string, string>(commands));
        }

        /// <summary>
        /// The folder the agent panel's terminal starts in: the configured one with environment
        /// variables expanded, or <c>terminal</c> in <see cref="PyRevitLabsConsts.AgentPath"/>.
        /// </summary>
        public static string GetAgentTerminalFolder() {
            var configured = GetAgentTerminalFolderSetting();
            return string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(PyRevitLabsConsts.AgentPath, PyRevitConsts.ConfigsAgentTerminalFolderName)
                : Environment.ExpandEnvironmentVariables(configured.Trim());
        }

        /// <summary>The terminal folder as the user wrote it, empty for the default one.</summary>
        public static string GetAgentTerminalFolderSetting() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.GetSectionKeyValueOrDefault(
                PyRevitConsts.ConfigsAgentSection, PyRevitConsts.ConfigsAgentTerminalFolderKey, string.Empty);
        }

        /// <summary>Persists the terminal folder; an empty value selects the default one.</summary>
        public static void SetAgentTerminalFolder(string folder) {
            IConfigurationService cfg = GetConfigFile();
            cfg.SetSectionKeyValue(
                PyRevitConsts.ConfigsAgentSection, PyRevitConsts.ConfigsAgentTerminalFolderKey, folder ?? string.Empty);
        }

        /// <summary>
        /// The other folders the agent panel's terminal can start in, as name and path with
        /// environment variables expanded. An unreadable value reads as none.
        /// </summary>
        public static Dictionary<string, string> GetAgentTerminalFolders() {
            return GetAgentTerminalFoldersSetting().ToDictionary(
                entry => entry.Key,
                entry => Environment.ExpandEnvironmentVariables((entry.Value ?? string.Empty).Trim()));
        }

        /// <summary>The other terminal folders as the user wrote them.</summary>
        public static Dictionary<string, string> GetAgentTerminalFoldersSetting() {
            return GetAgentTerminalEntries(PyRevitConsts.ConfigsAgentTerminalFoldersKey);
        }

        /// <summary>Persists the other folders the terminal can start in, as name and path.</summary>
        public static void SetAgentTerminalFolders(IDictionary<string, string> folders) {
            IConfigurationService cfg = GetConfigFile();
            cfg.SetSectionKeyValue(
                PyRevitConsts.ConfigsAgentSection,
                PyRevitConsts.ConfigsAgentTerminalFoldersKey,
                new Dictionary<string, string>(folders));
        }

        private static Dictionary<string, string> GetAgentTerminalEntries(string key) {
            IConfigurationService cfg = GetConfigFile();
            try {
                return cfg.GetSectionKeyValueOrDefault<Dictionary<string, string>>(PyRevitConsts.ConfigsAgentSection, key)
                    ?? new Dictionary<string, string>();
            }
            catch (Exception ex) {
                _logger.Warn("Could not read the agent setting {Key}: {@Error}", key, ex.Message);
                return new Dictionary<string, string>();
            }
        }

        /// <summary>Reads the agent document tab overlay setting, enabled by default.</summary>
        public static bool GetAgentTabHighlight() {
            var config = GetConfigFile();
            return config.GetSectionKeyValueOrDefault(
                PyRevitConsts.ConfigsAgentSection,
                PyRevitConsts.ConfigsAgentTabHighlightKey,
                PyRevitConsts.ConfigsAgentTabHighlightDefault);
        }

        /// <summary>Persists the document tab overlay preference for subsequent agent runs.</summary>
        public static void SetAgentTabHighlight(bool state) {
            var config = GetConfigFile();
            config.SetSectionKeyValue(PyRevitConsts.ConfigsAgentSection, PyRevitConsts.ConfigsAgentTabHighlightKey, state);
        }

        /// <summary>
        /// What agent runs may do: <c>readonly</c> allows queries and dry runs only;
        /// <c>ask</c> also allows modify runs, each approved by the user in Revit;
        /// <c>auto</c> commits modify runs without the approval prompt.
        /// Unknown values read as <c>ask</c>, so a typo never loosens the policy.
        /// </summary>
        /// <remarks>
        /// Invariant: an administrator's policy is a ceiling. The result is never more permissive
        /// than <see cref="GetAgentPolicyCeiling"/>, whatever the user config says.
        /// </remarks>
        public static string GetAgentPolicy() {
            IConfigurationService cfg = GetConfigFile();
            var policy = NormalizeAgentPolicy(
                cfg.GetSectionKeyValueOrDefault(
                    PyRevitConsts.ConfigsAgentSection,
                    PyRevitConsts.ConfigsAgentPolicyKey,
                    PyRevitConsts.ConfigsAgentPolicyDefault),
                PyRevitConsts.ConfigsAgentPolicyAsk);
            var ceiling = GetAgentPolicyCeiling();
            return ceiling != null && AgentPolicyRank(policy) > AgentPolicyRank(ceiling) ? ceiling : policy;
        }

        /// <exception cref="PyRevitSettingManagedException">
        /// <paramref name="policy"/> is more permissive than the administrator's ceiling.
        /// </exception>
        public static void SetAgentPolicy(string policy) {
            if (policy != PyRevitConsts.ConfigsAgentPolicyReadOnly
                && policy != PyRevitConsts.ConfigsAgentPolicyAsk
                && policy != PyRevitConsts.ConfigsAgentPolicyAuto)
                throw new PyRevitException($"Unknown agent policy \"{policy}\"");

            var ceiling = GetAgentPolicyCeiling();
            if (ceiling != null && AgentPolicyRank(policy) > AgentPolicyRank(ceiling))
                throw new PyRevitSettingManagedException(PyRevitConsts.ConfigsAgentPolicyKey);

            IConfigurationService cfg = GetConfigFile();
            cfg.SetSectionKeyValue(PyRevitConsts.ConfigsAgentSection, PyRevitConsts.ConfigsAgentPolicyKey, policy);
        }

        /// <summary>
        /// Script engine used for agent runs that don't name one. Unknown values read as
        /// <c>ironpython</c>.
        /// </summary>
        /// <remarks>Invariant: a value pinned by an administrator wins over the user config.</remarks>
        public static string GetAgentEngine() {
            var engine = AgentAdminPolicy.Current.Engine;
            if (engine == null) {
                IConfigurationService cfg = GetConfigFile();
                engine = cfg.GetSectionKeyValueOrDefault(
                    PyRevitConsts.ConfigsAgentSection,
                    PyRevitConsts.ConfigsAgentEngineKey,
                    PyRevitConsts.ConfigsAgentEngineDefault);
            }
            return string.Equals(engine, PyRevitConsts.ConfigsAgentEngineCPython, StringComparison.OrdinalIgnoreCase)
                ? PyRevitConsts.ConfigsAgentEngineCPython
                : PyRevitConsts.ConfigsAgentEngineIronPython;
        }

        /// <exception cref="PyRevitSettingManagedException">An administrator pinned <c>engine</c>.</exception>
        public static void SetAgentEngine(string engine) {
            if (engine != PyRevitConsts.ConfigsAgentEngineIronPython && engine != PyRevitConsts.ConfigsAgentEngineCPython)
                throw new PyRevitException($"Unknown agent engine \"{engine}\"");

            if (IsAgentKeyManaged(PyRevitConsts.ConfigsAgentEngineKey))
                throw new PyRevitSettingManagedException(PyRevitConsts.ConfigsAgentEngineKey);

            IConfigurationService cfg = GetConfigFile();
            cfg.SetSectionKeyValue(PyRevitConsts.ConfigsAgentSection, PyRevitConsts.ConfigsAgentEngineKey, engine);
        }

        /// <summary>
        /// Whether the MCP server loads user-authored skills from the current user's agent directory.
        /// A value pinned by an administrator wins over the user config; a malformed pin reads as <c>false</c>.
        /// </summary>
        public static bool GetAgentUserSkillsEnabled() {
            var admin = AgentAdminPolicy.Current.UserSkills;
            if (admin != null)
                return ParseAdminFlag(admin);

            IConfigurationService cfg = GetConfigFile();
            return cfg.GetSectionKeyValueOrDefault(
                PyRevitConsts.ConfigsAgentSection,
                PyRevitConsts.ConfigsAgentUserSkillsEnabledKey,
                PyRevitConsts.ConfigsAgentUserSkillsEnabledDefault);
        }

        /// <summary>
        /// Enables or disables user-authored MCP skills for the current user.
        /// </summary>
        /// <exception cref="PyRevitSettingManagedException">An administrator pinned <c>user_skills</c>.</exception>
        public static void SetAgentUserSkillsEnabled(bool state) {
            if (IsAgentKeyManaged(PyRevitConsts.ConfigsAgentUserSkillsEnabledKey))
                throw new PyRevitSettingManagedException(PyRevitConsts.ConfigsAgentUserSkillsEnabledKey);

            IConfigurationService cfg = GetConfigFile();
            cfg.SetSectionKeyValue(
                PyRevitConsts.ConfigsAgentSection,
                PyRevitConsts.ConfigsAgentUserSkillsEnabledKey,
                state);
        }

        /// <summary>
        /// How agent sessions start: <c>user</c> when the user starts one in the agent panel, or
        /// <c>auto</c> when an agent's first model request starts one on every open document. The
        /// host reads it only when pyRevit loads, so a change applies after the next reload; an
        /// administrator pin of <c>user</c> also applies on the next agent request.
        /// Unknown values read as <c>user</c>, so a typo never opens the model to agents.
        /// </summary>
        /// <remarks>
        /// Invariant: a value pinned by an administrator wins over the user config. A malformed
        /// pin reads as <c>user</c>.
        /// </remarks>
        public static string GetAgentSessionStart() {
            var start = AgentAdminPolicy.Current.SessionStart;
            if (start == null) {
                IConfigurationService cfg = GetConfigFile();
                start = cfg.GetSectionKeyValueOrDefault(
                    PyRevitConsts.ConfigsAgentSection,
                    PyRevitConsts.ConfigsAgentSessionStartKey,
                    PyRevitConsts.ConfigsAgentSessionStartDefault);
            }
            return string.Equals(start?.Trim(), PyRevitConsts.ConfigsAgentSessionStartAuto, StringComparison.OrdinalIgnoreCase)
                ? PyRevitConsts.ConfigsAgentSessionStartAuto
                : PyRevitConsts.ConfigsAgentSessionStartUser;
        }

        /// <exception cref="PyRevitException">Any value other than <c>user</c> or <c>auto</c>.</exception>
        /// <exception cref="PyRevitSettingManagedException">An administrator pinned <c>session_start</c>.</exception>
        public static void SetAgentSessionStart(string start) {
            if (start != PyRevitConsts.ConfigsAgentSessionStartUser && start != PyRevitConsts.ConfigsAgentSessionStartAuto)
                throw new PyRevitException($"Unknown agent session start \"{start}\"");

            if (IsAgentKeyManaged(PyRevitConsts.ConfigsAgentSessionStartKey))
                throw new PyRevitSettingManagedException(PyRevitConsts.ConfigsAgentSessionStartKey);

            IConfigurationService cfg = GetConfigFile();
            cfg.SetSectionKeyValue(PyRevitConsts.ConfigsAgentSection, PyRevitConsts.ConfigsAgentSessionStartKey, start);
        }

        /// <summary>
        /// How recordings start: <c>user</c> when the user starts one in the agent panel, where a
        /// start asked for by the CLI or an agent waits for their click, or <c>auto</c> when such a
        /// start begins recording at once. The host reads it only when pyRevit loads, so a change
        /// applies after the next reload; an administrator pin of <c>user</c> also applies on the
        /// next agent request. Unknown values read as <c>user</c>, so a typo never lets an agent
        /// record unasked.
        /// </summary>
        /// <remarks>
        /// Invariant: a value pinned by an administrator wins over the user config. A malformed
        /// pin reads as <c>user</c>.
        /// </remarks>
        public static string GetAgentRecordingStart() {
            var start = AgentAdminPolicy.Current.RecordingStart;
            if (start == null) {
                IConfigurationService cfg = GetConfigFile();
                start = cfg.GetSectionKeyValueOrDefault(
                    PyRevitConsts.ConfigsAgentSection,
                    PyRevitConsts.ConfigsAgentRecordingStartKey,
                    PyRevitConsts.ConfigsAgentRecordingStartDefault);
            }
            return string.Equals(start?.Trim(), PyRevitConsts.ConfigsAgentRecordingStartAuto, StringComparison.OrdinalIgnoreCase)
                ? PyRevitConsts.ConfigsAgentRecordingStartAuto
                : PyRevitConsts.ConfigsAgentRecordingStartUser;
        }

        /// <exception cref="PyRevitException">Any value other than <c>user</c> or <c>auto</c>.</exception>
        /// <exception cref="PyRevitSettingManagedException">An administrator pinned <c>recording_start</c>.</exception>
        public static void SetAgentRecordingStart(string start) {
            if (start != PyRevitConsts.ConfigsAgentRecordingStartUser && start != PyRevitConsts.ConfigsAgentRecordingStartAuto)
                throw new PyRevitException($"Unknown agent recording start \"{start}\"");

            if (IsAgentKeyManaged(PyRevitConsts.ConfigsAgentRecordingStartKey))
                throw new PyRevitSettingManagedException(PyRevitConsts.ConfigsAgentRecordingStartKey);

            IConfigurationService cfg = GetConfigFile();
            cfg.SetSectionKeyValue(PyRevitConsts.ConfigsAgentSection, PyRevitConsts.ConfigsAgentRecordingStartKey, start);
        }

        /// <summary>
        /// Whether agent runs skip the Python runner's in-script checks: the run timeout, the
        /// loop and handler rewriting that enforces it, and per-line transaction tracking.
        /// </summary>
        /// <remarks>
        /// Off by default. Approval, rollback, the policy and the host's run guard still apply.
        /// A value that is not a boolean reads as off.
        /// Invariant: a value pinned by an administrator wins over the user config. A malformed
        /// pin reads as <c>false</c>. A pin of <c>true</c> still needs the user's confirmation in
        /// Revit before a run goes reckless.
        /// </remarks>
        public static bool GetAgentReckless() {
            var admin = AgentAdminPolicy.Current.Reckless;
            if (admin != null)
                return ParseAdminFlag(admin);

            IConfigurationService cfg = GetConfigFile();
            return cfg.GetSectionKeyValueOrDefault(
                PyRevitConsts.ConfigsAgentSection,
                PyRevitConsts.ConfigsAgentRecklessKey,
                PyRevitConsts.ConfigsAgentRecklessDefault);
        }

        /// <summary>
        /// Turns reckless agent runs on or off; the host reads it at the start of each run.
        /// </summary>
        /// <exception cref="PyRevitSettingManagedException">An administrator pinned <c>reckless</c>.</exception>
        public static void SetAgentReckless(bool state) {
            if (IsAgentKeyManaged(PyRevitConsts.ConfigsAgentRecklessKey))
                throw new PyRevitSettingManagedException(PyRevitConsts.ConfigsAgentRecklessKey);

            IConfigurationService cfg = GetConfigFile();
            cfg.SetSectionKeyValue(
                PyRevitConsts.ConfigsAgentSection,
                PyRevitConsts.ConfigsAgentRecklessKey,
                state);
        }

        // telemetry
        public static bool GetTelemetryStatus() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Telemetry?.TelemetryStatus ?? false;
        }

        public static void SetTelemetryStatus(bool state) {
            _logger.Debug("Setting telemetry status to {@TelemetryStatus}...", state);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new TelemetrySection() { TelemetryStatus = state });
        }

        public static string GetTelemetryFilePath() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Telemetry.TelemetryFileDir ?? string.Empty;
        }

        public static string GetTelemetryServerUrl() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Telemetry.TelemetryServerUrl ?? string.Empty;
        }

        public static void EnableTelemetry(string telemetryFileDir = null,
            string telemetryServerUrl = null) {
            _logger.Debug("Enabling telemetry...");

            if (!string.IsNullOrEmpty(telemetryFileDir) && !Directory.Exists(telemetryFileDir)) {
                _logger.Warn("Directory \"{@TelemetryFileDir}\" does not exist", telemetryFileDir);
                telemetryFileDir = default;
            }

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(
                new TelemetrySection() {
                    TelemetryStatus = true,
                    TelemetryFileDir = telemetryFileDir,
                    TelemetryServerUrl = telemetryServerUrl
                });
        }

        public static bool GetTelemetryIncludeHooks() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Telemetry.TelemetryIncludeHooks ?? false;
        }

        public static void SetTelemetryIncludeHooks(bool state) {
            _logger.Debug("Setting telemetry include hooks to {@TelemetryIncludeHooks}...", state);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new TelemetrySection() { TelemetryIncludeHooks = state });
        }

        public static void DisableTelemetry() {
            _logger.Debug("Disabling telemetry...");

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new TelemetrySection() { TelemetryStatus = false });
        }

        // app telemetry
        public static bool GetAppTelemetryStatus() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Telemetry.AppTelemetryStatus ?? false;
        }

        public static void SetAppTelemetryStatus(bool state) {
            _logger.Debug("Setting app telemetry status to {@AppTelemetryStatus}...", state);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new TelemetrySection() { AppTelemetryStatus = state });
        }

        public static string GetAppTelemetryServerUrl() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Telemetry.AppTelemetryServerUrl ?? string.Empty;
        }

        public static void EnableAppTelemetry(string apptelemetryServerUrl = null) {
            _logger.Debug("Enabling app telemetry...");

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(
                new TelemetrySection() {
                    AppTelemetryStatus = true,
                    AppTelemetryServerUrl = apptelemetryServerUrl
                });
        }

        public static void DisableAppTelemetry() {
            _logger.Debug("Disabling app telemetry...");

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new TelemetrySection() { AppTelemetryStatus = false });
        }

        public static string GetAppTelemetryFlags() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Telemetry.AppTelemetryEventFlags ?? string.Empty;
        }

        public static void SetAppTelemetryFlags(string flags) {
            _logger.Debug("Setting app telemetry flags to {@AppTelemetryEventFlags}...", flags);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(
                new TelemetrySection() { AppTelemetryEventFlags = flags });
        }

        // caching
        public static bool GetBinaryCaches() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Core.BinCache ?? PyRevitConsts.ConfigsBinaryCacheDefault;
        }

        public static void SetBinaryCaches(bool state) {
            _logger.Debug("Setting binary caches {@BinCache}...", state);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new CoreSection() { BinCache = state });
        }

        // update checking config
        public static bool GetCheckUpdates() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Core.CheckUpdates ?? false;
        }

        public static void SetCheckUpdates(bool state) {
            _logger.Debug("Setting check updates to {@CheckUpdates}...", state);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new CoreSection() { CheckUpdates = state });
        }

        // auto update config
        public static bool GetAutoUpdate() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Core.AutoUpdate ?? false;
        }

        public static void SetAutoUpdate(bool state) {
            _logger.Debug("Setting auto update to {@AutoUpdate}...", state);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new CoreSection() { AutoUpdate = state });
        }

        // rocket mode config
        public static bool GetRocketMode() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Core.RocketMode ?? false;
        }

        public static void SetRocketMode(bool state) {
            _logger.Debug("Setting rocket mode to {@RocketMode}...", state);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new CoreSection() { RocketMode = state });
        }

        // logging level config

        /// <summary>
        /// Maps the stored debug/verbose flags to a log level. Shared by this facade
        /// and the Python config facade so both agree on the representation without
        /// either re-deriving it.
        /// </summary>
        public static PyRevitLogLevels ToLoggingLevel(bool? debug, bool? verbose) {
            if (verbose == true && debug != true)
                return PyRevitLogLevels.Verbose;
            if (debug == true)
                return PyRevitLogLevels.Debug;
            return PyRevitLogLevels.Quiet;
        }

        /// <summary>Debug implies verbose, so the two flags are always written together.</summary>
        public static bool LoggingLevelDebugFlag(PyRevitLogLevels level)
            => level == PyRevitLogLevels.Debug;

        public static bool LoggingLevelVerboseFlag(PyRevitLogLevels level)
            => level == PyRevitLogLevels.Debug || level == PyRevitLogLevels.Verbose;

        public static PyRevitLogLevels GetLoggingLevel() {
            IConfigurationService cfg = GetConfigFile();
            return ToLoggingLevel(cfg.Core.Debug, cfg.Core.Verbose);
        }

        public static void SetLoggingLevel(PyRevitLogLevels level) {
            _logger.Debug("Setting logging level to {@LogLevel}...", level);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new CoreSection() {
                Debug = LoggingLevelDebugFlag(level),
                Verbose = LoggingLevelVerboseFlag(level),
            });
        }

        // file logging config
        public static bool GetFileLogging() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Core.FileLogging ?? false;
        }

        public static void SetFileLogging(bool state) {
            _logger.Debug("Setting file logging to {@FileLogging}...", state);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new CoreSection() { FileLogging = state });
        }

        // misc startup
        public static int GetStartupLogTimeout() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Core.StartupLogTimeout ?? 0;
        }

        public static void SetStartupLogTimeout(int timeout) {
            _logger.Debug("Setting startup log timeout to {@StartupLogTimeout}...", timeout);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new CoreSection() { StartupLogTimeout = timeout });
        }

        public static string GetRequiredHostBuild() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Core.RequiredHostBuild ?? string.Empty;
        }

        public static void SetRequiredHostBuild(string buildnumber) {
            _logger.Debug("Setting required host build to {@RequiredHostBuild}...", buildnumber);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new CoreSection() { RequiredHostBuild = buildnumber });
        }

        public static long GetMinHostDriveFreeSpace() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Core.MinHostDriveFreeSpace ?? 0;
        }

        public static void SetMinHostDriveFreeSpace(long freespace) {
            _logger.Debug("Setting min host drive free space to {@MinHostDriveFreeSpace}...", freespace);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new CoreSection() { MinHostDriveFreeSpace = freespace });
        }

        // load beta config
        public static bool GetLoadBetaTools() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Core.LoadBeta ?? false;
        }

        public static void SetLoadBetaTools(bool state) {
            _logger.Debug("Setting load beta tools to {@LoadBeta}...", state);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new CoreSection() { LoadBeta = state });
        }

        // close other outputs config
        public static bool GetCloseOtherOutputs() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Core.CloseOtherOutputs ?? false;
        }

        public static void SetCloseOtherOutputs(bool state) {
            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new CoreSection() { CloseOtherOutputs = state });
        }

        /// <summary>Whether new output windows are centered on Revit's monitor.</summary>
        public static bool GetOutputOpenOnRevitMonitor() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Core.OutputOpenOnRevitMonitor ?? false;
        }

        /// <summary>Whether new output windows open with Keep On Top enabled.</summary>
        public static bool GetOutputKeepOnTop() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Core.OutputKeepOnTop ?? false;
        }

        /// <summary>
        /// Maps the stored close-output-mode value to the enum, tolerating
        /// quoting/casing and falling back to the default. Shared by this facade
        /// and the Python config facade.
        /// </summary>
        public static OutputCloseMode ToCloseOutputMode(string rawValue) {
            var s = (rawValue ?? PyRevitConsts.ConfigsCloseOutputModeDefault).Trim().Trim('"', '\'');
            if (s.Equals(PyRevitConsts.ConfigsCloseOutputModeCloseAll, StringComparison.InvariantCultureIgnoreCase))
                return OutputCloseMode.CloseAll;
            return OutputCloseMode.CurrentCommand;
        }

        public static string CloseOutputModeConfigValue(OutputCloseMode mode)
            => (mode == OutputCloseMode.CloseAll)
                ? PyRevitConsts.ConfigsCloseOutputModeCloseAll
                : PyRevitConsts.ConfigsCloseOutputModeCurrentCommand;

        public static OutputCloseMode GetCloseOutputMode() {
            IConfigurationService cfg = GetConfigFile();
            return ToCloseOutputMode(cfg.Core.CloseOutputMode);
        }

        public static void SetCloseOutputMode(OutputCloseMode mode) {
            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(
                new CoreSection() { CloseOutputMode = CloseOutputModeConfigValue(mode) });
        }

        // cpythonengine
        public static int GetCpythonEngineVersion() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Core.CpythonEngineVersion ?? 0;
        }

        public static void SetCpythonEngineVersion(int version) {
            _logger.Debug("Setting cpyhon engine version to {@CpythonEngineVersion}...", version);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new CoreSection() { CpythonEngineVersion = version });
        }

        // ux ui
        public static string GetUserLocale() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Core.UserLocale ?? "";
        }

        public static void SetUserLocale(string localCode) {
            _logger.Debug("Setting user locale to {@LocalCode}...", localCode);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new CoreSection() { UserLocale = localCode });
        }

        public static string GetOutputStyleSheet() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Core.OutputStyleSheet ?? string.Empty;
        }

        /// <summary>
        /// Sets the output stylesheet path, or clears the key when
        /// <paramref name="outputCssFilePath"/> is empty so consumers revert to
        /// their built-in default stylesheet.
        /// </summary>
        public static void SetOutputStyleSheet(string outputCssFilePath) {
            _logger.Debug("Setting output style sheet to {@OutputCssFilePath}...", outputCssFilePath);

            IConfigurationService cfg = GetConfigFile();
            if (string.IsNullOrEmpty(outputCssFilePath)) {
                cfg.Configuration.RemoveOption("core", "outputstylesheet");
                cfg.Configuration.SaveConfiguration();
            }
            else if (File.Exists(outputCssFilePath))
                cfg.SaveSection(new CoreSection() { OutputStyleSheet = outputCssFilePath });
        }

        // user access to tools
        public static bool GetUserCanUpdate() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Core.UserCanUpdate ?? false;
        }

        public static bool GetUserCanExtend() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Core.UserCanExtend ?? false;
        }

        public static bool GetUserCanConfig() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Core.UserCanConfig ?? false;
        }

        public static void SetUserCanUpdate(bool state) {
            _logger.Debug("Setting user can install to {@UserCanUpdate}...", state);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new CoreSection() { UserCanUpdate = state });
        }

        public static void SetUserCanExtend(bool state) {
            _logger.Debug("Setting user can install to {@UserCanExtend}...", state);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new CoreSection() { UserCanExtend = state });
        }

        public static void SetUserCanConfig(bool state) {
            _logger.Debug("Setting user can install to {@UserCanConfig}...", state);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new CoreSection() { UserCanConfig = state });
        }

        public static bool GetColorizeDocs() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Core.ColorizeDocs ?? false;
        }

        public static void SetColorizeDocs(bool state) {
            _logger.Debug("Setting colorize docs to {@ColorizeDocs}...", state);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new CoreSection() { ColorizeDocs = state });
        }

        public static bool GetAppendTooltipEx() {
            IConfigurationService cfg = GetConfigFile();
            return cfg.Core.TooltipDebugInfo ?? false;
        }

        public static void SetAppendTooltipEx(bool state) {
            _logger.Debug("Setting tooltip debug info to {@TooltipDebugInfo}...", state);

            IConfigurationService cfg = GetConfigFile();
            cfg.SaveSection(new CoreSection() { TooltipDebugInfo = state });
        }
    }
}
