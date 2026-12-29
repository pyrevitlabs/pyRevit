using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Drawing;
using System.Diagnostics;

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
    public enum TargetCacheType {
        PyRevitCache,
        BIM360Cache
    }

    public class JsonVersionConverter : JsonConverter<Version> {
        public override Version ReadJson(JsonReader reader, Type objectType, Version existingValue, bool hasExistingValue, JsonSerializer serializer) {
            throw new NotImplementedException();
        }

        public override void WriteJson(JsonWriter writer, Version value, JsonSerializer serializer) {
            writer.WriteValue(value.ToString());
        }
    }

    internal static class PyRevitCLIAppCmds {
        private static Logger logger = LogManager.GetCurrentClassLogger();

        // internal helpers:
        internal static string GetProcessFileName() => Process.GetCurrentProcess().MainModule.FileName;
        internal static string GetProcessPath() => Path.GetDirectoryName(GetProcessFileName());

        internal static void PrintHeader(string header) =>
            Console.WriteLine(string.Format("==> {0}", header), Color.Green);

        internal static void ReportCloneAsNoGit(PyRevitClone clone) =>
            Console.WriteLine(
                string.Format("Clone \"{0}\" is a deployment and is not a git repo.",
                clone.Name)
                );

        internal static bool IsRunningInsideClone(PyRevitClone clone) =>
            PyRevitCloneLocation.IsInside(GetProcessPath(), clone.ClonePath);

        internal static void
        ClearCaches(bool allCaches, string revitYear, TargetCacheType cachetype, bool force) {
            switch (cachetype) {
                case TargetCacheType.PyRevitCache:
                    if (allCaches)
                        PyRevitCaches.ClearAllCaches(force);
                    else
                        PyRevitCaches.ClearCache(PyRevitCLIArguments.RevitYear(revitYear), force);
                    break;

                case TargetCacheType.BIM360Cache:
                    if (allCaches)
                        RevitCaches.ClearAllCaches(RevitCacheType.BIM360Cache, force);
                    else
                        RevitCaches.ClearCache(PyRevitCLIArguments.RevitYear(revitYear), RevitCacheType.BIM360Cache, force);
                    break;
            }
        }

        private const string CliExecutableName = "pyrevit.exe";

        // env commands
        internal static string
        CreateEnvJson() {
            // collecet search paths
            var searchPaths = new List<string>() { PyRevitConsts.DefaultExtensionsPath };
            searchPaths.AddRange(PyRevitExtensions.GetRegisteredExtensionSearchPaths());

            // collect list of lookup sources
            var lookupSrc = new List<string>() { PyRevitExtensions.GetDefaultExtensionLookupSource() };
            lookupSrc.AddRange(PyRevitExtensions.GetRegisteredExtensionLookupSources());

            // create json data object
            var jsonData = new Dictionary<string, object>() {
                        { "meta", new Dictionary<string, object>() {
                                { "version", "0.2.0"}
                            }
                        },
                        { "clones", PyRevitClones.GetRegisteredClones() },
                        { "attachments", PyRevitAttachments.GetAttachments().ToList() },
                        { "extensions", PyRevitExtensions.GetInstalledExtensions() },
                        { "searchPaths", searchPaths },
                        { "lookupSources", lookupSrc },
                        { "installed", RevitProduct.ListInstalledProducts() },
                        { "running", RevitController.ListRunningRevits() },
                        { "pyrevitDataDir", PyRevitLabsConsts.PyRevitPath },
                        { "activeCpythonEngineVersion", PyRevitConfigs.GetCpythonEngineVersion() },
                        { "userEnv", new Dictionary<string, object>() {
                                { "osVersion", UserEnv.GetWindowsVersion() },
                                { "execUser", string.Format("{0}\\{1}", Environment.UserDomainName, Environment.UserName) },
                                { "activeUser", UserEnv.GetLoggedInUserName() },
                                { "isAdmin", UserEnv.IsRunAsAdmin() },
                                { "userAppdata", Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) },
                                { "latestFramework", UserEnv.GetInstalledDotNetFrameworkVersion() },
                                { "latestRuntime", UserEnv.GetInstalledDotNetRuntimeVersion() },
                                { "targetPacks", UserEnv.GetInstalledDotnetTargetPacks() },
                                { "dotnetSdks", UserEnv.GetInstalledDotnetSdks() },
                                { "cliVersion", PyRevitCLI.CLIInfoVersion },
                                { "userPathEntries", SystemPath.GetPathEntries(EnvironmentVariableTarget.User) },
                                { "userPathDuplicates", SystemPath.GetDuplicatePathEntries(EnvironmentVariableTarget.User) },
                                { "machinePathEntries", SystemPath.GetPathEntries(EnvironmentVariableTarget.Machine) },
                                { "machinePathDuplicates", SystemPath.GetDuplicatePathEntries(EnvironmentVariableTarget.Machine) },
                            }
                        },
                    };

            var jsonExportCfg = new JsonSerializerSettings {
                Error = delegate (object sender, pyRevitLabs.Json.Serialization.ErrorEventArgs args) {
                    args.ErrorContext.Handled = true;
                },
                ContractResolver = new CamelCasePropertyNamesContractResolver()
            };
            jsonExportCfg.Converters.Add(new JsonVersionConverter());

            return JsonConvert.SerializeObject(jsonData, jsonExportCfg);
        }

        internal static void
        MakeEnvReport(bool json, bool redact = false) {
            RevitProductData.RefreshIfStale();
            PyRevitProductData.RefreshIfStale();
            var userProfilePath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (json) {
                var envJson = CreateEnvJson();
                Console.WriteLine(redact ? PyRevitEnvRedactor.RedactJson(envJson, userProfilePath, Environment.UserName) : envJson);
            }
            else if (redact)
                PyRevitEnvRedactor.RunRedacted(() => PrintEnvReport(redact: true), userProfilePath, Environment.UserName);
            else
                PrintEnvReport(redact: false);
        }

        private static void
        PrintEnvReport(bool redact) {
            PyRevitCLICloneCmds.PrintClones();
            PyRevitCLICloneCmds.PrintAttachments();
            PyRevitCLIExtensionCmds.PrintExtensions();
            PyRevitCLIExtensionCmds.PrintExtensionSearchPaths();
            PyRevitCLIExtensionCmds.PrintExtensionLookupSources();
            PyRevitCLIRevitCmds.PrintLocalRevits();
            PyRevitCLIRevitCmds.PrintLocalRevits(running: true);
            PrinUserEnv(redact);
        }

        internal static void
        EnsurePathEntry(string dir, string scopeName, bool first = false) {
            var scope = ParsePathScope(scopeName);
            bool changed = SystemPath.EnsurePathEntry(scope, dir, first);
            if (first)
                Console.WriteLine(changed
                    ? string.Format("Put \"{0}\" first in the {1} PATH.", dir, ScopeName(scope))
                    : string.Format("\"{0}\" is already first in the {1} PATH.", dir, ScopeName(scope)));
            else
                Console.WriteLine(changed
                    ? string.Format("Added \"{0}\" to the {1} PATH.", dir, ScopeName(scope))
                    : string.Format("\"{0}\" is already in the {1} PATH.", dir, ScopeName(scope)));
        }

        /// <summary>
        /// Prints the full path of every pyRevit CLI found on the machine and user PATH, one per
        /// line and nothing else, in the order a new terminal resolves <c>pyrevit</c>.
        /// </summary>
        /// <remarks>
        /// The installers read this output to tell whether another install shadows the one they
        /// just registered, so the first line must stay the copy that runs.
        /// </remarks>
        internal static void
        ListCliCopiesOnPath() {
            foreach (string cliCopy in SystemPath.FindFileOnPath(CliExecutableName))
                Console.WriteLine(cliCopy);
        }

        internal static void
        RemovePathEntry(string dir, string scopeName) {
            var scope = ParsePathScope(scopeName);
            int removed = SystemPath.RemovePathEntries(scope, dir);
            Console.WriteLine(removed == 0
                ? string.Format("\"{0}\" is not in the {1} PATH.", dir, ScopeName(scope))
                : string.Format("Removed {0} occurrence(s) of \"{1}\" from the {2} PATH.",
                    removed, dir, ScopeName(scope)));
        }

        internal static void
        ListPathEntries(string scopeName) {
            var scope = ParsePathScope(scopeName);
            Console.WriteLine(string.Format("{0} PATH entries:", ScopeName(scope)));
            foreach (string entry in SystemPath.GetPathEntries(scope))
                Console.WriteLine(string.Format("    {0}", entry));

            var duplicates = SystemPath.GetDuplicatePathEntries(scope);
            if (duplicates.Count > 0) {
                Console.WriteLine("Duplicated entries:");
                foreach (string duplicate in duplicates)
                    Console.WriteLine(string.Format("    {0}", duplicate));
            }
        }

        private static EnvironmentVariableTarget ParsePathScope(string scopeName) {
            EnvironmentVariableTarget scope;
            if (!SystemPath.TryParseScope(scopeName, out scope))
                throw new ArgumentException(
                    string.Format("Unknown PATH scope \"{0}\". Use \"user\" or \"machine\".", scopeName));
            return scope;
        }

        private static string ScopeName(EnvironmentVariableTarget scope) {
            return scope == EnvironmentVariableTarget.Machine ? "Machine" : "User";
        }

        internal static void
        PrinUserEnv(bool redact = false) {
            PrintHeader("User Environment");
            Console.WriteLine(UserEnv.GetWindowsVersion());
            Console.WriteLine(string.Format("Executing User: {0}",
                                            redact
                                                ? PyRevitEnvRedactor.Placeholder
                                                : string.Format("{0}\\{1}", Environment.UserDomainName, Environment.UserName)));
            Console.WriteLine(string.Format("Active User: {0}",
                                            redact ? PyRevitEnvRedactor.Placeholder : UserEnv.GetLoggedInUserName()));
            Console.WriteLine(string.Format("Admin Access: {0}", UserEnv.IsRunAsAdmin() ? "Yes" : "No"));
            Console.WriteLine(string.Format("Install Scope: {0}",
                                            PyRevitInstallScope.IsAllUsersInstall() ? "AllUsers" : "PerUser"));
            Console.WriteLine(string.Format("Active Config: \"{0}\"",
                                            PyRevitInstallScope.GetActiveConfigFilePath()));
            Console.WriteLine(string.Format("%APPDATA%: \"{0}\"",
                                            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)));
            Console.WriteLine(string.Format("Latest Installed .Net Framework: {0}",
                                            UserEnv.GetInstalledDotNetFrameworkVersion()));
            Console.WriteLine(string.Format("Latest Installed .Net Runtime: {0}",
                                            (object)UserEnv.GetInstalledDotNetRuntimeVersion() ?? "Not found"));
            try {
                string targetPacks = "";
                foreach (string targetPackagePath in UserEnv.GetInstalledDotnetTargetPacks())
                    targetPacks += string.Format("{0} ", Path.GetFileName(targetPackagePath));
                Console.WriteLine(string.Format("Installed .Net Target Packs: {0}", targetPacks));
            }
            catch {
                Console.WriteLine("No .Net Target Packs are installed.");
            }

            try {
                string sdks = "";
                foreach (string sdkPath in UserEnv.GetInstalledDotnetSdks())
                    sdks += string.Format("v{0} ", Path.GetFileName(sdkPath));
                Console.WriteLine(string.Format("Installed .Net SDKs: {0}", sdks));
            }
            catch {
                Console.WriteLine("No .Net SDKs are installed.");
            }

            Console.WriteLine(string.Format("Active CPython Engine Version: {0}",
                                            PyRevitConfigs.GetCpythonEngineVersion()));
            Console.WriteLine(string.Format("pyRevit CLI v{0}", PyRevitCLI.CLIInfoVersion));
        }

        // cli specific commands
        internal static void
        PrintVersion(bool checkUpdates = false) {
            Console.WriteLine(string.Format(StringLib.ConsoleVersionFormat, PyRevitCLI.CLIInfoVersion));
            if (checkUpdates) {
                if (CommonUtils.CheckInternetConnection()) {
                    try {
                        var latestVersion = PyRevitReleases.GetLatestCLIReleaseVersion();

                        if (latestVersion != null) {
                            logger.Debug("Latest release: {0}", latestVersion);
                            if (PyRevitCLI.CLIVersion < latestVersion) {
                                Console.WriteLine(
                                    string.Format(
                                        "Newer v{0} is available.\nGo to {1} to download the installer.",
                                        latestVersion,
                                        PyRevitLabsConsts.ReleasesUrl)
                                    );
                            }
                            else
                                Console.WriteLine("You have the latest version.");
                        }
                        else
                            logger.Debug("Failed getting latest release list OR no CLI releases.");
                    }
                    catch (pyRevitGithubApiException githubEx) {
                        Console.WriteLine(string.Format("Could not check for updates. {0}", githubEx.Message));
                    }
                    catch (Exception getRelEx) {
                        Console.WriteLine(getRelEx.Message);
                    }
                }
            }
        }

        internal static void
        UpdateRemoteDataSources() {
            // update and show progress
            RevitProductData.Update();
            PyRevitProductData.Update();
        }

        internal static void
        RunDoctor(string args, bool dryRun = false, bool force = false, bool keepConfig = false, bool keepExtensions = false) {
            if (dryRun) args += " --dryrun";
            if (force) args += " --force";
            if (keepConfig) args += " --keep-config";
            if (keepExtensions) args += " --keep-extensions";

            string doctorExe = Path.Combine(GetProcessPath(), "pyrevit-doctor.exe");
            ProcessStartInfo cpyProcessInfo = new ProcessStartInfo(doctorExe) {
                WorkingDirectory = GetProcessPath(),
                Arguments = args,
                UseShellExecute = false
            };
            var utilityProcess = Process.Start(cpyProcessInfo);
            utilityProcess.WaitForExit();
            if (utilityProcess.ExitCode != 0)
                Environment.ExitCode = utilityProcess.ExitCode;
        }
    }
}
