using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DocoptNet;
using pyRevitCLI.Properties;
using pyRevitLabs.Common;
using pyRevitLabs.Configurations.Exceptions;
using pyRevitLabs.NLog;
using pyRevitLabs.NLog.Config;
using pyRevitLabs.NLog.Targets;
using pyRevitLabs.PyRevit;
using Console = Colorful.Console;
using Environment = System.Environment;


// NOTE:
// ## Add a new command:
// 1) Update docopt usage pattern file
// 2) Add new command to PyRevitCLICommandType
// 3) Update the logic in PyRevitCLI.ProcessArguments
// 4) Add command code and make sure PyRevitCLI.ProcessArguments correctly parses the arguments
// 5) Update AppHelps to accept and print help for new command type
// 6) Make sure PyRevitCLI.ProcessArguments checks and ask for help print


namespace pyRevitCLI {

    internal enum PyRevitCLILogLevel {
        Quiet,
        InfoMessages,
        Debug,
    }

    internal static class PyRevitCLI {
        private static Logger logger = LogManager.GetCurrentClassLogger();

        // uage patterns
        internal static string UsagePatterns => Resources.UsagePatterns;

        // arguments dict
        private static IDictionary<string, ValueObject> arguments = null;

        internal static bool IsVersionMode = false;
        internal static bool IsHelpMode = false;
        internal static bool IsHelpUsagePatternMode = false;

        // cli version property
        public static string CLIPath => Assembly.GetExecutingAssembly().Location;
        public static Version CLIVersion => Assembly.GetExecutingAssembly().GetName().Version;
        public static string CLIInfoVersion {
            get {
                var infoVerAttr = Assembly.GetExecutingAssembly().GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute)).FirstOrDefault();
                if (infoVerAttr is AssemblyInformationalVersionAttribute infoVer)
                    return infoVer.InformationalVersion;
                return CLIVersion.ToString();
            }
        }

        // cli entry point:
        /// <summary>
        /// A <see cref="ConfigurationReadOnlyException"/> raised while processing arguments
        /// (e.g. writing to an admin-locked config) is logged as a warning rather than treated
        /// as a failure, matching pre-refactor CLI behavior.
        /// </summary>
        static void Main(string[] args) {
            PyRevitCLIConsoleEncoding.Apply();
            AppDomain.CurrentDomain.AssemblyResolve += (sender, args) => {
                if (args.Name.StartsWith("Newtonsoft.Json,")) {
                    var assemblyPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pyRevitLabs.Json.dll");
                    logger.Debug($"Looking for Newtonsoft.Json assembly at: {assemblyPath}");
                    if (File.Exists(assemblyPath)) {
                        var assembly = Assembly.LoadFrom(assemblyPath);
                        logger.Debug($"Successfully loaded Newtonsoft.Json assembly from: {assemblyPath}");
                        return assembly;
                    }
                }
                return null;
            };
            // process arguments for logging level
            var argsList = new List<string>(args);

            // setup logger
            // process arguments for hidden debug mode switch
            PyRevitCLILogLevel logLevel = PyRevitCLILogLevel.InfoMessages;
            var verbose = argsList.Remove("--verbose");
            var debug = argsList.Remove("--debug");
            if (debug)
                logLevel = PyRevitCLILogLevel.Debug;
            var config = PyRevitCLILogging.CreateConsoleConfiguration(verbose, debug);

            // config logger
            LogManager.Configuration = config;

            try {
                // process docopt
                // docopt raises exception if pattern matching fails
                arguments = new Docopt().Apply(UsagePatterns, argsList, exit: false, help: false);

                // print active arguments in debug mode
                if (logLevel == PyRevitCLILogLevel.Debug)
                    PrintArguments(arguments);

                // setup output log
                if (arguments["--log"] != null) {
                    var logfile = new FileTarget("logfile") { FileName = arguments["--log"].Value as string };
                    config.AddTarget(logfile);
                    config.AddRuleForAllLevels(logfile);

                    arguments.Remove("--log");

                    // update logger config
                    LogManager.Configuration = config;
                }

                // check if requesting version
                IsVersionMode = arguments["--version"].IsTrue || arguments["-V"].IsTrue;

                // check if requesting help
                IsHelpMode = arguments["--help"].IsTrue || arguments["-h"].IsTrue;

                // check if requesting help with full usage patterns
                IsHelpUsagePatternMode = arguments["--usage"].IsTrue;

                try {
                    // now call methods based on inputs
                    ProcessArguments();
                }
                catch (PyRevitSettingManagedException ex) {
                    System.Console.Error.WriteLine("Error: {0}", ex.Message);
                    Environment.ExitCode = -1;
                }
                catch (ConfigurationReadOnlyException ex) {
                    System.Console.Error.WriteLine("Error: {0}", ex.Message);
                    Environment.ExitCode = -1;
                }
                catch (Exception ex) {
                    LogException(ex, logLevel);
                    Environment.ExitCode = -1;
                }

                // Flush and close down internal threads and timers
                LogManager.Shutdown();
            }
            catch (Exception ex) {
                // when docopt fails, print help
                logger.Debug("Arg processing failed. | {0}", ex.Message);
                PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.Main, -1);
            }
        }

        // cli argument processor
        private static void ProcessArguments() {
            if (IsHelpUsagePatternMode) Console.WriteLine(UsagePatterns.Replace("\t", "    "));

            else if (IsVersionMode) PyRevitCLIAppCmds.PrintVersion(checkUpdates: true);

            else if (all("wiki")) OpenLink(PyRevitLabsConsts.WikiUrl);

            else if (all("blog")) OpenLink(PyRevitLabsConsts.BlogsUrl);

            else if (all("docs")) OpenLink(PyRevitLabsConsts.DocsUrl);

            else if (all("source")) OpenLink(PyRevitLabsConsts.SourceRepoUrl);

            else if (all("youtube")) OpenLink(PyRevitLabsConsts.YoutubeUrl);

            else if (all("support")) OpenLink(PyRevitLabsConsts.SupportUrl);

            else if (all("env", "path")) {
                if (IsHelpMode)
                    PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.Env);
                else if (all("path", "list"))
                    PyRevitCLIAppCmds.ListPathEntries(TryGetValue("--scope", "user"));
                else if (all("path", "remove"))
                    PyRevitCLIAppCmds.RemovePathEntry(arguments["<dir>"].Value as string,
                                                      TryGetValue("--scope", "user"));
                else if (all("path", "ensure"))
                    PyRevitCLIAppCmds.EnsurePathEntry(arguments["<dir>"].Value as string,
                                                      TryGetValue("--scope", "user"),
                                                      first: arguments["--first"].IsTrue);
                else if (all("path", "which"))
                    PyRevitCLIAppCmds.ListCliCopiesOnPath();
                else
                    PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.Env);
            }

            else if (all("env")) {
                if (IsHelpMode)
                    PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.Env);
                else
                    PyRevitCLIAppCmds.MakeEnvReport(json: arguments["--json"].IsTrue, redact: arguments["--redact"].IsTrue);
            }

            else if (all("update") && !any("clones", "extensions")) {
                if (IsHelpMode)
                    PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.Update);
                else
                    PyRevitCLIAppCmds.UpdateRemoteDataSources();
            }

            else if (all("clone")) {
                if (IsHelpMode)
                    PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.Clone);
                else
                    PyRevitCLICloneCmds.CreateClone(
                        cloneName: TryGetValue("<clone_name>"),
                        deployName: TryGetValue("<deployment_name>"),
                        branchName: TryGetValue("--branch"),
                        repoUrl: TryGetValue("--source"),
                        imagePath: TryGetValue("--image"),
                        destPath: TryGetValue("--dest"),
                        credentials: TryGetCredentials(),
                        skipBin: arguments["--skip-bin"].IsTrue
                    );
            }

            else if (all("clones")) {
                if (IsHelpMode)
                    PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.Clones);

                else if (all("info"))
                    PyRevitCLICloneCmds.PrintCloneInfo(TryGetValue("<clone_name>"));

                else if (all("open"))
                    PyRevitCLICloneCmds.OpenClone(TryGetValue("<clone_name>"));

                else if (all("add")) {
                    if (all("this"))
                        PyRevitCLICloneCmds.RegisterClone(
                            TryGetValue("<clone_name>"),
                            Path.GetDirectoryName(CLIPath),
                            force: arguments["--force"].IsTrue
                            );
                    else
                        PyRevitCLICloneCmds.RegisterClone(
                            TryGetValue("<clone_name>"),
                            TryGetValue("<clone_path>"),
                            force: arguments["--force"].IsTrue
                            );
                }

                else if (all("forget"))
                    PyRevitCLICloneCmds.ForgetClone(
                        allClones: arguments["--all"].IsTrue,
                        cloneName: TryGetValue("<clone_name>")
                        );

                else if (all("rename"))
                    PyRevitCLICloneCmds.RenameClone(
                        cloneName: TryGetValue("<clone_name>"),
                        cloneNewName: TryGetValue("<clone_new_name>")
                        );

                else if (all("delete"))
                    PyRevitCLICloneCmds.DeleteClone(
                        allClones: arguments["--all"].IsTrue,
                        cloneName: TryGetValue("<clone_name>"),
                        clearConfigs: arguments["--clearconfigs"].IsTrue
                        );

                else if (all("branch"))
                    PyRevitCLICloneCmds.GetSetCloneBranch(
                       cloneName: TryGetValue("<clone_name>"),
                       branchName: TryGetValue("<branch_name>")
                       );

                else if (all("version"))
                    PyRevitCLICloneCmds.GetSetCloneTag(
                       cloneName: TryGetValue("<clone_name>"),
                       tagName: TryGetValue("<tag_name>")
                       );

                else if (all("commit"))
                    PyRevitCLICloneCmds.GetSetCloneCommit(
                       cloneName: TryGetValue("<clone_name>"),
                       commitHash: TryGetValue("<commit_hash>")
                       );

                else if (all("origin"))
                    PyRevitCLICloneCmds.GetSetCloneOrigin(
                       cloneName: TryGetValue("<clone_name>"),
                       originUrl: TryGetValue("<origin_url>"),
                       reset: arguments["--reset"].IsTrue
                       );

                else if (all("deployments"))
                    PyRevitCLICloneCmds.PrintCloneDeployments(TryGetValue("<clone_name>"));

                else if (all("engines"))
                    PyRevitCLICloneCmds.PrintCloneEngines(TryGetValue("<clone_name>"));

                else if (all("update"))
                    PyRevitCLICloneCmds.UpdateClone(
                            allClones: arguments["--all"].IsTrue,
                            cloneName: TryGetValue("<clone_name>"),
                            credentials: TryGetCredentials(),
                            skipBin: arguments["--skip-bin"].IsTrue
                            );

                else
                    PyRevitCLICloneCmds.PrintClones();
            }

            else if (all("attach")) {
                if (IsHelpMode)
                    PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.Attach);
                else {
                    // get clone
                    var clone = PyRevitClones.GetRegisteredClone(TryGetValue("<clone_name>"));

                    // determine version
                    var engStrVer = TryGetValue("<engine_version>");
                    PyRevitEngineVersion engineVersion = null;
                    if (arguments["default"].IsTrue)
                        engineVersion = PyRevitEngineVersion.Default;
                    else {
                        // try parse the engine version as an integer e.g. 2711 for 2.7.11
                        if (int.TryParse(engStrVer, out var engIntVer))
                            engineVersion = (PyRevitEngineVersion)engIntVer;
                    }

                    if (engineVersion is null) {
                        // then engine must be an engine id
                        PyRevitCLICloneCmds.AttachClone(
                            clone: clone,
                            engineId: engStrVer,
                            revitYear: TryGetValue("<revit_year>"),
                            installed: arguments["--installed"].IsTrue,
                            attached: arguments["--attached"].IsTrue,
                            allUsers: arguments["--allusers"].IsTrue
                            );
                    }
                    else {
                        PyRevitCLICloneCmds.AttachClone(
                            clone: clone,
                            engineVersion: engineVersion,
                            revitYear: TryGetValue("<revit_year>"),
                            installed: arguments["--installed"].IsTrue,
                            attached: arguments["--attached"].IsTrue,
                            allUsers: arguments["--allusers"].IsTrue
                            );
                    }
                }
            }

            else if (all("detach")) {
                if (IsHelpMode)
                    PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.Detach);
                else
                    PyRevitCLICloneCmds.DetachClone(
                        revitYear: TryGetValue("<revit_year>"),
                        all: arguments["--all"].IsTrue,
                        currentAndAllUsers: true
                        );
            }

            else if (all("attached")) {
                if (IsHelpMode)
                    PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.Attached);
                else
                    PyRevitCLICloneCmds.ListAttachments(revitYear: TryGetValue("<revit_year>"));
            }

            else if (all("switch")) {
                if (IsHelpMode)
                    PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.Switch);
                else
                    PyRevitCLICloneCmds.SwitchAttachment(
                        cloneName: TryGetValue("<clone_name>"),
                        revitYear: TryGetValue("<revit_year>")
                        );
            }

            else if (all("extend")) {
                if (IsHelpMode)
                    PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.Extend);

                else if (any("ui", "lib"))
                    PyRevitCLIExtensionCmds.Extend(
                        ui: arguments["ui"].IsTrue,
                        lib: arguments["lib"].IsTrue,
                        extName: TryGetValue("<extension_name>"),
                        destPath: TryGetValue("--dest"),
                        repoUrl: TryGetValue("<repo_url>"),
                        branchName: TryGetValue("--branch"),
                        credentials: TryGetCredentials(),
                        persistCredentials: arguments["--persist-credentials"].IsTrue
                    );

                else
                    PyRevitCLIExtensionCmds.Extend(
                        extName: TryGetValue("<extension_name>"),
                        destPath: TryGetValue("--dest"),
                        branchName: TryGetValue("--branch")
                        );
            }

            else if (all("extensions")) {
                if (all("search"))
                    PyRevitCLIExtensionCmds.PrintExtensionDefinitions(
                        searchPattern: TryGetValue("<search_pattern>"),
                        headerPrefix: "Matched"
                    );

                else if (any("info", "help"))
                    PyRevitCLIExtensionCmds.ProcessExtensionInfoCommands(
                        extName: TryGetValue("<extension_name>"),
                        info: arguments["info"].IsTrue,
                        help: arguments["help"].IsTrue
                    );

                else if (all("open"))
                    PyRevitCLIExtensionCmds.ProcessExtensionOpenCommand(
                        cloneName: TryGetValue("<clone_name>"),
                        extName: TryGetValue("<extension_name>")
                    );

                else if (all("delete"))
                    PyRevitCLIExtensionCmds.DeleteExtension(TryGetValue("<extension_name>"));

                else if (all("origin"))
                    PyRevitCLIExtensionCmds.GetSetExtensionOrigin(
                        extName: TryGetValue("<extension_name>"),
                        originUrl: TryGetValue("<origin_url>"),
                        reset: arguments["--reset"].IsTrue
                        );

                else if (all("paths")) {
                    if (IsHelpMode)
                        PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.ExtensionsPaths);

                    else if (all("add"))
                        PyRevitCLIExtensionCmds.AddExtensionPath(
                            searchPath: TryGetValue("<extensions_path>")
                        );

                    else if (all("forget"))
                        PyRevitCLIExtensionCmds.ForgetAllExtensionPaths(
                            all: arguments["--all"].IsTrue,
                            searchPath: TryGetValue("<extensions_path>")
                        );

                    else
                        PyRevitCLIExtensionCmds.PrintExtensionSearchPaths();
                }

                else if (any("enable", "disable")) {
                    PyRevitCLIExtensionCmds.ToggleExtension(
                        enable: arguments["enable"].IsTrue,
                        cloneName: TryGetValue("<clone_name>"),
                        extName: TryGetValue("<extension_name>")
                    );
                }
                else if (all("sources")) {
                    if (IsHelpMode)
                        PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.ExtensionsSources);

                    else if (all("add"))
                        PyRevitCLIExtensionCmds.AddExtensionLookupSource(
                            lookupPath: TryGetValue("<source_json_or_url>")
                        );

                    else if (all("forget"))
                        PyRevitCLIExtensionCmds.ForgetExtensionLookupSources(
                            all: arguments["--all"].IsTrue,
                            lookupPath: TryGetValue("<source_json_or_url>")
                        );

                    else
                        PyRevitCLIExtensionCmds.PrintExtensionLookupSources();
                }

                else if (all("update"))
                    PyRevitCLIExtensionCmds.UpdateExtension(
                            all: arguments["--all"].IsTrue,
                            extName: TryGetValue("<extension_name>"),
                            check: arguments["--check"].IsTrue,
                            credentials: TryGetCredentials()
                        );

                else if (IsHelpMode)
                    PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.Extensions);

                else
                    PyRevitCLIExtensionCmds.PrintExtensions();
            }

            else if (all("releases")) {
                if (IsHelpMode)
                    PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.Releases);

                else if (all("open"))
                    PyRevitCLIReleaseCmds.OpenReleasePage(
                        searchPattern: TryGetValue("<search_pattern>"),
                        latest: arguments["latest"].IsTrue,
                        listPreReleases: arguments["--pre"].IsTrue
                        );

                else if (all("download"))
                    PyRevitCLIReleaseCmds.DownloadReleaseAsset(
                        arguments["archive"].IsTrue ? GithubReleaseAssetType.Archive : GithubReleaseAssetType.Installer,
                        destPath: TryGetValue("--dest"),
                        searchPattern: TryGetValue("<search_pattern>"),
                        latest: arguments["latest"].IsTrue,
                        listPreReleases: arguments["--pre"].IsTrue,
                        admin: arguments["--admin"].IsTrue
                        );

                else
                    PyRevitCLIReleaseCmds.PrintReleases(
                        searchPattern: TryGetValue("<search_pattern>"),
                        latest: arguments["latest"].IsTrue,
                        printReleaseNotes: arguments["--notes"].IsTrue,
                        listPreReleases: arguments["--pre"].IsTrue
                        );
            }

            else if (all("revits")) {
                if (IsHelpMode)
                    PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.Revits);

                else if (all("killall"))
                    PyRevitCLIRevitCmds.KillAllRevits(
                        revitYear: TryGetValue("<revit_year>")
                    );

                else if (all("fileinfo"))
                    PyRevitCLIRevitCmds.ProcessFileInfo(
                        targetPath: TryGetValue("<file_or_dir_path>"),
                        outputCSV: TryGetValue("--csv"),
                        IncludeRVT: arguments["--rvt"].IsTrue,
                        includeRTE: arguments["--rte"].IsTrue,
                        includeRFA: arguments["--rfa"].IsTrue,
                        includeRFT: arguments["--rft"].IsTrue
                        );

                else if (arguments["--supported"].IsTrue)
                    PyRevitCLIRevitCmds.ProcessBuildInfo(
                        outputCSV: TryGetValue("--csv")
                        );

                else
                    PyRevitCLIRevitCmds.PrintLocalRevits(running: arguments["--installed"].IsFalse);
            }

            else if (all("agent") && !all("configs")) {
                if (all("skills")) {
                    var skillTargets = TryGetValue("--target") ?? PyRevitAgentSkillInstaller.DefaultTarget;
                    var skillPath = TryGetValue("--path");
                    var skillScope = PyRevitAgentSkillInstaller.ResolveScope(TryGetValue("--scope"), skillPath);
                    switch (PyRevitCLIAgentCmds.SkillsVerb(IsHelpMode, all("install"), all("status"), all("uninstall"))) {
                        case "install":
                            PyRevitCLIAgentCmds.InstallSkills(skillScope, skillTargets, skillPath, arguments["--force"].IsTrue, arguments["--prefix"].IsTrue);
                            break;
                        case "status":
                            PyRevitCLIAgentCmds.PrintSkillsStatus(skillScope, skillTargets, skillPath, arguments["--json"].IsTrue);
                            break;
                        case "uninstall":
                            PyRevitCLIAgentCmds.UninstallSkills(skillScope, skillTargets, skillPath, arguments["--force"].IsTrue);
                            break;
                        default:
                            PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.AgentSkills);
                            break;
                    }
                }

                else if (IsHelpMode)
                    PyRevitCLIAppHelps.PrintHelp(all("setup") ? PyRevitCLICommandType.AgentSetup : PyRevitCLICommandType.Agent);

                else if (all("setup"))
                    PyRevitCLIAgentCmds.SetupAgent(
                        client: TryGetValue("--client"),
                        force: arguments["--force"].IsTrue,
                        json: arguments["--json"].IsTrue
                        );

                else if (all("session"))
                    PyRevitCLIAgentCmds.ControlSession(
                        action: all("request") ? "request"
                            : all("pause") ? "pause"
                            : all("end") ? "end"
                            : "status",
                        reason: TryGetValue("--reason"),
                        revitSelector: TryGetValue("--revit")
                        );

                else if (all("status"))
                    PyRevitCLIAgentCmds.PrintStatus(json: arguments["--json"].IsTrue);

                else if (all("context"))
                    PyRevitCLIAgentCmds.PrintContext(TryGetValue("--revit"));

                else if (all("capture"))
                    PyRevitCLIAgentCmds.CaptureView(
                        view: TryGetValue("<view>"),
                        viewType: TryGetValue("--view-type"),
                        mode: TryGetValue("--mode"),
                        width: TryGetValue("--width"),
                        outFile: TryGetValue("--out"),
                        revitSelector: TryGetValue("--revit"),
                        document: TryGetValue("--document"),
                        title: TryGetValue("--title")
                        );

                else if (all("inspect"))
                    PyRevitCLIAgentCmds.InspectElements(
                        elementIds: PyRevitCLIArguments.Values(arguments, "<element_id>"),
                        includeParameters: arguments["--no-parameters"].IsFalse,
                        revitSelector: TryGetValue("--revit"),
                        document: TryGetValue("--document"),
                        title: TryGetValue("--title")
                        );

                else if (all("new-project"))
                    PyRevitCLIAgentCmds.CreateProject(
                        projectPath: TryGetValue("<project_path>"),
                        template: TryGetValue("--template"),
                        revitSelector: TryGetValue("--revit"),
                        title: TryGetValue("--title")
                        );

                else if (all("new-family"))
                    PyRevitCLIAgentCmds.CreateFamily(
                        familyPath: TryGetValue("<family_path>"),
                        template: TryGetValue("<family_template>"),
                        revitSelector: TryGetValue("--revit"),
                        title: TryGetValue("--title")
                        );

                else if (all("open"))
                    PyRevitCLIAgentCmds.OpenDocument(
                        documentPath: TryGetValue("<document_path>"),
                        revitSelector: TryGetValue("--revit"),
                        title: TryGetValue("--title")
                        );

                else if (all("lookup"))
                    PyRevitCLIAgentCmds.LookupApi(
                        name: TryGetValue("<api_name>"),
                        revitSelector: TryGetValue("--revit")
                        );

                else if (all("run"))
                    PyRevitCLIAgentCmds.RunScript(
                        scriptFile: TryGetValue("<script_file>"),
                        mode: TryGetValue("--mode"),
                        engine: TryGetValue("--engine"),
                        title: TryGetValue("--title"),
                        inputsJson: TryGetValue("--inputs"),
                        revitSelector: TryGetValue("--revit"),
                        timeoutSeconds: TryGetValue("--timeout"),
                        workspace: TryGetValue("--workspace"),
                        document: TryGetValue("--document")
                        );

                else if (all("runs"))
                    PyRevitCLIAgentCmds.PrintRuns(TryGetValue("--limit"));

                else if (all("show"))
                    PyRevitCLIAgentCmds.ShowRun(TryGetValue("<run_id>"));

                else if (all("log"))
                    PyRevitCLIAgentCmds.PrintLog(TryGetValue("--tail"), TryGetValue("--revit"));

                else if (all("record"))
                    PyRevitCLIAgentCmds.Record(
                        action: TryGetValue("<action>"),
                        screenshots: arguments["--no-screenshots"].IsFalse,
                        screenshotInterval: TryGetValue("--screenshot-interval"),
                        maxScreenshots: TryGetValue("--max-screenshots"),
                        maxEvents: TryGetValue("--max-events"),
                        maxDuration: TryGetValue("--max-duration"),
                        revitSelector: TryGetValue("--revit"),
                        reason: TryGetValue("--reason")
                        );

                else if (all("recordings"))
                    PyRevitCLIAgentCmds.PrintRecordings(TryGetValue("--limit"));

                else
                    PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.Agent);
            }

            else if (all("mcp")) {
                if (IsHelpMode)
                    PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.Mcp);

                else if (all("uninstall") && arguments["--all"].IsTrue)
                    PyRevitCLIAgentCmds.UninstallMcpFromAllClients(ownedOnly: arguments["--owned"].IsTrue);

                else if (any("install", "uninstall")) {
                    var client = arguments["claude"].IsTrue ? McpClientKind.Claude
                        : (arguments["codex"].IsTrue || arguments["chatgpt"].IsTrue) ? McpClientKind.Codex
                        : arguments["cursor"].IsTrue ? McpClientKind.Cursor
                        : arguments["opencode"].IsTrue ? McpClientKind.OpenCode
                        : arguments["copilot"].IsTrue ? McpClientKind.Copilot
                        : McpClientKind.VSCode;
                    if (all("install"))
                        PyRevitCLIAgentCmds.InstallMcp(client, project: arguments["--project"].IsTrue);
                    else
                        PyRevitCLIAgentCmds.UninstallMcp(client, project: arguments["--project"].IsTrue);
                }

                else
                    PyRevitMcpServer.Serve(TryGetValue("--revit"));
            }

            else if (all("launch")) {
                if (IsHelpMode)
                    PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.Launch);
                else
                    PyRevitCLIRevitCmds.LaunchClone(
                        cloneNameOrPath: TryGetValue("<clone_name_or_path>"),
                        useDefaultEngine: arguments["default"].IsTrue,
                        engineVersion: TryGetValue("<engine_version>"),
                        revitYear: TryGetValue("<revit_year>"),
                        model: TryGetValue("<model_file>"),
                        isolated: arguments["--isolated"].IsTrue,
                        language: TryGetValue("--language"),
                        fileLogging: arguments["--filelogging"].IsTrue
                        );
            }

            else if (all("run")) {
                if (IsHelpMode)
                    PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.Run);
                else if (all("commands"))
                    PyRevitCLIRevitCmds.ListAvailableCommands();
                else {
                    var inputsJson = PyRevitRunner.ReadInputs(
                        TryGetValue("--inputs"), TryGetValue("--inputs-file"));
                    var modelList = TryGetValue("--models");
                    if (modelList != null) {
                        PyRevitCLIRevitCmds.RunExtensionCommand(
                            commandName: TryGetValue("<script_or_command_name>"),
                            targetFile: modelList,
                            revitYear: TryGetValue("--revit"),
                            runOptions: new PyRevitRunnerOptions() {
                                PurgeTempFiles = arguments["--purge"].IsTrue,
                                ImportPath = TryGetValue("--import", null),
                                AllowDialogs = arguments["--allowdialogs"].IsTrue,
                                InputsJson = inputsJson
                            },
                            targetIsFileList: true,
                            cloneNameOrPath: TryGetValue("--clone")
                        );
                    }
                    else
                        PyRevitCLIRevitCmds.RunExtensionCommand(
                            commandName: TryGetValue("<script_or_command_name>"),
                            targetFile: TryGetValue("<model_file>"),
                            revitYear: TryGetValue("--revit"),
                            runOptions: new PyRevitRunnerOptions() {
                                PurgeTempFiles = arguments["--purge"].IsTrue,
                                ImportPath = TryGetValue("--import", null),
                                AllowDialogs = arguments["--allowdialogs"].IsTrue,
                                InputsJson = inputsJson
                            },
                            cloneNameOrPath: TryGetValue("--clone")
                        );
                }
            }

            else if (all("caches")) {
                if (IsHelpMode)
                    PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.Caches);

                else if (all("bim360", "clear"))
                    PyRevitCLIAppCmds.ClearCaches(
                        allCaches: arguments["--all"].IsTrue,
                        revitYear: TryGetValue("<revit_year>"),
                        cachetype: TargetCacheType.BIM360Cache,
                        force: arguments["--force"].IsTrue
                        );

                else if (all("clear"))
                    PyRevitCLIAppCmds.ClearCaches(
                        allCaches: arguments["--all"].IsTrue,
                        revitYear: TryGetValue("<revit_year>"),
                        cachetype: TargetCacheType.PyRevitCache,
                        force: arguments["--force"].IsTrue
                        );
            }

            else if (all("config")) {
                if (IsHelpMode)
                    PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.Config);
                else
                    PyRevitConfigs.SetupConfig(
                        templateConfigFilePath: TryGetValue("--from")
                    );
            }

            else if (all("configs")) {
                if (IsHelpMode)
                    PyRevitCLIAppHelps.PrintHelp(ConfigsHelpType(arguments));

                else if (all("bincache")) {
                    if (any("enable", "disable"))
                        PyRevitConfigs.SetBinaryCaches(arguments["enable"].IsTrue);
                    else
                        Console.WriteLine(string.Format("Binary cache is {0}",
                                                        PyRevitConfigs.GetBinaryCaches() ? "Enabled" : "Disabled"));
                }

                else if (all("checkupdates")) {
                    if (any("enable", "disable"))
                        PyRevitConfigs.SetCheckUpdates(arguments["enable"].IsTrue);
                    else
                        Console.WriteLine(string.Format("Check Updates is {0}",
                                                        PyRevitConfigs.GetCheckUpdates() ? "Enabled" : "Disabled"));
                }

                else if (all("autoupdate")) {
                    if (any("enable", "disable"))
                        PyRevitConfigs.SetAutoUpdate(arguments["enable"].IsTrue);
                    else
                        Console.WriteLine(string.Format("Auto Update is {0}",
                                                        PyRevitConfigs.GetAutoUpdate() ? "Enabled" : "Disabled"));
                }

                else if (all("rocketmode")) {
                    if (any("enable", "disable")) {
                        PyRevitConfigs.SetRocketMode(arguments["enable"].IsTrue);
                        Console.WriteLine(
                            "Rocket Mode {0}.",
                            arguments["enable"].IsTrue ? "enabled" : "disabled");
                    }
                    else
                        Console.WriteLine(string.Format("Rocket Mode is {0}",
                                                        PyRevitConfigs.GetRocketMode() ? "Enabled" : "Disabled"));
                }

                else if (all("logs")) {
                    if (all("none"))
                        PyRevitConfigs.SetLoggingLevel(PyRevitLogLevels.Quiet);

                    else if (all("verbose"))
                        PyRevitConfigs.SetLoggingLevel(PyRevitLogLevels.Verbose);

                    else if (all("debug"))
                        PyRevitConfigs.SetLoggingLevel(PyRevitLogLevels.Debug);

                    else
                        Console.WriteLine(string.Format("Logging Level is {0}", PyRevitConfigs.GetLoggingLevel().ToString()));
                }

                else if (all("filelogging")) {
                    if (any("enable", "disable"))
                        PyRevitConfigs.SetFileLogging(arguments["enable"].IsTrue);
                    else
                        Console.WriteLine(string.Format("File Logging is {0}",
                                                        PyRevitConfigs.GetFileLogging() ? "Enabled" : "Disabled"));
                }

                else if (all("startuptimeout")) {
                    var timeout = TryGetValue("<timeout>");
                    if (timeout is null)
                        Console.WriteLine(string.Format("Startup log timeout is set to: {0}",
                                                        PyRevitConfigs.GetStartupLogTimeout()));
                    else
                        PyRevitConfigs.SetStartupLogTimeout(int.Parse(timeout));
                }

                else if (all("loadbeta")) {
                    if (any("enable", "disable"))
                        PyRevitConfigs.SetLoadBetaTools(arguments["enable"].IsTrue);
                    else
                        Console.WriteLine(string.Format("Load Beta is {0}",
                                                        PyRevitConfigs.GetLoadBetaTools() ? "Enabled" : "Disabled"));
                }

                else if (all("cpyversion")) {
                    var cpyVersion = TryGetValue("<cpy_version>");
                    if (cpyVersion is null)
                        Console.WriteLine(string.Format("CPython version is set to: {0}",
                                                        PyRevitConfigs.GetCpythonEngineVersion()));
                    else
                        PyRevitConfigs.SetCpythonEngineVersion(int.Parse(cpyVersion));
                }

                else if (all("usercanupdate")) {
                    if (any("yes", "no"))
                        PyRevitConfigs.SetUserCanUpdate(arguments["yes"].IsTrue);
                    else
                        Console.WriteLine(string.Format("User {0} update",
                                                        PyRevitConfigs.GetUserCanUpdate() ? "CAN" : "CAN NOT"));
                }

                else if (all("usercanextend")) {
                    if (any("yes", "no"))
                        PyRevitConfigs.SetUserCanExtend(arguments["yes"].IsTrue);
                    else
                        Console.WriteLine(string.Format("User {0} extend",
                                                        PyRevitConfigs.GetUserCanExtend() ? "CAN" : "CAN NOT"));
                }

                else if (all("usercanconfig")) {
                    if (any("yes", "no"))
                        PyRevitConfigs.SetUserCanConfig(arguments["yes"].IsTrue);
                    else
                        Console.WriteLine(string.Format("User {0} config",
                                                        PyRevitConfigs.GetUserCanConfig() ? "CAN" : "CAN NOT"));

                }

                else if (all("colordocs")) {
                    if (any("enable", "disable"))
                        PyRevitConfigs.SetColorizeDocs(arguments["enable"].IsTrue);
                    else
                        Console.WriteLine(string.Format("Doc Colorizer is {0}",
                                                        PyRevitConfigs.GetColorizeDocs() ? "Enabled" : "Disabled"));
                }

                else if (all("tooltipdebuginfo")) {
                    if (any("enable", "disable"))
                        PyRevitConfigs.SetAppendTooltipEx(arguments["enable"].IsTrue);
                    else
                        Console.WriteLine(string.Format("Tooltip debug info is {0}",
                                                        PyRevitConfigs.GetAppendTooltipEx() ? "Enabled" : "Disabled"));
                }

                else if (all("routes")) {
                    if (all("port")) {
                        var portNumber = TryGetValue("<port_number>");
                        if (portNumber is null) {
                            Console.WriteLine(string.Format("Routes Port: {0}", PyRevitConfigs.GetRoutesServerPort()));
                        }
                        else
                            PyRevitConfigs.SetRoutesServerPort(int.Parse(portNumber));
                    }

                    else if (all("coreapi")) {
                        if (all("enable"))
                            PyRevitConfigs.SetRoutesLoadCoreAPIStatus(true);
                        else if (all("disable"))
                            PyRevitConfigs.SetRoutesLoadCoreAPIStatus(false);
                        else
                            Console.WriteLine(string.Format("Routes Core API is {0}",
                                                            PyRevitConfigs.GetRoutesLoadCoreAPIStatus() ? "Enabled" : "Disabled"));
                    }

                    else if (all("enable"))
                        PyRevitConfigs.EnableRoutesServer();

                    else if (all("disable"))
                        PyRevitConfigs.DisableRoutesServer();

                    else {
                        Console.WriteLine(string.Format("Routes Server is {0}",
                                                        PyRevitConfigs.GetRoutesServerStatus() ? "Enabled" : "Disabled"));
                    }
                }

                else if (all("agent")) {
                    var (lockKey, lockValue) = PyRevitCLIAgentCmds.ResolveLockArguments(arguments);

                    if (all("lock"))
                        PyRevitCLIAgentCmds.ConfigureLock(lockKey, lockValue);

                    else if (all("unlock"))
                        PyRevitCLIAgentCmds.ConfigureUnlock(lockKey, arguments["--all"].IsTrue);

                    else if (all("skills"))
                        PyRevitCLIAgentCmds.ConfigureUserSkills(
                            any("enable", "disable") ? arguments["enable"].IsTrue : null);

                    else if (all("sessionstart"))
                        PyRevitCLIAgentCmds.ConfigureSessionStart(
                            arguments["user"].IsTrue ? PyRevitConsts.ConfigsAgentSessionStartUser
                            : arguments["auto"].IsTrue ? PyRevitConsts.ConfigsAgentSessionStartAuto
                            : null);

                    else if (all("recordingstart"))
                        PyRevitCLIAgentCmds.ConfigureRecordingStart(
                            arguments["user"].IsTrue ? PyRevitConsts.ConfigsAgentRecordingStartUser
                            : arguments["auto"].IsTrue ? PyRevitConsts.ConfigsAgentRecordingStartAuto
                            : null);
                    else if (all("reckless"))
                        PyRevitCLIAgentCmds.ConfigureReckless(
                            any("enable", "disable") ? arguments["enable"].IsTrue : null);

                    else if (all("policy"))
                        PyRevitCLIAgentCmds.ConfigurePolicy(
                            arguments["readonly"].IsTrue ? PyRevitConsts.ConfigsAgentPolicyReadOnly
                            : arguments["ask"].IsTrue ? PyRevitConsts.ConfigsAgentPolicyAsk
                            : arguments["auto"].IsTrue ? PyRevitConsts.ConfigsAgentPolicyAuto
                            : null);

                    else if (all("engine"))
                        PyRevitCLIAgentCmds.ConfigureEngine(
                            arguments["ironpython"].IsTrue ? PyRevitConsts.ConfigsAgentEngineIronPython
                            : arguments["cpython"].IsTrue ? PyRevitConsts.ConfigsAgentEngineCPython
                            : null);

                    else if (any("enable", "disable"))
                        PyRevitCLIAgentCmds.ConfigureEnabled(arguments["enable"].IsTrue);

                    else
                        PyRevitCLIAgentCmds.ConfigureEnabled(null);
                }

                else if (all("telemetry")) {
                    if (all("utc")) {
                        if (any("yes", "no"))
                            PyRevitConfigs.SetUTCStamps(arguments["yes"].IsTrue);
                        else
                            Console.WriteLine(PyRevitConfigs.GetUTCStamps() ? "Using UTC timestamps" : "Using Local timestamps");
                    }

                    else if (all("file")) {
                        var destPath = TryGetValue("<dest_path>");
                        if (destPath is null)
                            Console.WriteLine(string.Format("Telemetry File Path: {0}", PyRevitConfigs.GetTelemetryFilePath()));
                        else {
                            PyRevitConfigs.EnableTelemetry(
                                telemetryFileDir: PyRevitCLIArguments.ExistingDirectory(destPath, "telemetry folder"));
                            Console.WriteLine(string.Format("Telemetry is Enabled. File Path: {0}",
                                                            PyRevitConfigs.GetTelemetryFilePath()));
                        }
                    }

                    else if (all("server")) {
                        var serverUrl = TryGetValue("<dest_path>");
                        if (serverUrl is null)
                            Console.WriteLine(string.Format("Telemetry Server Url: {0}", PyRevitConfigs.GetTelemetryServerUrl()));
                        else {
                            PyRevitConfigs.EnableTelemetry(telemetryServerUrl: serverUrl);
                            Console.WriteLine(string.Format("Telemetry is Enabled. Server Url: {0}",
                                                            PyRevitConfigs.GetTelemetryServerUrl()));
                        }

                    }

                    else if (all("hooks")) {
                        if (any("yes", "no"))
                            PyRevitConfigs.SetTelemetryIncludeHooks(arguments["yes"].IsTrue);
                        else
                            Console.WriteLine(PyRevitConfigs.GetTelemetryIncludeHooks() ? "Sending telemetry for hooks" : "Not sending telemetry for hooks");
                    }

                    else if (all("enable"))
                        PyRevitConfigs.EnableTelemetry();

                    else if (all("disable"))
                        PyRevitConfigs.DisableTelemetry();

                    else {
                        Console.WriteLine(string.Format("Telemetry is {0}",
                                                        PyRevitConfigs.GetTelemetryStatus() ? "Enabled" : "Disabled"));
                        Console.WriteLine(string.Format("File Path: {0}", PyRevitConfigs.GetTelemetryFilePath()));
                        Console.WriteLine(string.Format("Server Url: {0}", PyRevitConfigs.GetTelemetryServerUrl()));
                    }
                }

                else if (all("apptelemetry")) {
                    if (all("flags")) {
                        var flagsValue = TryGetValue("<flags>");
                        if (flagsValue is null)
                            Console.WriteLine(string.Format("App Telemetry Flags: {0}", PyRevitConfigs.GetAppTelemetryFlags()));
                        else
                            PyRevitConfigs.SetAppTelemetryFlags(flags: flagsValue);
                    }

                    else if (all("server")) {
                        var serverPath = TryGetValue("<server_path>");
                        if (serverPath is null)
                            Console.WriteLine(string.Format("App Telemetry Server: {0}", PyRevitConfigs.GetAppTelemetryServerUrl()));
                        else
                            PyRevitConfigs.EnableAppTelemetry(apptelemetryServerUrl: serverPath);

                    }

                    else if (all("enable"))
                        PyRevitConfigs.EnableAppTelemetry();

                    else if (all("disable"))
                        PyRevitConfigs.DisableAppTelemetry();

                    else {
                        Console.WriteLine(string.Format("App Telemetry is {0}",
                                                        PyRevitConfigs.GetAppTelemetryStatus() ? "Enabled" : "Disabled"));
                        Console.WriteLine(string.Format("Server Url: {0}", PyRevitConfigs.GetAppTelemetryServerUrl()));
                        Console.WriteLine(string.Format("App Telemetry flag is {0}",
                                                        PyRevitConfigs.GetAppTelemetryFlags()));
                    }
                }

                else if (all("outputcss")) {
                    var cssPath = TryGetValue("<css_path>");
                    if (cssPath is null)
                        Console.WriteLine(string.Format("Output Style Sheet is set to: {0}",
                                                        PyRevitConfigs.GetOutputStyleSheet()));
                    else
                        PyRevitConfigs.SetOutputStyleSheet(
                            cssPath == string.Empty ? cssPath : PyRevitCLIArguments.ExistingFile(cssPath, "style sheet"));
                }

                else if (all("seed")) {
                    bool lockSeedConfig = arguments["--lock"].IsTrue;
                    if (PyRevitConfigs.TrySeedConfig(lockSeedConfig)) {
                        Console.WriteLine(
                            "Configuration seeded to \"{0}\"{1}.",
                            PyRevitConsts.AdminConfigFilePath,
                            lockSeedConfig ? " and locked" : string.Empty);
                    }
                    else {
                        System.Console.Error.WriteLine(
                            "Error: No user configuration exists at \"{0}\"; nothing was seeded.",
                            PyRevitConsts.ConfigFilePath);
                        Environment.ExitCode = -1;
                    }
                }

                else if (all("seedshippeddefaults"))
                    PyRevitConfigs.SeedShippedExtensionDefaults();

                else if (all("reset")) {
                    bool dryRun = arguments["--dryrun"].IsTrue;
                    var removed = PyRevitConfigs.ResetConfig(TryGetValue("<section>"), dryRun, out string backupPath);
                    if (removed.Count == 0)
                        Console.WriteLine("Nothing to reset.");
                    else {
                        if (backupPath != null)
                            Console.WriteLine(string.Format("Backed up config to \"{0}\"", backupPath));
                        foreach (var item in removed)
                            Console.WriteLine(string.Format("{0} {1}", dryRun ? "Would reset" : "Reset", item));
                    }
                }

                else if (any("enable", "disable")) {
                    if (arguments["<option_path>"] != null) {
                        // extract section and option names
                        string orignalOptionValue = TryGetValue("<option_path>");
                        if (orignalOptionValue.Split(':').Count() == 2) {
                            string configSection = orignalOptionValue.Split(':')[0];
                            string configOption = orignalOptionValue.Split(':')[1];

                            var cfg = PyRevitConfigs.GetConfigFile();
                            cfg.SetSectionKeyValue(
                                configSection, configOption, arguments["enable"].IsTrue);
                        }
                        else
                            ReportInvalidOptionPath(orignalOptionValue, arguments["enable"].IsTrue ? "enable" : "disable");
                    }
                }

                else {
                    if (arguments["<option_path>"] != null) {
                        // extract section and option names
                        string orignalOptionValue = TryGetValue("<option_path>");
                        if (orignalOptionValue.Split(':').Count() == 2) {
                            string configSection = orignalOptionValue.Split(':')[0];
                            string configOption = orignalOptionValue.Split(':')[1];

                            var cfg = PyRevitConfigs.GetConfigFile();

                            // if no value provided, read the value
                            var optValue = TryGetValue("<option_value>");
                            if (optValue is not null)
                                cfg.SetSectionKeyValue(configSection, configOption, optValue);
                            else {
                                var existingVal = cfg.GetSectionKeyValueOrDefault<string>(configSection, configOption);
                                if (existingVal is not null)
                                    Console.WriteLine($"{configOption} = {existingVal}");
                                else
                                    Console.WriteLine($"Configuration key \"{configOption}\" is not set");
                            }
                        }
                        else
                            ReportInvalidOptionPath(orignalOptionValue, TryGetValue("<option_value>"));
                    }
                }
            }

            else if (all("doctor")) {
                if (IsHelpMode)
                    PyRevitCLIAppCmds.RunDoctor("--wrappedhelp");

                else if (TryGetValue("<doctor_command>") is var doctorCommand && doctorCommand != null)
                    PyRevitCLIAppCmds.RunDoctor(doctorCommand, dryRun: arguments["--dryrun"].IsTrue, force: arguments["--force"].IsTrue, keepConfig: arguments["--keep-config"].IsTrue, keepExtensions: arguments["--keep-extensions"].IsTrue);

                else if (all("doctor", "--list"))
                    PyRevitCLIAppCmds.RunDoctor("--list");

                else
                    PyRevitCLIAppCmds.RunDoctor("");
            }

            else if (IsHelpMode) PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.Main);
        }

        // internal helper functions:
        private static PyRevitCLICommandType ConfigsHelpType(IDictionary<string, ValueObject> parsedArguments) =>
            PyRevitCLIErrors.ConfigsGroupHelpType(PyRevitCLIArguments.Values(parsedArguments, "<config_words>").FirstOrDefault());

        private static void ReportInvalidOptionPath(string optionPath, string optionValue) {
            System.Console.Error.WriteLine(PyRevitCLIErrors.InvalidOptionPathMessage(optionPath, optionValue));
            Environment.ExitCode = -1;
        }

        private static void OpenLink(string url) {
            if (IsHelpMode)
                PyRevitCLIAppHelps.PrintHelp(PyRevitCLICommandType.Main);
            else
                CommonUtils.OpenUrl(url);
        }

        private static bool all(params string[] keywords) {
            logger.Debug("Checking for all: {0}", string.Join(",", keywords));
            foreach (var keyword in keywords)
                if (!arguments.ContainsKey(keyword) || !arguments[keyword].IsTrue) {
                    logger.Debug("Missing: {0}", keyword);
                    return false;
                }
            return true;
        }

        private static bool any(params string[] keywords) {
            logger.Debug("Checking for any: {0}", string.Join(",", keywords));
            foreach (var keyword in keywords)
                if (arguments[keyword].IsTrue) {
                    logger.Debug("Matching: {0}", keyword);
                    return true;
                }
            return false;
        }

        internal static string TryGetValue(string key, string defaultValue = null) {
            return PyRevitCLIArguments.Value(arguments, key, defaultValue);
        }

        /// <summary>
        /// Options whose value is a credential. Kept next to the factory that reads
        /// them so a new secret option cannot be added to one and forgotten in the other.
        /// </summary>
        private static readonly HashSet<string> SecretArgumentKeys = new HashSet<string> {
            "--token",
            "--password",
            "--username"
        };

        private const string SecretRedactedPlaceholder = "***redacted***";

        internal static GitInstallerCredentials TryGetCredentials() {
            GitInstallerCredentials credentials = null;
            if (TryGetValue("--password") is string password)
                credentials = new GitInstallerUsernamePasswordCredentials {
                    Username = TryGetValue("--username"),
                    Password = password
                };
            else if (TryGetValue("--token") is string accessToken)
                credentials = new GitInstallerAccessTokenCredentials {
                    AccessToken = accessToken
                };

            return credentials;
        }

        // private:
        /// <summary>
        /// Echoes the active arguments for --debug. Secret-bearing options are
        /// replaced with a placeholder: this is the one place a --token or
        /// --password would otherwise be printed, and --debug output is routinely
        /// captured into a CI job's build log.
        /// <para>
        /// Only the named options are covered. A credential embedded in a
        /// positional argument - a repo URL of the form
        /// https://user:token@host/... - is still printed verbatim, because
        /// redaction of arbitrary values would hide the argument being diagnosed.
        /// </para>
        /// </summary>
        private static void PrintArguments(IDictionary<string, ValueObject> arguments) {
            var activeArgs = arguments.Where(x => x.Value != null && (x.Value.IsTrue || x.Value.IsString));
            foreach (var arg in activeArgs) {
                if (SecretArgumentKeys.Contains(arg.Key))
                    Console.WriteLine("{0} = {1}", arg.Key, SecretRedactedPlaceholder);
                else
                    Console.WriteLine("{0} = {1}", arg.Key, arg.Value.ToString());
            }
        }

        private static void LogException(Exception ex, PyRevitCLILogLevel logLevel) =>
            logger.Error(PyRevitCLIErrors.DescribeException(ex, logLevel == PyRevitCLILogLevel.Debug));
    }
}
