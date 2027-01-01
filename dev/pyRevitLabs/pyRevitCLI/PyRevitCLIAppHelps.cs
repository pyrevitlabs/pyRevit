using System;
using System.Collections.Generic;
using System.Linq;
using pyRevitLabs.Common.Extensions;
using pyRevitLabs.PyRevit;
using pyRevitLabs.TargetApps.Revit;

namespace pyRevitCLI {
    internal static class PyRevitCLIAppHelps {
        private static readonly string RevitYearExample =
            "Revit version year e.g. " + RevitProductData.MinimumSupportedProductYear;
        private const string EngineVersionDescription =
            "Engine version to be used: 2712 (IronPython 2.7.12) or 342 (IronPython 3.4.2)";

        internal static void PrintHelp(PyRevitCLICommandType commandType) {
            PrintHelp(commandType, 0);
        }
        internal static void PrintHelp(PyRevitCLICommandType commandType, int exitCode) {
            var helpText = HelpText(commandType);
            if (helpText != null)
                Console.WriteLine(helpText);
            Environment.Exit(exitCode);
        }

        /// <summary>
        /// Builds the <c>--help</c> page of a command.
        /// </summary>
        /// <returns>The page text, or null when the command has no page of its own.</returns>
        internal static string HelpText(PyRevitCLICommandType commandType) {
            switch (commandType) {

                case PyRevitCLICommandType.Main:
                    return BuildHelp(
                        null,
                        header: "Usage: pyrevit COMMAND [OPTIONS]\n\npyRevit environment and clones manager",
                        footer: "Run 'pyrevit COMMAND --help' for more information on a command.",
                        optionsfirst: true,
                        commands: new Dictionary<string, string>() {
                            { "env",                    "Print environment information and manage the system PATH" },
                            { "update",                 "Update remote resources used by this utility" },
                            { "clone",                  "Create a clone of pyRevit (downloads pre-built bin/ from public GitHub Release assets)" },
                            { "clones",                 "Manage pyRevit clones" },
                            { "attach",                 "Attach pyRevit clone to installed Revit" },
                            { "attached",               "Manage pyRevit attachments to installed Revit" },
                            { "switch",                 "Switch active pyRevit clone" },
                            { "detach",                 "Detach pyRevit clone from installed Revit" },
                            { "extend",                 "Create a clone of a third-party pyRevit extension on this machine" },
                            { "extensions",             "Manage pyRevit extensions" },
                            { "releases",               "Info about pyRevit releases" },
                            { "revits",                 "Manage installed Revits" },
                            { "run",                    "Run python script in Revit" },
                            { "launch",                 "Start Revit on a clone and engine without changing the attachment" },
                            { "agent",                  "Talk to Revit sessions through the pyRevit agent host" },
                            { "mcp",                    "Run the pyRevit MCP server, or register it with an MCP client" },
                            { "caches",                 "Manage pyRevit caches" },
                            { "config",                 "Configure pyRevit for current user" },
                            { "configs",                "Manage pyRevit configurations" },
                            { "doctor",                 "Fix potential or real problems" },
                        },
                        helpCommands: new Dictionary<string, string>() {
                            { "wiki",                   "Open pyRevit Wiki" },
                            { "blog",                   "Open pyRevit blog" },
                            { "docs",                   "Open pyRevit docs" },
                            { "source",                 "Open pyRevit source repo" },
                            { "youtube",                "Open pyRevit on YouTube" },
                            { "support",                "Open pyRevit support page" },
                        },
                        options: new Dictionary<string, string>() {
                            { "-h --help",              "Show this help" },
                            { "-V --version",           "Show version" },
                            { "--usage",                "Print all usage patterns" },
                            { "--verbose",              "Print info messages" },
                            { "--debug",                "Print docopt options and logger debug messages" },
                            { "--log=<log_file>",       "Output log messages to external log file" },
                        }
                    );

                case PyRevitCLICommandType.Env:
                    return BuildHelp(
                        new List<string>() { "env" },
                        header: "Print environment information and manage the system PATH",
                        commands: new Dictionary<string, string>() {
                            { "path",                  "List, add or remove directories in the user or machine PATH" },
                        },
                        options: new Dictionary<string, string>() {
                            { "--json",                 "Switch output format to json" },
                            { "--redact",               "Mask user names, user profile folders, server names and Git URLs so the report can be shared publicly" },
                            { "list | ensure | remove", "Report the PATH entries, add a directory when missing, or drop every copy of it" },
                            { "which",                  "List every pyrevit.exe on the machine and user PATH; a new terminal runs the first one" },
                            { "<dir>",                  "Directory to add to or remove from the PATH" },
                            { "--scope=<scope>",        "PATH to target: user (default) or machine" },
                            { "--first",                "Make <dir> the first entry of that PATH, so it wins over the other entries of the same scope" },
                        });

                case PyRevitCLICommandType.Update:
                    return BuildHelp(
                        new List<string>() { "update" },
                        header: "Update remote resources used by this utility e.g. Revit product information"
                        );

                case PyRevitCLICommandType.Clone:
                    return BuildHelp(
                        new List<string>() { "clone" },
                        header: "Create a clone of pyRevit on this machine",
                        options: new Dictionary<string, string>() {
                            { "<clone_name>",           "Name of this new clone" },
                            { "<deployment_name>",      "Deployment configuration to deploy from" },
                            { "--dest=<dest_path>",     "Clone destination directory" },
                            { "--branch=<branch_name>", "Branch or release tag to clone from" },
                            { "--skip-bin",             "Skip downloading pre-built binaries" },
                            { "--image=<image_url>",    "Clone from a custom image (.zip archive url or path)" },
                            { "--source=<repo_url>",    "Clone source git repo url" },
                            { "--username=<username>",  "Username to access private repo. Must be specified with --password" },
                            { "--password=<password>",  "Password to access private repo. Must be specified with --username" },
                            { "--token=<auth_token>",   "Access token to access private repo" },
                        });

                case PyRevitCLICommandType.Clones:
                    return BuildHelp(
                        new List<string>() { "clones" },
                        header: "Manage pyRevit clones",
                        commands: new Dictionary<string, string>() {
                            { "info",                   "Print info about clone" },
                            { "open",                   "Open clone directory in file browser" },
                            { "add",                    "Register an existing clone" },
                            { "add this",               "Register clone that contains this utility" },
                            { "forget",                 "Forget a registered clone" },
                            { "rename",                 "Rename a clone" },
                            { "delete",                 "Delete a clone" },
                            { "branch",                 "Get/Set branch of a clone deployed from git repo" },
                            { "version",                "Get/Set version of a clone deployed from git repo" },
                            { "commit",                 "Get/Set head commit of a clone deployed from git repo" },
                            { "origin",                 "Get/Set origin of a clone deployed from git repo" },
                            { "update",                 "Update clone to latest using the original source, deployment, and branch (refreshes bin/ from CI unless --skip-bin)" },
                            { "deployments",            "List deployments available in a clone" },
                            { "engines",                "List engines available in a clone" },
                        },
                        options: new Dictionary<string, string>() {
                            { "<clone_name>",           "Name of target clone" },
                            { "<clone_path>",           "Path of clone" },
                            { "<clone_new_name>",       "New name of clone" },
                            { "<branch_name>",          "Clone branch to checkout" },
                            { "<tag_name>",             "Clone tag to rebase to" },
                            { "<commit_hash>",          "Clone commit to rebase to" },
                            { "<origin_url>",           "New clone remote origin url" },
                            { "--force",                "Just do it; I know what I am doing" },
                            { "--all",                  "All clones" },
                            { "--clearconfigs",         "Also delete the active pyRevit config file, including settings unrelated to the deleted clones; with an all-users install this is the machine-wide file. Only applies with --all" },
                            { "--reset",                "Reset remote origin url to default" },
                            { "--skip-bin",             "Skip downloading CI binaries on update" },
                            { "--username=<username>",  "Username to access private repo. Must be specified with --password" },
                            { "--password=<password>",  "Password to access private repo. Must be specified with --username" },
                            { "--token=<auth_token>",   "Access token to access private repo" },
                        });

                case PyRevitCLICommandType.Attach:
                    return BuildHelp(
                        new List<string>() { "attach" },
                        header: "Attach pyRevit clone to installed Revit",
                        options: new Dictionary<string, string>() {
                            { "<clone_name>",           "Name of target clone" },
                            { "default",                "Use default engine" },
                            { "<engine_version>",       EngineVersionDescription },
                            { "<revit_year>",           RevitYearExample },
                            { "--installed",            "All installed Revits" },
                            { "--attached",             "All currently attached Revits" },
                            { "--allusers",             "Attach for all users" },
                        });

                case PyRevitCLICommandType.Detach:
                    return BuildHelp(
                        new List<string>() { "detach" },
                        header: "Detach a clone from Revit.",
                        options: new Dictionary<string, string>() {
                            { "--all",                  "All attached Revits" },
                            { "<revit_year>",           RevitYearExample },
                        }
                    );

                case PyRevitCLICommandType.Attached:
                    return BuildHelp(
                        new List<string>() { "attached" },
                        header: "List all attached clones.",
                        options: new Dictionary<string, string>() {
                            { "<revit_year>",           RevitYearExample },
                        }
                    );

                case PyRevitCLICommandType.Switch:
                    return BuildHelp(
                        new List<string>() { "switch" },
                        header: "Quick switch clone of an existing attachment to another.",
                        options: new Dictionary<string, string>() {
                            { "<clone_name>",           "Name of target clone to switch to" },
                            { "<revit_year>",           RevitYearExample },
                        }
                    );

                case PyRevitCLICommandType.Extend:
                    return BuildHelp(
                        new List<string>() { "extend" },
                        header: "Create a clone of a third-party pyRevit extension on this machine",
                        options: new Dictionary<string, string>() {
                            { "ui | lib",               "Type of custom extension to install" },
                            { "<extension_name>",       "Extension name to install" },
                            { "<repo_url>",             "Extension source git repo url" },
                            { "--dest=<dest_path>",     "Extension destination directory" },
                            { "--branch=<branch_name>", "Branch or tag to clone from" },
                            { "--username=<username>",  "Username to access private repo. Must be specified with --password" },
                            { "--password=<password>",  "Password to access private repo. Must be specified with --username" },
                            { "--token=<auth_token>",   "Access token to access private repo" },
                            { "--persist-credentials",  "Save credentials to the pyRevit config file (encrypted with Windows DPAPI, readable only by your Windows user) so the extension can be updated later by `pyrevit extensions update` or the in-Revit extension manager" }
                        }
                    );

                case PyRevitCLICommandType.Extensions:
                    return BuildHelp(
                        new List<string>() { "extensions" },
                        header: "Manage installed pyRevit extensions",
                        mgmtCommands: new Dictionary<string, string>() {
                            { "paths",                  "Manage extension load-time search paths" },
                            { "sources",                "Manage third-party extension lookup paths" },
                        },
                        commands: new Dictionary<string, string>() {
                            { "search",                 "Search for a third-party extension" },
                            { "info",                   "Print info about an extension" },
                            { "help",                   "Open extension help page (if exists)" },
                            { "open",                   "Open installed extension path in file explorer" },
                            { "delete",                 "Delete an installed extension" },
                            { "origin",                 "Get/Set head origin of an extension deployed from git repo" },
                            { "enable | disable",       "Enable/Disable loading of an extension" },
                            { "update",                 "Update an installed extension, using its stored credential when no --token or --username is given" }
                        },
                        options: new Dictionary<string, string>() {
                            { "<search_pattern>",       "Search pattern for extension name (regex)" },
                            { "<extension_name>",       "Target extension name" },
                            { "<clone_name>",           "Name of the clone whose extension to open, enable or disable" },
                            { "<origin_url>",           "New extension remote origin url" },
                            { "--reset",                "Reset remote origin url to default" },
                            { "--all",                  "All extensions" },
                            { "--check",                "With update: only fetch and report how many commits behind each extension is, without changing it. Exit code 0 when there is no update, 1 when there is at least one, -1 on error" },
                            { "--username=<username>",  "Username to access private repo. Must be specified with --password" },
                            { "--password=<password>",  "Password to access private repo. Must be specified with --username" },
                            { "--token=<auth_token>",   "Access token to access private repo" },
                        }
                    );

                case PyRevitCLICommandType.ExtensionsPaths:
                    return BuildHelp(
                        new List<string>() { "extensions paths" },
                        header: "Manage extension load-time search paths",
                        commands: new Dictionary<string, string>() {
                            { "add",                    "Add a new search path" },
                            { "forget",                 "Remove an existing search path" },
                        },
                        options: new Dictionary<string, string>() {
                            { "--all",                  "All extension search paths" },
                            { "<extensions_path>",      "Load-time search path" },
                        }
                    );

                case PyRevitCLICommandType.ExtensionsSources:
                    return BuildHelp(
                        new List<string>() { "extensions sources" },
                        header: "Manage third-party extension lookup paths",
                        commands: new Dictionary<string, string>() {
                            { "add",                    "Add a new lookup path" },
                            { "forget",                 "Remove an existing lookup path" },
                        },
                        options: new Dictionary<string, string>() {
                            { "--all",                  "All extension lookup paths" },
                            { "<source_json_or_url>",   "Path or url to extension definition json" },
                        }
                    );

                case PyRevitCLICommandType.Releases:
                    return BuildHelp(
                        new List<string>() { "releases" },
                        header: "Info on pyRevit Releases, listed newest version first",
                        commands: new Dictionary<string, string>() {
                            { "open",                   "Open release page in default browser" },
                            { "download installer",     "Download EXE installer for given release, if exists" },
                            { "download archive",       "Download Zip archive for given release" }
                        },
                        options: new Dictionary<string, string>() {
                            { "--pre",                  "Include pre-releases in the search" },
                            { "--notes",                "Print release notes" },
                            { "latest",                 "Match latest release only" },
                            { "<search_pattern>",       "Pattern to search releases" },
                            { "--dest=<dest_path>",     "Destination file or directory to download to" },
                            { "--admin",                "Download the admin (all users) installer; installer only" }
                        });

                case PyRevitCLICommandType.Revits:
                    return BuildHelp(
                        new List<string>() { "revits" },
                        header: "Manage installed and running Revits and addons",
                        commands: new Dictionary<string, string>() {
                            { "killall",                "Kill all running Revits, or only those of <revit_year>" },
                            { "fileinfo",               "Print information about a Revit model file" },
                        },
                        options: new Dictionary<string, string>() {
                            { "--installed",            "Installed Revits only" },
                            { "--supported",            "Supported Revits only" },
                            { "--csv=<output_file>",    "Output csv file path" },
                            { "<revit_year>",           "Target Revit year (major version)" },
                            { "<file_or_dir_path>",     "Target file or directory" },
                            { "--rvt",                  "Include Revit Project files (default when not provided)" },
                            { "--rte",                  "Include Revit Project Template files" },
                            { "--rfa",                  "Include Revit Family files" },
                            { "--rft",                  "Include Revit Family Template files" },
                        });

                case PyRevitCLICommandType.Run:
                    return BuildHelp(
                        new List<string>() { "run" },
                        header: "Run python script in Revit",
                        commands: new Dictionary<string, string>() {
                            { "commands",               "List the run command names" },
                        },
                        options: new Dictionary<string, string>() {
                            { "<script_or_command_name>",
                                                        "Target script path or run command name" },
                            { "--revit=<revit_year>",   "Target Revit year e.g. " + RevitProductData.MinimumSupportedProductYear },
                            { "--models=<model_list_file>",
                                                        "Text file listing the model files to run the script on; requires --revit" },
                            { "--clone=<clone_name_or_path>",
                                                        "Run on this clone's default engine instead of the attached clone, without attaching it; writes a loader manifest with the standard add-in id, so Revit loads that clone's loader and not the attached one" },
                            { "--inputs=<inputs_json>", "JSON object exposed to the script as JSON text in `__inputs__`" },
                            { "--inputs-file=<inputs_file>",
                                                        "Path of a JSON file whose object is exposed to the script as JSON text in `__inputs__`" },
                            { "--purge",                "Remove temporary run environment after completion" },
                            { "--allowdialogs",         "To allow dialogs during journal playback" },
                            { "--import=<import_path>", "Copy content of this folder into the runtime temp path." },
                            { "<model_file>",           "Target Revit model file path" },
                        });

                case PyRevitCLICommandType.Launch:
                    return BuildHelp(
                        new List<string>() { "launch" },
                        header: "Start Revit on a pyRevit clone and engine without changing the attachment.\n"
                                + "The command stays running while Revit runs and removes its temporary files when Revit exits.",
                        options: new Dictionary<string, string>() {
                            { "<clone_name_or_path>",   "Name of a registered clone, or the path of a clone" },
                            { "default",                "Use default engine" },
                            { "<engine_version>",       EngineVersionDescription },
                            { "<revit_year>",           RevitYearExample },
                            { "<model_file>",           "Model file Revit opens once it has started" },
                            { "--isolated",             "Give the session its own pyRevit config folder, seeded with a copy of the current config" },
                            { "--filelogging",          "Write the session's runtime log to a file, read with 'pyrevit agent log'; needs --isolated" },
                            { "--language=<code>",      "Revit UI language code e.g. ENU" },
                        });

                case PyRevitCLICommandType.Caches:
                    return BuildHelp(
                        new List<string>() { "caches" },
                        header: "Manage pyRevit caches\n"
                                + "Clearing refuses while Revit is running for an affected year, unless --force is given.",
                        commands: new Dictionary<string, string>() {
                            { "clear",                  "Clear existing pyRevit caches" },
                        },
                        options: new Dictionary<string, string>() {
                            { "bim360",                 "Clear the BIM360 caches instead of the pyRevit caches" },
                            { "--all",                  "All Revit version caches" },
                            { "<revit_year>",           "Caches for specific Revit version year e.g. " + RevitProductData.MinimumSupportedProductYear },
                            { "--force",                "End the running Revit processes of the affected years without saving, then clear" },
                        });

                case PyRevitCLICommandType.Config:
                    return BuildHelp(
                        new List<string>() { "config" },
                        header: "Configure pyRevit for current user from existing configuration file",
                        options: new Dictionary<string, string>() {
                            { "--from=<template_config_path>",
                                                        "Existing config file" },
                        });

                case PyRevitCLICommandType.AgentSetup:
                    return BuildHelp(
                        new List<string>() { "agent setup" },
                        header: "Connect pyRevit to the AI apps on this machine and install the skills for the ones that read skill folders",
                        options: new Dictionary<string, string>() {
                            { "--client=<client>",      "Set up only this client: claude, codex, cursor, vscode, opencode or copilot; skips detection" },
                            { "--force",                "Replace a registration that points at a different pyRevit install" },
                            { "--json",                 "Print the result per client as json" },
                        });

                case PyRevitCLICommandType.Agent:
                    return BuildHelp(
                        new List<string>() { "agent" },
                        header: "Talk to running Revit sessions through the pyRevit agent host",
                        commands: new Dictionary<string, string>() {
                            { "status",                 "List running Revit sessions with the agent host" },
                            { "context",                "Print the context of a Revit session (document, view, selection...)" },
                            { "capture",                "Save a PNG of a Revit view" },
                            { "inspect",                "Describe elements of a document by id" },
                            { "new-project",            "Create a project from a template, save it and open it in Revit" },
                            { "new-family",             "Create a family from a template, save it and open it in Revit" },
                            { "open",                   "Open an existing project or family in Revit, or activate it if it is open" },
                            { "lookup",                 "Look up a Revit API type or member in the running Revit" },
                            { "run",                    "Run a Python script in Revit through the agent host" },
                            { "runs",                   "List recent agent runs" },
                            { "show",                   "Print the record of an agent run" },
                            { "log",                    "Print the runtime log of a Revit session; needs file logging" },
                            { "session",                "Show (status), request, pause or end the agent session; only Revit can start one" },
                            { "record",                 "Start, stop or check a recording of what happens in Revit; the user confirms a start in Revit" },
                            { "recordings",             "List recent recordings" },
                            { "setup",                  "Connect pyRevit to the AI apps on this machine and install the skills" },
                            { "skills",                 "Install, check or remove the shipped agent skills in the skill folders of other coding agents" },
                        },
                        options: new Dictionary<string, string>() {
                            { "--json",                 "Print status as json" },
                            { "<view>",                 "View name, sheet number, view id, active or 3d (default: active)" },
                            { "--view-type=<view_type>", "Revit ViewType such as FloorPlan or Section; narrows a view name shared by several views" },
                            { "--mode=<capture_mode>",  "export (default), viewport or screen, for 'agent capture'" },
                            { "--width=<pixels>",       "Image width, 320 to 2400 (default 1280)" },
                            { "--out=<png_file>",       "Write the capture to this file; otherwise the host keeps it under %APPDATA%\\pyRevit\\agent\\captures" },
                            { "<element_id>",           "Element ids to inspect, at most 50" },
                            { "--no-parameters",        "Leave the parameters out of 'agent inspect'" },
                            { "<project_path>",         "Path of the .rvt file to create; it must not exist" },
                            { "--template=<template_path>", "Path of the .rte template for 'agent new-project' (default: Revit's default project template)" },
                            { "<family_template>",      "Path of the .rft template for 'agent new-family' (default: the Generic Model family template)" },
                            { "<family_path>",          "Path of the .rfa file to create; it must not exist" },
                            { "<document_path>",        "Path of the .rvt or .rfa file to open; workshared projects are refused" },
                            { "<api_name>",             "Revit API type or member, e.g. Wall, Wall.Create, ElementId.Value" },
                            { "<script_file>",          "Python script to run" },
                            { "--mode=<run_mode>",      "query (default), dry_run or modify" },
                            { "--engine=<engine_name>", "ironpython or cpython (default: configured agent engine; refused if an administrator locked another)" },
                            { "--title=<run_title>",    "Run title; used as the undo name for modify runs" },
                            { "--inputs=<inputs_json>", "JSON object exposed to the script as `inputs`" },
                            { "--revit=<year|pid|clone>", "Target Revit year, process id or clone name when several are running" },
                            { "--timeout=<seconds>",    "Stop the script after this many seconds (default 300, max 3600)" },
                            { "--workspace=<folder>",   "Folder of your own modules to put on sys.path for the run" },
                            { "--document=<document_key>", "Document to run, capture or inspect in: a key from 'agent context' (default: the active document)" },
                            { "--title=<request_title>", "What 'agent capture', 'agent inspect', 'agent new-project', 'agent new-family' or 'agent open' is for; shown in Revit's agent panel" },
                            { "--limit=<count>",        "Number of runs to list (default 20)" },
                            { "<run_id>",               "Run id printed by 'agent run' or 'agent runs', or the request id (req-...) of a request that got no answer" },
                            { "--tail=<count>",         "Print only the last lines of the log, for 'agent log'" },
                            { "--reason=<reason>",      "Why the session or recording is needed; shown to the user in Revit" },
                            { "<action>",               "start, stop or status, for 'agent record'" },
                            { "--no-screenshots",       "Record without screenshots" },
                            { "--screenshot-interval=<seconds>", "Minimum seconds between screenshots, 0 to 3600 (default 5); 0 takes one at every opportunity until --max-screenshots is reached" },
                            { "--max-screenshots=<count>", "Most screenshots in one recording, 0 to 100 (default 20)" },
                            { "--max-events=<count>",   "Most events in one recording, 1 to 20000 (default 5000)" },
                            { "--max-duration=<seconds>", "Stop the recording after this long, 1 to 14400 (default 1800)" },
                        },
                        footer: "    Run 'pyrevit agent skills --help' for the options of the skills commands.");

                case PyRevitCLICommandType.AgentSkills:
                    return BuildHelp(
                        new List<string>() { "agent skills" },
                        header: "Install, check or remove the shipped agent skills in the skill folders of other coding agents",
                        commands: new Dictionary<string, string>() {
                            { "install",                "Copy the shipped skills into the skills folder of each target; refreshes stale copies" },
                            { "status",                 "Report each skill per target as current, stale, edited, missing, foreign or failed" },
                            { "uninstall",              "Remove the skills pyRevit installed; a folder pyRevit did not write is never touched" },
                        },
                        options: SkillsOptions());

                case PyRevitCLICommandType.Mcp:
                    return BuildHelp(
                        new List<string>() { "mcp" },
                        header: "Run the pyRevit MCP server over stdio, or register it with an MCP client",
                        commands: new Dictionary<string, string>() {
                            { "(no command)",           "Run the MCP server over stdio" },
                            { "install",                "Register 'pyrevit mcp' with an MCP client" },
                            { "uninstall",              "Remove 'pyrevit mcp' from an MCP client" },
                        },
                        options: new Dictionary<string, string>() {
                            { "--revit=<year|pid|clone>", "Default target Revit year, process id or clone name for the server" },
                            { "claude | codex | chatgpt", "Claude Code; OpenAI Codex and the ChatGPT desktop app (codex CLI, else ~/.codex/config.toml)" },
                            { "cursor | vscode",        "Cursor, Visual Studio Code (configured through mcp.json)" },
                            { "opencode",               "OpenCode (configured through opencode.json / opencode.jsonc)" },
                            { "copilot",                "GitHub Copilot app and CLI (configured through mcp-config.json)" },
                            { "--project",              "Register for the current directory instead of the user" },
                            { "--all",                  "Remove 'pyrevit mcp' from the user-level config of every MCP client" },
                            { "--owned",                "With --all, keep registrations that point to another pyrevit.exe" },
                        });

                case PyRevitCLICommandType.Configs:
                    return BuildHelp(
                        new List<string>() { "configs" },
                        header: "Manage pyRevit configurations",
                        mgmtCommands: new Dictionary<string, string>() {
                            { "routes",                 "Routes configurations" },
                            { "agent",                  "Agent host configurations (enable, policy, default engine, user skills, session and recording start, reckless runs, admin lock)" },
                            { "telemetry",              "Script Telemetry configurations" },
                            { "apptelemetry",           "Application Telemetry configurations" },
                        },
                        commands: new Dictionary<string, string>() {
                            { "bincache",               "Enable/Disable binary cache for caching extension info" },
                            { "checkupdates",           "Check updates on startup (for git clones only)" },
                            { "autoupdate",             "Auto update on startup (for git clones only)" },
                            { "rocketmode",             "Rocket mode" },
                            { "logs",                   "Debug logging (reporting) levels" },
                            { "filelogging",            "Debug file logging (slows down the load process)" },
                            { "startuptimeout",         "Startup log window timeout" },
                            { "loadbeta",               "Load beta tools" },
                            { "cpyversion",             "CPython engine version" },
                            { "usercanupdate",          "Enable/Disable Update button in pyRevit" },
                            { "usercanextend",          "Enable/Disable Extensions button in pyRevit" },
                            { "usercanconfig",          "Enable/Disable Settings button in pyRevit" },
                            { "colordocs",              "Enable/Disable Document Colorizer" },
                            { "tooltipdebuginfo",       "Enable/Disable showing tool debug info in extended tooltips" },
                            { "outputcss",              "Output window styling" },
                            { "seed",                   "Seed existing configuration file to %PROGRAMDATA%" },
                            { "seedshippeddefaults",    "Write disabled flags for shipped extensions with default_enabled=False" },
                            { "reset",                  "Reset settings to their defaults, optionally for one section" },
                        },
                        options: new Dictionary<string, string>() {
                            { "none | verbose | debug", "Debug log levels" },
                            { "enable | disable",       "Enable/Disable config option" },
                            { "yes | no",               "Activate/Deactivate config option" },
                            { "file | server",          "Set path for file logging, or url for server logging" },
                            { "hooks",                  "Activate/Deactivate telemetry for hooks" },
                            { "<timeout>",              "Startup log window timeout in seconds" },
                            { "<cpy_version>",          "CPython engine version e.g. 3123 (CPython 3.12.3)" },
                            { "<port_number>",          "Port number for the Routes server" },
                            { "<dest_path>",            "Telemetry folder for file, telemetry server url for server" },
                            { "<flags>",                "Application events to send telemetry for, as a hex bit mask e.g. 0x1d17e7f7ff59" },
                            { "<server_path>",          "Application telemetry server url" },
                            { "<css_path>",             "Target css file path for output styling" },
                            { "--lock",                 "Lock seed file by admin user" },
                            { "<section>",              "Config section to reset; all sections except environment when omitted" },
                            { "--dryrun",               "List what would be reset without changing the config" },
                            { "<option_path>",          "Custom option path formatted as \"section:option\"" },
                            { "<option_value>",         "Custom option value" },
                        });

                case PyRevitCLICommandType.ConfigsRoutes:
                    return BuildHelp(
                        new List<string>() { "configs routes" },
                        header: "Configure the pyRevit Routes server.\n"
                                + "Run a command without a value to print the current setting.",
                        commands: new Dictionary<string, string>() {
                            { "port",                   "Port the Routes server listens on (default " + PyRevitConsts.ConfigsRoutesPortDefault + ")" },
                            { "coreapi",                "Load the Routes core API endpoints" },
                        },
                        options: new Dictionary<string, string>() {
                            { "enable | disable",       "Enable/Disable the Routes server, or the core API" },
                            { "<port_number>",          "Port number for the Routes server" },
                        });

                case PyRevitCLICommandType.ConfigsAgent:
                    return BuildHelp(
                        new List<string>() { "configs agent" },
                        header: "Configure the pyRevit agent host in Revit.\n"
                                + "Run a command without a value to print the current setting.",
                        commands: new Dictionary<string, string>() {
                            { "policy",                 "What agent scripts may do to the model" },
                            { "engine",                 "Python engine for agent runs that do not name one (default ironpython)" },
                            { "skills",                 "Let the agent use the user's own skills" },
                            { "sessionstart",           "How agent sessions start: user (default), in Revit's agent panel, or auto, with an agent's first request" },
                            { "recordingstart",         "How recordings start: user (default), with your click in Revit's agent panel, or auto, when the CLI or an agent asks" },
                            { "reckless",               "Run scripts without a timeout and transaction tracking; needs confirmation in Revit" },
                        },
                        options: new Dictionary<string, string>() {
                            { "enable | disable",       "Start the host on the next pyRevit load, or turn the option off" },
                            { "readonly",               "Queries and dry runs only" },
                            { "ask",                    "Each modify run needs approval in Revit (default)" },
                            { "auto",                   "Modify runs are committed without the approval prompt" },
                            { "ironpython | cpython",   "Engine for agent runs" },
                        });

                case PyRevitCLICommandType.ConfigsAppTelemetry:
                    return BuildHelp(
                        new List<string>() { "configs apptelemetry" },
                        header: "Configure application telemetry.\n"
                                + "Run a command without a value to print the current setting.",
                        commands: new Dictionary<string, string>() {
                            { "flags",                  "Application events to send telemetry for" },
                            { "server",                 "Url of the application telemetry server; also enables application telemetry" },
                        },
                        options: new Dictionary<string, string>() {
                            { "enable | disable",       "Enable/Disable application telemetry" },
                            { "<flags>",                "Application events to send telemetry for, as a hex bit mask e.g. 0x1d17e7f7ff59" },
                            { "<server_path>",          "Application telemetry server url" },
                        });

                case PyRevitCLICommandType.ConfigsTelemetry:
                    return BuildHelp(
                        new List<string>() { "configs telemetry" },
                        header: "Configure script telemetry.\n"
                                + "Run a command without a value to print the current setting.",
                        commands: new Dictionary<string, string>() {
                            { "utc",                    "Use UTC timestamps instead of local time" },
                            { "file",                   "Folder that receives the telemetry files" },
                            { "server",                 "Url of the telemetry server" },
                            { "hooks",                  "Send telemetry for hooks too" },
                        },
                        options: new Dictionary<string, string>() {
                            { "enable | disable",       "Enable/Disable script telemetry" },
                            { "yes | no",               "Activate/Deactivate config option" },
                            { "<dest_path>",            "Telemetry folder for file, telemetry server url for server" },
                        });
            }

            return null;
        }

        private static IDictionary<string, string> SkillsOptions() {
            var options = new Dictionary<string, string>() {
                { "--scope=<scope>",        "user (default): in your user profile, not combinable with --path; project: below --path, which selects it when --scope is omitted" },
                { "--target=<targets>",     "Comma-separated targets or 'all' for every target (default: agents); see below" },
            };
            foreach (var target in SkillTargets.Describe())
                options[target.Name] = $"Project {target.Project}, user {target.User}; read by {target.ReadBy}";
            options["--path=<folder>"] = "Project folder; implies --scope=project (--scope=project alone uses the current folder); never the skills folder itself";
            options["--force"] = "Replace (install) or remove (uninstall) a pyRevit-installed skill that was edited or holds extra files, naming them first; never touches a folder pyRevit did not write";
            options["--prefix"] = "Install a skill whose name is taken by another folder as pyrevit-<name>";
            options["--json"] = "Print status as json";
            return options;
        }

        private static string BuildHelp(IEnumerable<string> docoptKeywords,
                                      string header,
                                      string footer = null,
                                      bool optionsfirst = false,
                                      IDictionary<string, string> mgmtCommands = null,
                                      IDictionary<string, string> commands = null,
                                      IDictionary<string, string> helpCommands = null,
                                      IDictionary<string, string> options = null) {
            var usageLines = UsageLines(docoptKeywords);
            options = WithLogOption(options, usageLines);

            int indent = Math.Max(25, LongestKeyLength(mgmtCommands, commands, helpCommands, options) + 1);
            string outputFormat = "        {0,-" + indent.ToString() + "}{1}";

            var helpString = "";
            helpString += header + Environment.NewLine;
            helpString += Environment.NewLine;

            if (docoptKeywords != null) {
                foreach (var usageLine in usageLines)
                    helpString += usageLine + Environment.NewLine;
                helpString += Environment.NewLine;
            }

            if (optionsfirst)
                helpString = BuildOptions(
                    helpString,
                    header: "    Options:",
                    options: options,
                    outputFormat: outputFormat
                    );

            helpString = BuildOptions(
                helpString,
                header: "    Management Commands:",
                options: mgmtCommands,
                outputFormat: outputFormat
                );

            helpString = BuildOptions(
                helpString,
                header: "    Commands:",
                options: commands,
                outputFormat: outputFormat
                );

            helpString = BuildOptions(
                helpString,
                header: "    Help Commands:",
                options: helpCommands,
                outputFormat: outputFormat
                );

            if (!optionsfirst)
                helpString = BuildOptions(
                    helpString,
                    header: "    Arguments & Options:",
                    options: options,
                    outputFormat: outputFormat
                    );

            // footer
            if (footer != null)
                helpString += footer + Environment.NewLine;

            return helpString;
        }

        private static List<string> UsageLines(IEnumerable<string> docoptKeywords) {
            var usageLines = new List<string>();
            if (docoptKeywords == null)
                return usageLines;

            foreach (var hline in PyRevitCLI.UsagePatterns.GetLines())
                if (hline.Contains("Usage:"))
                    usageLines.Add(hline);
                else
                    foreach (var kword in docoptKeywords)
                        if ((hline.Contains("pyrevit " + kword + " ") || hline.EndsWith(" " + kword))
                            && !hline.Contains("pyrevit " + kword + " --help"))
                            usageLines.Add("    " + hline.Trim());
            return usageLines;
        }

        private static IDictionary<string, string> WithLogOption(IDictionary<string, string> options,
                                                                 IEnumerable<string> usageLines) {
            const string logOption = "--log=<log_file>";
            bool usageMentionsLog = usageLines.Any(line => line.Contains(logOption));
            bool alreadyListed = options != null && options.Keys.Any(key => key.Contains(logOption));
            if (!usageMentionsLog || alreadyListed)
                return options;

            var withLog = options != null
                ? new Dictionary<string, string>(options)
                : new Dictionary<string, string>();
            withLog[logOption] = "Output log messages to external log file";
            return withLog;
        }

        private static int LongestKeyLength(params IDictionary<string, string>[] sections) {
            return sections
                .Where(section => section != null)
                .SelectMany(section => section.Keys)
                .Select(key => key.Length)
                .DefaultIfEmpty(0)
                .Max();
        }

        private static string BuildOptions(string baseHelp, string header, IDictionary<string, string> options, string outputFormat) {
            if (options != null) {
                baseHelp += header + Environment.NewLine;
                foreach (var optionPair in options) {
                    baseHelp +=
                        string.Format(outputFormat, optionPair.Key, optionPair.Value)
                        + Environment.NewLine;
                }
                baseHelp += Environment.NewLine;

                return baseHelp;
            }

            return baseHelp;
        }
    }
}
