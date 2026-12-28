using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Media;

using pyRevitLabs.NLog;
using pyRevitLabs.Common;
using pyRevitLabs.Configurations.Security;

namespace pyRevitLabs.PyRevit {
    public static class PyRevitConsts {
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();

        // repo info
        public const string DefaultCloneInstallName = PyRevitLabsConsts.ProductName;
        public const string DefaultCloneRemoteName = PyRevitLabsConsts.DefaultRemoteName;
        public static string DefaultCopyInstallName = string.Format("{0}Copy", PyRevitLabsConsts.ProductName);

        public static string ExtensionsDefinitionFileUri = string.Format(@"https://github.com/pyrevitlabs/pyRevit/raw/{0}/extensions/{1}", PyRevitLabsConsts.TargetBranch, ExtensionsDefFileName);

        // api
        public const string ReleasePrefix = "v";
        public const string CLIReleasePrefix = "cli-v";

        // directories and files
        public const string BinDirName = "bin";
        public const string BinEnginesDirName = "engines";
        public const string BinCEnginesDirName = "cengines";
        public const string DevDirName = "dev";
        public const string DocsDirName = "docs";
        public const string ExtensionsDirName = "extensions";
        public const string ExtensionDefFileName = "extension.json";
        public const string ExtensionsDefFileName = "extensions.json";
        public const string LibDirName = "pyrevitlib";
        public const string ModuleDirName = "pyrevit";
        public const string ModuleLoaderDirName = "loader";
        public const string ModuleLegacyAddinDirName = "addin";
        public const string VersionFilename = "version";
        public const string ReleaseDirName = "release";
        public const string SitePackagesDirName = "site-packages";
        public const string PyRevitfileFilename = "PyRevitfile";

        public const string NetFxFolder = "netfx";
        public const string NetCoreFolder = "netcore";

        // clones
        public const string DeployFromImageConfigsFilename = ".pyrevitargs";

        // consts for creating pyRevit addon manifest file
        public const string AddinFileName = PyRevitLabsConsts.ProductName;
        public const string AddinName = "PyRevitLoader";
        public const string AddinId = "B39107C3-A1D7-47F4-A5A1-532DDF6EDB5D";
        public const string AddinClassName = "PyRevitLoader.PyRevitLoaderApplication";
        public const string VendorId = "eirannejad";
        public const string LegacyEngineDllName = "pyRevitLoader.dll";

        public const string LaunchManifestEnvVar = "PYREVIT_LAUNCH_MANIFEST";
        public const string LaunchRevitYearEnvVar = "PYREVIT_LAUNCH_REVIT_YEAR";
        public const string LaunchDirName = "launch";

        // install scope marker (all-users installer creates this under %ProgramData%\pyRevit\)
        public const string InstallAllUsersMarkerFileName = PyRevitLabsConsts.InstallAllUsersMarkerFileName;

        // core configs
        public const string ConfigsTrueString = "true";
        public const string ConfigsFalseString = "false";
        public const string DefaultConfigsFileName = PyRevitLabsConsts.DefaultConfigsFileName;
        public const string ConfigsFileRegexPattern = @".*(pyrevit|config).*\.ini";

        public const string ConfigsCoreSection = "core";
        public const string ConfigsBinaryCacheKey = "bincache";
        public const bool ConfigsBinaryCacheDefault = true;
        public const string ConfigsCheckUpdatesKey = "checkupdates";
        public const bool ConfigsCheckUpdatesDefault = false;
        public const string ConfigsAutoUpdateKey = "autoupdate";
        public const bool ConfigsAutoUpdateDefault = false;
        public const string ConfigsRocketModeKey = "rocketmode";
        public const bool ConfigsRocketModeDefault = true;
        public const string ConfigsVerboseKey = "verbose";
        public const bool ConfigsVerboseDefault = false;
        public const string ConfigsDebugKey = "debug";
        public const bool ConfigsDebugDefault = false;
        public const string ConfigsFileLoggingKey = "filelogging";
        public const bool ConfigsFileLoggingDefault = false;
        public const string ConfigsStartupLogTimeoutKey = "startuplogtimeout";
        public const int ConfigsStartupLogTimeoutDefault = 10;
        public const string ConfigsRequiredHostBuildKey = "requiredhostbuild";
        public const string ConfigsMinDriveSpaceKey = "minhostdrivefreespace";
        public const int ConfigsMinDriveSpaceDefault = 0;
        public const string ConfigsLoadBetaKey = "loadbeta";
        public const bool ConfigsLoadBetaDefault = false;
        public const string ConfigsCloseOtherOutputsKey = "closeotheroutputs";
        public const bool ConfigsCloseOtherOutputsDefault = false;
        public const string ConfigsCloseOutputModeKey = "closeoutputmode";
        public const string ConfigsCloseOutputModeDefault = "currentcommand";
        public const string ConfigsCloseOutputModeCurrentCommand = "currentcommand";
        public const string ConfigsCloseOutputModeCloseAll = "closeall";
        public const string ConfigsCPythonEngineKey = "cpyengine";
        public const int ConfigsCPythonEngineDefault = 0;
        public const string ConfigsLocaleKey = "user_locale";
        public const string ConfigsOutputStyleSheet = "outputstylesheet";
        public const string ConfigsUserExtensionsKey = "userextensions";
        public const string ConfigsUserCanUpdateKey = "usercanupdate";
        public const bool ConfigsUserCanUpdateDefault = true;
        public const string ConfigsUserCanExtendKey = "usercanextend";
        public const bool ConfigsUserCanExtendDefault = true;
        public const string ConfigsUserCanConfigKey = "usercanconfig";
        public const bool ConfigsUserCanConfigDefault = true;
        public const string ConfigsColorizeDocsKey = "colorize_docs";
        public const bool ConfigsColorizeDocsDefault = false;
        public const string ConfigsAppendTooltipExKey = "tooltip_debug_info";
        public const bool ConfigsAppendTooltipExDefault = false;

        public const string ConfigsRoutesSection = "routes";
        public const string ConfigsRoutesServerKey = "enabled";
        public const bool ConfigsRoutesServerDefault = false;
        public const string ConfigsRoutesHostKey = "host";
        public const string ConfigsRoutesHostDefault = "";
        public const string ConfigsRoutesPortKey = "port";
        public const int ConfigsRoutesPortDefault = 48884;
        public const string ConfigsLoadCoreAPIKey = "core_api";
        public const bool ConfigsConfigsLoadCoreAPIDefault = false;

        public const string ConfigsAgentSection = "agent";
        public const string ConfigsAgentEnabledKey = "enabled";
        public const bool ConfigsAgentEnabledDefault = false;
        public const string ConfigsAgentPolicyKey = "policy";
        public const string ConfigsAgentPolicyReadOnly = "readonly";
        public const string ConfigsAgentPolicyAsk = "ask";
        public const string ConfigsAgentPolicyAuto = "auto";
        public const string ConfigsAgentPolicyDefault = ConfigsAgentPolicyAsk;
        public const string ConfigsAgentEngineKey = "engine";
        public const string ConfigsAgentEngineIronPython = "ironpython";
        public const string ConfigsAgentEngineCPython = "cpython";
        public const string ConfigsAgentEngineDefault = ConfigsAgentEngineIronPython;
        public const string ConfigsAgentUserSkillsEnabledKey = "user_skills";
        public const bool ConfigsAgentUserSkillsEnabledDefault = false;
        /// <summary>
        /// How agent sessions start: <c>user</c>, in the agent panel, or <c>auto</c>, with an agent's
        /// first model request, on every open document.
        /// </summary>
        public const string ConfigsAgentSessionStartKey = "session_start";
        public const string ConfigsAgentSessionStartUser = "user";
        public const string ConfigsAgentSessionStartAuto = "auto";
        public const string ConfigsAgentSessionStartDefault = ConfigsAgentSessionStartUser;
        /// <summary>
        /// How recordings start: <c>user</c>, with the user's click in the agent panel, or
        /// <c>auto</c>, at once when the CLI or an agent asks.
        /// </summary>
        public const string ConfigsAgentRecordingStartKey = "recording_start";
        public const string ConfigsAgentRecordingStartUser = "user";
        public const string ConfigsAgentRecordingStartAuto = "auto";
        public const string ConfigsAgentRecordingStartDefault = ConfigsAgentRecordingStartUser;
        /// <summary>
        /// Runs agent scripts without the in-script timeout and transaction checks. Off unless
        /// the user opts in.
        /// </summary>
        public const string ConfigsAgentRecklessKey = "reckless";
        public const bool ConfigsAgentRecklessDefault = false;
        /// <summary>Whether the agent panel offers a terminal; on unless explicitly disabled.</summary>
        public const string ConfigsAgentTerminalKey = "terminal";
        public const bool ConfigsAgentTerminalDefault = true;
        public const string ConfigsAgentTerminalCommandsKey = "terminal_commands";
        public const string ConfigsAgentTerminalFolderKey = "terminal_folder";
        public const string ConfigsAgentTerminalFolderName = "terminal";
        public const string ConfigsAgentTerminalFoldersKey = "terminal_folders";

        /// <summary>Controls the temporary accent overlay on the document used by an agent run.</summary>
        public const string ConfigsAgentTabHighlightKey = "tab_highlight";
        /// <summary>Agent document identification is enabled unless explicitly disabled.</summary>
        public const bool ConfigsAgentTabHighlightDefault = true;

        public const string ConfigsTelemetrySection = "telemetry";
        public const string ConfigsTelemetryUTCTimestampsKey = "utc_timestamps";
        public const bool ConfigsTelemetryUTCTimestampsDefault = true;
        public const string ConfigsTelemetryStatusKey = "active";
        public const bool ConfigsTelemetryStatusDefault = false;
        public const string ConfigsTelemetryFileDirKey = "telemetry_file_dir";
        public const string ConfigsTelemetryServerUrlKey = "telemetry_server_url";
        public const string ConfigsTelemetryIncludeHooksKey = "include_hooks";
        public const bool ConfigsTelemetryIncludeHooksDefault = false;
        public const string ConfigsAppTelemetryStatusKey = "active_app";
        public const bool ConfigsAppTelemetryStatusDefault = false;
        public const string ConfigsAppTelemetryServerUrlKey = "apptelemetry_server_url";
        public const string ConfigsAppTelemetryEventFlagsKey = "apptelemetry_event_flags";

        // pyrevit.exe specific configs
        public const string EnvConfigsSectionName = "environment";
        public const string EnvConfigsInstalledClonesKey = "clones";
        public const string EnvConfigsExtensionLookupSourcesKey = "sources";
        public const string EnvConfigsTemplateSourcesKey = "templates";
        public const string EnvConfigsExtensionDBFileName = "PyRevitExtensionsDB.json";
        // extensions
        public const string DefaultExtensionRemoteName = PyRevitLabsConsts.DefaultRemoteName;
        public const string ExtensionsDefaultDirName = "Extensions";
        public const string ExtensionDisabledKey = "disabled";
        /// <summary>
        /// The only key a credential is stored under; its value is a DPAPI-sealed
        /// blob, never the secret. Aliased from the protector so the key and the
        /// format it holds cannot drift apart, and mirrored in
        /// pyrevit.coreutils.credentials.
        /// </summary>
        public const string ExtensionCredentialKey = ExtensionCredentialProtector.ConfigKeyName;
        public const string ExtensionPrivateRepoKey = "private_repo";
        /// <summary>
        /// Username the in-Revit updater authenticates a GitHub token with. GitHub
        /// ignores it and only checks the token, but libgit2 needs a username to
        /// build a credential pair at all.
        /// </summary>
        public const string ExtensionTokenDefaultUsername = "oauth2";
        /// <summary>
        /// Legacy plaintext credential keys, read only by the one-time migration in
        /// pyrevit.versionmgr.upgrade and by RemoveLegacyCredentialKeys on a
        /// re-persist. Aliased from the protector so a new legacy key cannot be
        /// added here without the CLI clearing it too.
        /// </summary>
        public const string ExtensionUsernameKey = ExtensionCredentialProtector.LegacyUsernameKeyName;
        public const string ExtensionPasswordKey = ExtensionCredentialProtector.LegacyPasswordKeyName;
        public const string ExtensionTokenKey = ExtensionCredentialProtector.LegacyTokenKeyName;
        public const string ExtensionUIPostfix = ".extension";
        public const string ExtensionLibraryPostfix = ".lib";
        public const string ExtensionUIBinDirName = "bin";
        public const string ExtensionUILibDirName = "lib";
        public const string ExtensionUIHooksDirName = "hooks";
        public const string ExtensionUICommandsDirName = "commands";
        public const string ExtensionUICommandPostfix = "_command.py";
        public const string ExtensionUIChecksDirName = "checks";
        // bundles
        public const string BundleTabPostfix = ".tab";
        public const string BundlePanelPostfix = ".panel";
        public const string BundleStackPostfix = ".stack";
        public const string BundlePulldownButtonPostfix = ".pulldown";
        public const string BundleSplitButtonPostfix = ".splitbutton";
        public const string BundleSplitPushButtonPostfix = ".splitpushbutton";
        public const string BundlePushButtonPostfix = ".pushbutton";
        public const string BundleSmartButtonPostfix = ".smartbutton";
        public const string BundleToggleButtonPostfix = ".toggle";
        public const string BundlePanelButtonPostfix = ".panelbutton";
        public const string BundleNoButtonPostfix = ".nobutton";
        public const string BundleLinkButtonPostfix = ".linkbutton";
        public const string BundleInvokePostfix = ".invokebutton";
        public const string BundleContentPostfix = ".content";
        public const string BundleURLPostfix = ".urlbutton";
        //scripts
        public const string BundleScriptPythonPostfix = ".py";
        public const string BundleScriptCSharpPostfix = ".cs";
        public const string BundleScriptVisualBasicPostfix = ".vb";
        public const string BundleScriptRubyPostfix = ".rb";
        public const string BundleScriptDynamoBIMPostfix = ".dyn";
        public const string BundleScriptGrasshopperPostfix = ".gh";
        public const string BundleScriptGrasshopperXPostfix = ".ghx";
        public const string BundleScriptRevitFamilyPostfix = ".rfa";

        // loader settings
        public const string ConfigsReadScriptMetadataKey = "read_script_metadata";
        public const bool ConfigsReadScriptMetadataDefault = true;

        // theme
        public static SolidColorBrush PyRevitAccentBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0xf3, 0x9c, 0x12));
        public static SolidColorBrush PyRevitBackgroundBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x2c, 0x3e, 0x50));


        // install scope: machine install under Program Files or legacy all-users marker
        public static bool IsInstallAllUsers() => PyRevitInstallScope.IsAllUsersInstall();

        // methods
        public static string FindConfigFileInDirectory(string sourcePath) {
            return PyRevitInstallScope.FindConfigIniInDirectory(sourcePath);
        }

        // STANDARD PATHS ============================================================================================
        // pyRevit default extensions path
        // @reviewed
        public static string DefaultExtensionsPath =>
            Path.Combine(PyRevitLabsConsts.PyRevitPath, PyRevitConsts.ExtensionsDefaultDirName);

        // pyRevit config file path (driven by install scope, not elevation)
        // @reviewed
        public static string ConfigFilePath => PyRevitInstallScope.GetActiveConfigFilePath();

        // pyRevit config file path
        // @reviewed
        public static string AdminConfigFilePath {
            get {
                var cfgFile = FindConfigFileInDirectory(PyRevitLabsConsts.PyRevitProgramDataPath);
                return cfgFile != null ? cfgFile : Path.Combine(PyRevitLabsConsts.PyRevitProgramDataPath, DefaultConfigsFileName);
            }
        }
    }
}
