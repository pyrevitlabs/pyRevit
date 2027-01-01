using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using pyRevitLabs.Common;
using pyRevitLabs.Json;
using pyRevitLabs.Json.Linq;
using PyRevitLabs.PyRevit.Runtime.Agent;
using pyRevitLabs.PyRevit;

using Console = Colorful.Console;

namespace pyRevitCLI {
    internal enum McpClientKind {
        Claude,
        Codex,
        Cursor,
        VSCode,
        OpenCode,
        Copilot,
    }

    /// <summary>
    /// <c>pyrevit agent</c>, <c>pyrevit configs agent</c> and <c>pyrevit mcp install|uninstall</c>.
    /// </summary>
    internal static class PyRevitCLIAgentCmds {
        public const string McpServerName = "pyrevit";

        public static void PrintStatus(bool json) {
            var instances = PyRevitAgentClient.GetInstances();
            if (json) {
                foreach (var instance in instances)
                    TryRefreshIdentity(instance);
                Console.WriteLine(new JArray(instances.Select(instance => instance.ToJson())).ToString(Formatting.Indented));
                return;
            }

            Console.WriteLine(string.Format("CLI config: agent host {0} (policy: {1}, default engine: {2}, user skills: {3}{4}); a running session can differ, see 'pyrevit agent context'",
                PyRevitConfigs.GetAgentEnabled() ? "enabled" : "disabled",
                PyRevitConfigs.GetAgentPolicy(),
                PyRevitConfigs.GetAgentEngine(),
                PyRevitConfigs.GetAgentUserSkillsEnabled() ? "enabled" : "disabled",
                PyRevitConfigs.GetAgentReckless() ? ", reckless runs: on" : string.Empty));

            var managed = LockableKeys.Where(PyRevitConfigs.IsAgentKeyManaged).ToList();
            if (managed.Count > 0)
                Console.WriteLine("Set by your administrator: " + string.Join(", ", managed));

            if (instances.Count == 0) {
                Console.WriteLine("No running Revit with the agent host.");
                return;
            }

            foreach (var instance in instances)
                Console.WriteLine(StatusLine(instance));
        }

        internal static void TryRefreshIdentity(AgentInstance instance) {
            try {
                instance.Refresh(PyRevitAgentClient.Ping(instance, identity: true));
            }
            catch (AgentClientException) {
            }
        }

        internal static string StatusLine(AgentInstance instance) {
            string state;
            try {
                var ping = PyRevitAgentClient.Ping(instance, identity: true);
                instance.Refresh(ping);
                state = ping?.Value<bool?>("disabled_by_admin") == true
                    ? "responding, but disabled by your administrator"
                    : "responding";
            }
            catch (AgentClientException ex) when (ex.Code == "revit_busy" && PyRevitAgentClient.PipeExists(instance.Pipe)) {
                state = "busy";
            }
            catch (AgentClientException ex) {
                state = "not responding (" + ex.Code + ")";
            }
            var session = instance.Clone == null
                ? string.Empty
                : " on " + instance.Clone + (instance.Engine == null ? string.Empty : " " + instance.Engine);
            var binaries = instance.BinCommit == null
                ? string.Empty
                : ", binaries " + instance.BinCommit + (instance.BinStale ? " (stale)" : string.Empty);
            return string.Format("Revit {0} (build {1}) pid {2}{3}: {4}{5}",
                instance.RevitVersion, instance.RevitBuild, instance.ProcessId, session, state, binaries);
        }

        public static void PrintContext(string revitSelector) {
            var instance = PyRevitAgentClient.Resolve(revitSelector);
            Console.WriteLine(PyRevitAgentClient.Call(instance, "get_context").ToString(Formatting.Indented));
        }

        /// <summary>
        /// <c>pyrevit agent capture</c>: asks the host for a PNG of a view and prints the host's answer
        /// without the image data.
        /// </summary>
        /// <param name="view">View name, sheet number, view id, <c>active</c> or <c>3d</c>; null captures the active view.</param>
        /// <param name="viewType">
        /// A Revit <c>ViewType</c> name such as <c>FloorPlan</c> that keeps only views of that type when a name is shared;
        /// the host refuses it together with <c>active</c> or <c>3d</c>.
        /// </param>
        /// <param name="mode"><c>export</c>, <c>viewport</c> or <c>screen</c>; null leaves the choice to the host.</param>
        /// <param name="width">Image width in pixels; the host enforces its range.</param>
        /// <param name="outFile">
        /// Where to write the PNG. Without it, the printed <c>path</c> is the file the host saved under
        /// <c>%APPDATA%\pyRevit\agent\captures</c>.
        /// </param>
        /// <param name="document">
        /// Key of the document to capture in, from <c>agent context</c>; null captures in the active document. The host
        /// captures only in the active document and refuses any other with <c>wrong_document</c>.
        /// </param>
        /// <param name="title">What the capture is for, shown in Revit's agent panel.</param>
        /// <exception cref="PyRevitException">
        /// <paramref name="width"/> is not a whole number, <paramref name="outFile"/> is not a usable path, or the host's
        /// answer carries no image.
        /// </exception>
        /// <remarks>
        /// With <paramref name="outFile"/> the printed <c>path</c> is that file, not the host's copy.
        /// The host refuses the request without an agent session on the document.
        /// </remarks>
        public static void CaptureView(
            string view, string mode, string width, string outFile, string revitSelector, string viewType = null,
            string document = null, string title = null) {
            var parameters = new JObject();
            if (document != null)
                parameters["document"] = document;
            if (title != null)
                parameters["title"] = title;
            if (view != null)
                parameters["view"] = view;
            if (viewType != null)
                parameters["view_type"] = viewType;
            if (mode != null)
                parameters["mode"] = mode;
            if (width != null)
                parameters["width"] = ParseWholeNumber(width, "--width");
            var destination = outFile == null ? null : FullOutputPath(outFile);

            var instance = PyRevitAgentClient.Resolve(revitSelector);
            var result = CallCapture(instance, parameters) as JObject
                ?? throw new PyRevitException("The agent host answered the capture request without a result.");
            var image = result.Value<string>("image_base64")
                ?? throw new PyRevitException("The agent host answered the capture request without an image.");
            result.Remove("image_base64");

            if (destination != null) {
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                File.WriteAllBytes(destination, Convert.FromBase64String(image));
                result["path"] = destination;
            }
            Console.WriteLine(result.ToString(Formatting.Indented));
        }

        private static JToken CallCapture(AgentInstance instance, JObject parameters) {
            try {
                return PyRevitAgentClient.Call(instance, "capture", parameters);
            }
            catch (AgentClientException ex) when (ex.Details?["views"] is JArray views) {
                var candidates = views.OfType<JObject>().Select(view => string.Format("  {0}  {1}  {2}{3}",
                    view.Value<string>("id"),
                    view.Value<string>("type"),
                    view.Value<string>("name"),
                    string.IsNullOrEmpty(view.Value<string>("number")) ? string.Empty : " (sheet " + view.Value<string>("number") + ")"));
                throw new PyRevitException(ex.Message + Environment.NewLine + string.Join(Environment.NewLine, candidates));
            }
        }

        /// <summary>
        /// <c>pyrevit agent inspect</c>: prints the host's description of elements in a document.
        /// </summary>
        /// <param name="document">
        /// Key of the document the ids belong to, from <c>agent context</c>; null inspects in the active document.
        /// </param>
        /// <param name="title">What the inspection is for, shown in Revit's agent panel.</param>
        /// <exception cref="PyRevitException">An id is not a whole number.</exception>
        /// <remarks>The host refuses the request without an agent session on the document.</remarks>
        public static void InspectElements(
            IReadOnlyList<string> elementIds, bool includeParameters, string revitSelector, string document = null,
            string title = null) {
            var ids = new JArray(elementIds.Select(id => ParseWholeNumber(id, "element id")));
            var parameters = new JObject { ["ids"] = ids, ["parameters"] = includeParameters };
            if (document != null)
                parameters["document"] = document;
            if (title != null)
                parameters["title"] = title;
            var instance = PyRevitAgentClient.Resolve(revitSelector);
            Console.WriteLine(PyRevitAgentClient.Call(instance, "inspect_elements", parameters).ToString(Formatting.Indented));
        }

        /// <summary>
        /// <c>pyrevit agent new-project</c>: asks the host to create a project from a template, save it and open it.
        /// </summary>
        /// <param name="projectPath">The <c>.rvt</c> file to create; made absolute here. The host refuses an existing file.</param>
        /// <param name="template">The <c>.rte</c> template; null leaves the choice to the host.</param>
        /// <param name="title">What the project is for, shown in Revit's agent panel.</param>
        /// <exception cref="PyRevitException">A path is not usable.</exception>
        /// <remarks>The host applies the user's policy and may ask the user to approve.</remarks>
        public static void CreateProject(string projectPath, string template, string revitSelector, string title = null) {
            var parameters = new JObject { ["path"] = FullPath(projectPath, "<project_path>") };
            if (template != null)
                parameters["template"] = FullPath(template, "--template");
            if (title != null)
                parameters["title"] = title;
            var instance = PyRevitAgentClient.Resolve(revitSelector);
            Console.WriteLine(PyRevitAgentClient.Call(instance, "create_project", parameters).ToString(Formatting.Indented));
        }

        /// <summary>
        /// <c>pyrevit agent new-family</c>: asks the host to create a family from a template, save it and open it.
        /// </summary>
        /// <param name="familyPath">The <c>.rfa</c> file to create; made absolute here. The host refuses an existing file.</param>
        /// <param name="template">The <c>.rft</c> template; null leaves the choice to the host, which uses the Generic Model template.</param>
        /// <param name="title">What the family is for, shown in Revit's agent panel.</param>
        /// <exception cref="PyRevitException">A path is not usable.</exception>
        /// <remarks>The host applies the user's policy and may ask the user to approve.</remarks>
        public static void CreateFamily(string familyPath, string template, string revitSelector, string title = null) {
            var parameters = new JObject { ["path"] = FullPath(familyPath, "<family_path>") };
            if (template != null)
                parameters["template"] = FullPath(template, "<family_template>");
            if (title != null)
                parameters["title"] = title;
            var instance = PyRevitAgentClient.Resolve(revitSelector);
            Console.WriteLine(PyRevitAgentClient.Call(instance, "create_family", parameters).ToString(Formatting.Indented));
        }

        /// <summary>
        /// <c>pyrevit agent open</c>: asks the host to open an existing project or family and make it the active document.
        /// </summary>
        /// <param name="documentPath">The <c>.rvt</c> or <c>.rfa</c> file to open; made absolute here.</param>
        /// <param name="title">What the document is opened for, shown in Revit's agent panel.</param>
        /// <exception cref="PyRevitException">The path is not usable.</exception>
        /// <remarks>The host applies the user's policy and may ask the user to approve; it refuses workshared projects.</remarks>
        public static void OpenDocument(string documentPath, string revitSelector, string title = null) {
            var parameters = new JObject { ["path"] = FullPath(documentPath, "<document_path>") };
            if (title != null)
                parameters["title"] = title;
            var instance = PyRevitAgentClient.Resolve(revitSelector);
            Console.WriteLine(PyRevitAgentClient.Call(instance, "open_document", parameters).ToString(Formatting.Indented));
        }

        private static string FullPath(string path, string name) {
            try {
                return Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) {
                throw new PyRevitException(name + " is not a usable file path: " + path);
            }
        }

        /// <summary>
        /// <c>pyrevit agent lookup</c>: prints what the running Revit knows about a Revit API type or member.
        /// </summary>
        public static void LookupApi(string name, string revitSelector) {
            var instance = PyRevitAgentClient.Resolve(revitSelector);
            Console.WriteLine(PyRevitAgentClient.Call(instance, "lookup_api", new JObject { ["name"] = name }).ToString(Formatting.Indented));
        }

        private static long ParseWholeNumber(string text, string description) {
            if (long.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var number))
                return number;
            throw new PyRevitException($"{description} must be a whole number: {text}");
        }

        private static string FullOutputPath(string path) {
            try {
                return Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) {
                throw new PyRevitException("--out is not a usable file path: " + path);
            }
        }

        public static void RunScript(string scriptFile, string mode, string engine, string title, string inputsJson, string revitSelector, string timeoutSeconds = null, string workspace = null, string document = null) {
            if (!File.Exists(scriptFile))
                throw new PyRevitException("Script file not found: " + scriptFile);
            if (timeoutSeconds != null
                && (!double.TryParse(timeoutSeconds, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsedTimeout)
                    || double.IsNaN(parsedTimeout) || double.IsInfinity(parsedTimeout) || parsedTimeout <= 0))
                throw new PyRevitException("--timeout must be a positive number of seconds: " + timeoutSeconds);

            var parameters = new JObject {
                ["script"] = File.ReadAllText(scriptFile),
                ["mode"] = mode ?? "query",
                ["title"] = title ?? Path.GetFileName(scriptFile),
                ["inputs"] = string.IsNullOrWhiteSpace(inputsJson) ? new JObject() : JsonText.Parse(inputsJson),
            };
            if (engine != null)
                parameters["engine"] = engine;
            if (timeoutSeconds != null)
                parameters["timeout_s"] = double.Parse(timeoutSeconds, System.Globalization.CultureInfo.InvariantCulture);
            if (workspace != null)
                parameters["workspace"] = Path.GetFullPath(workspace);
            if (document != null)
                parameters["document"] = document;

            var instance = PyRevitAgentClient.Resolve(revitSelector);
            var response = PyRevitAgentClient.Call(instance, "run", parameters);
            if (response is JObject record) {
                PyRevitMcpRunResults.WithoutLocalOnlyFields(record);
                PyRevitMcpRunResults.LimitInline(record, PyRevitMcpRunResults.CliReadResult, PyRevitMcpRunResults.CliReadOutput);
                if (record.Value<string>("result_path") != null)
                    record["result_note"] = PyRevitMcpRunResults.CliReadSavedResult;
            }
            Console.WriteLine(response.ToString(Formatting.Indented));

            var status = response.Value<string>("status");
            if (status != "ok")
                Environment.ExitCode = 1;
        }

        /// <summary>
        /// <c>pyrevit agent session</c>: shows, requests, pauses or ends the agent session of a
        /// running Revit, and prints the session state the host returns.
        /// </summary>
        /// <remarks>
        /// There is deliberately no start or resume: only a click in Revit gives agents access, so
        /// an agent that runs this command can ask for a session but can't grant itself one.
        /// </remarks>
        public static void ControlSession(string action, string reason, string revitSelector) {
            var instance = PyRevitAgentClient.Resolve(revitSelector);
            JToken result;
            switch (action) {
                case "request":
                    var parameters = new JObject();
                    if (reason != null)
                        parameters["reason"] = reason;
                    result = PyRevitAgentClient.Call(instance, "request_session", parameters);
                    break;
                case "pause":
                    result = PyRevitAgentClient.Call(instance, "pause_session");
                    break;
                case "end":
                    result = PyRevitAgentClient.Call(instance, "end_session");
                    break;
                default:
                    result = PyRevitAgentClient.Call(instance, "session_status");
                    break;
            }
            Console.WriteLine(result.ToString(Formatting.Indented));
        }

        public static void PrintRuns(string limit) {
            var count = PyRevitCLIArguments.Limit(limit, defaultLimit: 20);
            var runDirs = PyRevitAgentClient.GetRecentRunDirs(count);
            if (runDirs.Count == 0) {
                Console.WriteLine("No agent runs recorded.");
                return;
            }

            foreach (var runDir in runDirs) {
                var response = TryReadJson(Path.Combine(runDir, "response.json"));
                var request = TryReadJson(Path.Combine(runDir, "request.json"));
                var name = Path.GetFileName(runDir);
                var runId = name.Substring(name.LastIndexOf('-') + 1);
                Console.WriteLine(string.Format("{0}  {1,-8} {2,-10} {3,-12} {4,-16} {5}",
                    runId,
                    request?.Value<string>("mode") ?? "?",
                    response?.Value<string>("status") ?? "no-result",
                    response?.Value<string>("decision") ?? string.Empty,
                    request?.Value<string>("client") ?? "-",
                    request?.Value<string>("title") ?? string.Empty));
            }
        }

        private static readonly (string Parameter, string Option)[] RecordOptions = {
            ("screenshot_interval_s", "--screenshot-interval"),
            ("max_screenshots", "--max-screenshots"),
            ("max_events", "--max-events"),
            ("max_duration_s", "--max-duration"),
        };

        /// <summary>
        /// <c>pyrevit agent record</c>: asks for, stops or reports a recording in the running Revit.
        /// </summary>
        /// <param name="reason">Why a recording is wanted, shown to the user in Revit with the request to start it.</param>
        /// <exception cref="PyRevitException">
        /// The action is unknown, or a start option is not a number or is outside the range the host accepts;
        /// the message names the command line option, not the host's parameter.
        /// </exception>
        /// <remarks>
        /// A start only records at once while <c>[agent] recording_start</c> is <c>auto</c>. Otherwise the host
        /// leaves a request for the user to take in the agent panel, and the printed status says so: only a
        /// click in Revit lets an agent see what the user does there.
        /// </remarks>
        public static void Record(
            string action, bool screenshots, string screenshotInterval, string maxScreenshots, string maxEvents, string maxDuration,
            string revitSelector, string reason = null) {
            var normalizedAction = (action ?? string.Empty).ToLowerInvariant();
            if (normalizedAction != "start" && normalizedAction != "stop" && normalizedAction != "status")
                throw new PyRevitException("The record action must be start, stop or status: " + action);
            JObject parameters = null;
            if (normalizedAction == "start") {
                parameters = new JObject { ["screenshots"] = screenshots };
                AddNumber(parameters, "screenshot_interval_s", screenshotInterval);
                AddNumber(parameters, "max_screenshots", maxScreenshots);
                AddNumber(parameters, "max_events", maxEvents);
                AddNumber(parameters, "max_duration_s", maxDuration);
                if (reason != null)
                    parameters["reason"] = reason;
            }
            var instance = PyRevitAgentClient.Resolve(revitSelector);
            switch (normalizedAction) {
                case "start":
                    Console.WriteLine(StartRecording(instance, parameters).ToString(Formatting.Indented));
                    break;
                case "stop":
                    Console.WriteLine(PyRevitAgentClient.Call(instance, "recording_stop").ToString(Formatting.Indented));
                    break;
                case "status":
                    Console.WriteLine(PyRevitAgentClient.Call(instance, "recording_status").ToString(Formatting.Indented));
                    break;
            }
        }

        private static JToken StartRecording(AgentInstance instance, JObject parameters) {
            try {
                return PyRevitAgentClient.Call(instance, "recording_start", parameters);
            }
            catch (AgentClientException ex) when (ex.Code == "invalid_params") {
                throw new PyRevitException(RecordOptions.Aggregate(ex.Message, (message, name) => message.Replace($"'{name.Parameter}'", name.Option)));
            }
        }

        private static void AddNumber(JObject parameters, string name, string value) {
            if (value == null)
                return;
            if (!double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number)
                || double.IsNaN(number) || double.IsInfinity(number))
                throw new PyRevitException($"{RecordOptions.First(option => option.Parameter == name).Option} must be a number: {value}");
            parameters[name] = number;
        }

        public static void PrintRecordings(string limit) {
            var count = 20;
            if (limit != null && (!int.TryParse(limit, out count) || count < 1))
                throw new PyRevitException("--limit must be a positive whole number: " + limit);
            var recordings = AgentRecordingReader.List(PyRevitAgentClient.RecordingsDir, count);
            if (recordings.Count == 0) {
                Console.WriteLine("No recordings.");
                return;
            }
            foreach (var recording in recordings)
                Console.WriteLine(string.Format("{0}  {1,-12} {2,6} events  {3}",
                    recording.Value<string>("id"),
                    recording.Value<string>("status"),
                    recording.Value<int?>("event_count") ?? 0,
                    recording.Value<string>("directory")));
        }

        private static string NoRunMessage(string runId) {
            if (!(runId ?? string.Empty).Trim().StartsWith("req-"))
                return "No recorded agent run with id " + runId;
            return "No run is recorded for request " + runId + ". The host records a request when it starts it "
                + "or refuses it, so a request that is still waiting in Revit, or never arrived, has no record yet.";
        }

        /// <summary>
        /// <c>pyrevit agent show</c>: prints a run's request, script and response, and
        /// <c>result.json</c> when the host saved the result there.
        /// </summary>
        /// <remarks>
        /// Agents use this to recover a cancelled call, so the run records are printed without
        /// <see cref="PyRevitMcpRunResults.LocalOnlyFields"/>; the run folder keeps them.
        /// <c>result.json</c> is the script's own data and is printed as it is.
        /// </remarks>
        public static void ShowRun(string runId) {
            var runDir = PyRevitAgentClient.FindRunDir(runId)
                ?? throw new PyRevitException(NoRunMessage(runId));
            Console.WriteLine("Run folder: " + runDir);
            foreach (var file in new[] { "request.json", "script.py", "response.json" }) {
                var path = Path.Combine(runDir, file);
                if (!File.Exists(path))
                    continue;
                Console.WriteLine();
                Console.WriteLine("--- " + file);
                Console.WriteLine(ShownRecord(path));
            }
            var resultPath = Path.Combine(runDir, "result.json");
            if (File.Exists(resultPath)) {
                Console.WriteLine();
                Console.WriteLine("--- result.json");
                Console.WriteLine(File.ReadAllText(resultPath));
            }
        }

        /// <summary>
        /// <c>pyrevit agent log</c>: prints the runtime log of a running Revit, or its last
        /// <paramref name="tail"/> lines.
        /// </summary>
        /// <remarks>
        /// Reads the file the instance registration names, so it needs no agent session and answers
        /// while Revit is busy.
        /// </remarks>
        /// <exception cref="PyRevitException">
        /// <paramref name="tail"/> is not a positive whole number, the session's build does not report
        /// a log, or it has written none because file logging is off.
        /// </exception>
        public static void PrintLog(string tail, string revitSelector) {
            var count = 0;
            if (tail != null && (!int.TryParse(tail, out count) || count < 1))
                throw new PyRevitException("--tail must be a positive whole number: " + tail);
            var instance = PyRevitAgentClient.Resolve(revitSelector);
            if (instance.LogFile == null)
                throw new PyRevitException($"Revit {instance.Describe()} does not report its runtime log; its pyRevit build is older than this CLI.");
            if (!File.Exists(instance.LogFile))
                throw new PyRevitException(
                    $"Revit {instance.Describe()} has no runtime log, because file logging is off. Start the session with "
                    + "'pyrevit launch ... --isolated --filelogging', or run 'pyrevit configs filelogging enable' and restart Revit.");

            Console.WriteLine("Log file: " + instance.LogFile);
            var lines = ReadSharedLines(instance.LogFile);
            foreach (var line in tail == null ? lines : lines.TakeLast(count))
                Console.WriteLine(line);
        }

        private static IEnumerable<string> ReadSharedLines(string path) {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream)) {
                string line;
                while ((line = reader.ReadLine()) != null)
                    yield return line;
            }
        }

        private static string ShownRecord(string path) {
            var text = File.ReadAllText(path);
            if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                return text;
            try {
                if (JsonText.Parse(text) is JObject record)
                    return PyRevitMcpRunResults.WithoutLocalOnlyFields(record).ToString(Formatting.Indented);
            }
            catch (JsonException) {
            }
            return text;
        }

        private static readonly string[] LockableKeys = {
            PyRevitConsts.ConfigsAgentEnabledKey,
            PyRevitConsts.ConfigsAgentPolicyKey,
            PyRevitConsts.ConfigsAgentEngineKey,
            PyRevitConsts.ConfigsAgentUserSkillsEnabledKey,
            PyRevitConsts.ConfigsAgentRecklessKey,
            PyRevitConsts.ConfigsAgentSessionStartKey,
            PyRevitConsts.ConfigsAgentRecordingStartKey,
        };

        /// <summary>
        /// The agent setting and value named on a <c>pyrevit configs agent lock</c> or
        /// <c>unlock</c> command line. Either is null when the command names none.
        /// </summary>
        public static (string Key, string Value) ResolveLockArguments(IDictionary<string, DocoptNet.ValueObject> arguments) {
            var key =
                arguments["enabled"].IsTrue ? PyRevitConsts.ConfigsAgentEnabledKey
                : arguments["policy"].IsTrue ? PyRevitConsts.ConfigsAgentPolicyKey
                : arguments["engine"].IsTrue ? PyRevitConsts.ConfigsAgentEngineKey
                : arguments["skills"].IsTrue ? PyRevitConsts.ConfigsAgentUserSkillsEnabledKey
                : arguments["reckless"].IsTrue ? PyRevitConsts.ConfigsAgentRecklessKey
                : arguments["sessionstart"].IsTrue ? PyRevitConsts.ConfigsAgentSessionStartKey
                : arguments["recordingstart"].IsTrue ? PyRevitConsts.ConfigsAgentRecordingStartKey
                : null;
            var value =
                arguments["true"].IsTrue ? "true"
                : arguments["false"].IsTrue ? "false"
                : arguments["readonly"].IsTrue ? PyRevitConsts.ConfigsAgentPolicyReadOnly
                : arguments["ask"].IsTrue ? PyRevitConsts.ConfigsAgentPolicyAsk
                : arguments["auto"].IsTrue ? PyRevitConsts.ConfigsAgentPolicyAuto
                : arguments["user"].IsTrue ? PyRevitConsts.ConfigsAgentSessionStartUser
                : arguments["ironpython"].IsTrue ? PyRevitConsts.ConfigsAgentEngineIronPython
                : arguments["cpython"].IsTrue ? PyRevitConsts.ConfigsAgentEngineCPython
                : null;
            return (key, value);
        }

        private static string ManagedNote(string key) {
            if (!PyRevitConfigs.IsAgentKeyManaged(key))
                return string.Empty;
            return key == PyRevitConsts.ConfigsAgentPolicyKey
                ? " (administrator ceiling: " + PyRevitConfigs.GetAgentPolicyCeiling() + ")"
                : " (set by your administrator)";
        }

        public static void ConfigureEnabled(bool? enable) {
            if (enable.HasValue) {
                PyRevitConfigs.SetAgentEnabled(enable.Value);
                Console.WriteLine(enable.Value
                    ? "Agent host enabled. A running host resumes on its next request; otherwise reload pyRevit or restart Revit to start it."
                    : "Agent host disabled. Running Revit sessions refuse agent requests from now on.");
            }
            else
                Console.WriteLine("Agent host is {0}{1}",
                    PyRevitConfigs.GetAgentEnabled() ? "Enabled" : "Disabled",
                    ManagedNote(PyRevitConsts.ConfigsAgentEnabledKey));
        }

        public static void ConfigurePolicy(string policy) {
            if (policy != null) {
                PyRevitConfigs.SetAgentPolicy(policy);
                if (policy == PyRevitConsts.ConfigsAgentPolicyAuto)
                    Console.WriteLine("Warning: auto commits model changes without the per-run approval prompt. Revit asks you once to confirm it, on the first modify run after each launch.");
            }
            else
                Console.WriteLine("Agent policy: " + PyRevitConfigs.GetAgentPolicy()
                    + ManagedNote(PyRevitConsts.ConfigsAgentPolicyKey));
        }

        public static void ConfigureEngine(string engine) {
            if (engine != null)
                PyRevitConfigs.SetAgentEngine(engine);
            else
                Console.WriteLine("Agent default engine: " + PyRevitConfigs.GetAgentEngine()
                    + ManagedNote(PyRevitConsts.ConfigsAgentEngineKey));
        }

        public static void ConfigureUserSkills(bool? enable) {
            if (enable.HasValue) {
                PyRevitConfigs.SetAgentUserSkillsEnabled(enable.Value);
                Console.WriteLine("Agent user skills {0}.", enable.Value ? "enabled" : "disabled");
            }
            else
                Console.WriteLine("Agent user skills are {0}{1}",
                    PyRevitConfigs.GetAgentUserSkillsEnabled() ? "Enabled" : "Disabled",
                    ManagedNote(PyRevitConsts.ConfigsAgentUserSkillsEnabledKey));
        }

        /// <summary>
        /// <c>pyrevit configs agent lock</c>: lists the pinned settings, or pins one for every user
        /// and then lists the pins in force, which shows the administrator what the merge of every
        /// machine config file decided.
        /// </summary>
        /// <param name="key">The setting to pin, or null to list the current pins.</param>
        /// <exception cref="PyRevitException">
        /// A value is missing or invalid, or the process is not elevated.
        /// </exception>
        public static void ConfigureLock(string key, string value) {
            if (key == null) {
                PrintLocks();
                return;
            }

            if (value == null)
                throw new PyRevitException($"Give the value to lock \"{key}\" to.");

            RequireElevation();
            PyRevitConfigs.LockAgentKey(key, value, restrictAccess: true);
            Console.WriteLine(LockedMessage(key, value));
            PrintLocksInForce();
        }

        private static void PrintLocksInForce() {
            Console.WriteLine();
            Console.WriteLine("Agent locks in force now:");
            PrintLocks();
        }

        /// <summary>
        /// What <c>lock</c> reports once <paramref name="key"/> is pinned to <paramref name="value"/>.
        /// </summary>
        /// <remarks>
        /// A start mode pinned to <c>auto</c> is the one pin a running Revit doesn't pick up on the
        /// next request: it applies on the next pyRevit load, after the user confirms it.
        /// </remarks>
        public static string LockedMessage(string key, string value) {
            var startKey = key == PyRevitConsts.ConfigsAgentSessionStartKey
                || key == PyRevitConsts.ConfigsAgentRecordingStartKey;
            if (startKey && string.Equals(value, PyRevitConsts.ConfigsAgentSessionStartAuto, StringComparison.OrdinalIgnoreCase))
                return $"Locked agent setting \"{key}\" for all users. Running Revit sessions apply it on the next pyRevit reload, once the user confirms it in Revit.";
            return $"Locked agent setting \"{key}\" for all users. Running Revit sessions pick it up on the next agent request.";
        }

        /// <summary>
        /// <c>pyrevit configs agent unlock</c>: removes the pin on one setting, or on all of them,
        /// then lists the pins still in force.
        /// </summary>
        /// <exception cref="PyRevitException">The process is not elevated.</exception>
        public static void ConfigureUnlock(string key, bool all) {
            RequireElevation();
            if (all)
                PyRevitConfigs.UnlockAllAgentKeys();
            else
                PyRevitConfigs.UnlockAgentKey(key);
            Console.WriteLine(all ? "Unlocked every agent setting." : $"Unlocked agent setting \"{key}\".");
            PrintLocksInForce();
        }

        private static void PrintLocks() {
            var pinned = false;
            foreach (var key in LockableKeys) {
                if (PyRevitConfigs.GetAgentPin(key) == null)
                    continue;
                pinned = true;
                Console.WriteLine("{0} = {1}{2}", key, PyRevitConfigs.GetAgentPin(key),
                    key == PyRevitConsts.ConfigsAgentPolicyKey ? " (ceiling)" : string.Empty);
            }
            if (pinned)
                WarnAboutFolderPermissions();
            else
                Console.WriteLine("No agent settings are locked.");
        }

        private static void WarnAboutFolderPermissions() {
            var risk = PyRevitConfigs.GetAdminConfigFolderRisk();
            if (risk != null)
                Console.WriteLine("Warning: " + risk);
        }

        private static void RequireElevation() {
            if (!PyRevitInstallScope.IsElevatedProcess())
                throw new PyRevitException(
                    "Locking agent settings changes the machine-wide config and needs an elevated "
                    + "(administrator) command prompt.");
        }

        /// <summary>
        /// <c>pyrevit configs agent sessionstart</c>: sets how agent sessions start, or prints it
        /// when <paramref name="start"/> is null.
        /// </summary>
        public static void ConfigureSessionStart(string start) {
            if (start != null) {
                PyRevitConfigs.SetAgentSessionStart(start);
                Console.WriteLine(start == PyRevitConsts.ConfigsAgentSessionStartAuto
                    ? "Agent sessions start automatically, on every open document. Reload pyRevit or restart Revit to apply; Revit then asks you to confirm."
                    : "Agent sessions start when you start one in the agent panel. Reload pyRevit or restart Revit to apply; that ends a session that started automatically.");
            }
            else
                Console.WriteLine("Agent sessions start: " + PyRevitConfigs.GetAgentSessionStart()
                    + ManagedNote(PyRevitConsts.ConfigsAgentSessionStartKey));
        }

        /// <summary>
        /// <c>pyrevit configs agent recordingstart</c>: sets how recordings start, or prints it
        /// when <paramref name="start"/> is null.
        /// </summary>
        public static void ConfigureRecordingStart(string start) {
            if (start != null) {
                PyRevitConfigs.SetAgentRecordingStart(start);
                Console.WriteLine(start == PyRevitConsts.ConfigsAgentRecordingStartAuto
                    ? "Recordings start when the CLI or an agent asks, without a click in Revit. Reload pyRevit or restart Revit to apply; Revit then asks you to confirm."
                    : "Recordings start when you start one in the agent panel. Reload pyRevit or restart Revit to apply.");
            }
            else
                Console.WriteLine("Recordings start: " + PyRevitConfigs.GetAgentRecordingStart()
                    + ManagedNote(PyRevitConsts.ConfigsAgentRecordingStartKey));
        }

        /// <summary>
        /// <c>pyrevit configs agent reckless</c>: sets reckless runs, or prints the setting when
        /// <paramref name="enable"/> is null.
        /// </summary>
        public static void ConfigureReckless(bool? enable) {
            if (enable.HasValue) {
                PyRevitConfigs.SetAgentReckless(enable.Value);
                Console.WriteLine(enable.Value
                    ? "Reckless agent runs enabled: scripts run without the timeout and per-line transaction checks. Revit asks you to confirm before the next run, after each launch."
                    : "Reckless agent runs disabled. Applies to the next run.");
            }
            else
                Console.WriteLine("Reckless agent runs are {0}{1}",
                    PyRevitConfigs.GetAgentReckless() ? "Enabled" : "Disabled",
                    ManagedNote(PyRevitConsts.ConfigsAgentRecklessKey));
        }

        /// <summary>
        /// <c>pyrevit agent skills install</c>: copies the shipped skills into the skill folders of the
        /// chosen targets and prints what was installed, refreshed or skipped.
        /// </summary>
        /// <remarks>
        /// Writes below the project folder (<paramref name="path"/> or the current folder) or the user
        /// profile, never anywhere else; see <see cref="PyRevitAgentSkillInstaller"/>.
        /// </remarks>
        /// <exception cref="PyRevitException">An argument is invalid, or a skill could not be installed.</exception>
        public static void InstallSkills(string scope, string targets, string path, bool force, bool prefix) {
            var context = SkillsContext(scope, targets, path);
            var report = PyRevitAgentSkillInstaller.Install(context, new SkillOptions { Force = force, Prefix = prefix });
            report.Warnings.AddRange(PyRevitAgentSkillInstaller.UserSkillWarnings(UserSkillsToCheck()));
            PrintSkillsReport(report);
            ThrowOnFailures(report);
            foreach (var line in SkillsAdvice(context, report))
                PrintSkillLine(line);
            PrintClaudeConfigDirNote(context);
        }

        /// <summary>
        /// The warning for a user-scope <c>claude</c> target while <c>CLAUDE_CONFIG_DIR</c> is set: the
        /// target writes to <c>~/.claude/skills</c>, and Claude Code's docs say that variable replaces
        /// <c>~/.claude</c>. Null otherwise.
        /// </summary>
        internal static string ClaudeConfigDirNote(SkillContext context) {
            return context.Scope == SkillScope.User && context.Includes("claude") && ClaudeMcpClient.ConfigDirIsSet
                ? "CLAUDE_CONFIG_DIR is set, so Claude Code may not read ~/.claude/skills, where the claude target writes."
                : null;
        }

        private static void PrintClaudeConfigDirNote(SkillContext context) {
            var note = ClaudeConfigDirNote(context);
            if (note != null)
                PrintSkillLine(note);
        }

        /// <summary>
        /// The follow-up hints after an install: Claude Code and, for a user-scope agents install, the Antigravity CLI read other folders, and the Antigravity CLI needs a reload.
        /// Empty when nothing was installed or updated.
        /// </summary>
        internal static List<string> SkillsAdvice(SkillContext context, SkillsReport report) {
            var advice = new List<string>();
            if (!report.Actions.Any(action => action.State == SkillState.Installed || action.State == SkillState.Updated))
                return advice;
            if (!context.Includes("claude"))
                advice.Add("Claude Code reads .claude/skills (add --target=claude).");
            if (context.Scope == SkillScope.User && context.Includes("agents") && !context.Includes("antigravity"))
                advice.Add("The Antigravity CLI reads ~/.gemini/config/skills (add --target=antigravity).");
            if (context.Includes("antigravity") || (context.Scope == SkillScope.Project && context.Includes("agents")))
                advice.Add("The Antigravity CLI needs '/skills reload' after an install.");
            return advice;
        }

        /// <summary>
        /// The install command that refreshes exactly what a status run inspected.
        /// </summary>
        internal static string RefreshCommand(string scope, string targets, string path) {
            var canonicalTargets = string.Join(",", SkillTargets.ParseTargets(targets));
            return $"pyrevit agent skills install --scope={QuoteForShell(scope.Trim().ToLowerInvariant())} --target={QuoteForShell(canonicalTargets)}"
                + (path == null ? string.Empty : $" --path={QuoteForShell(path)}");
        }

        /// <summary>
        /// Quotes a command line value the way Windows argument parsing reads it back: backslashes before a quote
        /// (embedded or closing) are doubled and embedded quotes are escaped.
        /// </summary>
        private static string QuoteForShell(string value) {
            if (!value.Any(character => char.IsWhiteSpace(character) || "\"'&|<>^%()$;`!".IndexOf(character) >= 0))
                return value;
            var quoted = new System.Text.StringBuilder("\"");
            var backslashes = 0;
            foreach (var character in value) {
                if (character == '\\') {
                    backslashes++;
                    continue;
                }
                quoted.Append('\\', character == '"' ? backslashes * 2 + 1 : backslashes);
                quoted.Append(character);
                backslashes = 0;
            }
            return quoted.Append('\\', backslashes * 2).Append('"').ToString();
        }

        /// <summary>
        /// The punctuation, besides letters, digits and the ASCII space, that is inert inside double quotes in
        /// cmd.exe, PowerShell and POSIX shells. Quotes of any kind, substitution, variable and history characters,
        /// dashes and other whitespace are deliberately absent.
        /// </summary>
        private const string InertPunctuation = " _.,:\\/()&;+-=@#";

        private static bool IsPasteSafe(string value) {
            return value.All(character => char.IsLetterOrDigit(character) || InertPunctuation.IndexOf(character) >= 0);
        }

        /// <summary>
        /// The warning printed when installed skills are stale. It carries the exact refresh command only when no
        /// argument of it changes under console sanitizing and every value is made only of letters, digits and
        /// <see cref="InertPunctuation"/>; otherwise it asks the user to repeat the original options, because a
        /// sanitized path would select a different folder and an interpreted one could run something.
        /// </summary>
        internal static string StaleWarning(string scope, string targets, string path) {
            var prefix = "Warning: some installed skills are stale. ";
            var command = RefreshCommand(scope, targets, path);
            var values = new[] { scope.Trim(), string.Join(",", SkillTargets.ParseTargets(targets)), path ?? string.Empty };
            if (SkillFiles.Printable(command) == command && values.All(IsPasteSafe))
                return $"{prefix}Run '{command}' to refresh them.";
            var safeScope = SkillFiles.Printable(scope.Trim().ToLowerInvariant());
            var safeTargets = SkillFiles.Printable(string.Join(",", SkillTargets.ParseTargets(targets)));
            return $"{prefix}Repeat your original 'pyrevit agent skills install' options (scope {safeScope}, target {safeTargets}) to refresh them; the --path contains characters that cannot be shown or that a shell would interpret.";
        }

        private static void PrintSkillLine(string line) {
            Console.WriteLine(SkillFiles.Printable(line));
        }

        /// <summary>
        /// The <c>status --json</c> text; every string is stripped of control and bidi characters like the text output.
        /// </summary>
        internal static string SkillsJson(SkillsReport report) {
            return new JObject {
                ["skills"] = new JArray(report.Actions.Select(action => new JObject {
                    ["target"] = SkillFiles.Printable(action.Target),
                    ["skill"] = SkillFiles.Printable(action.Skill),
                    ["state"] = action.State.Label(),
                    ["folder"] = SkillFiles.Printable(action.Folder),
                })),
                ["warnings"] = new JArray(report.Warnings.Select(SkillFiles.Printable)),
            }.ToString(Formatting.Indented);
        }

        /// <summary>
        /// <c>pyrevit agent skills status</c>: prints whether each shipped skill is current, stale, edited,
        /// missing or blocked by a folder pyRevit did not write. A stale copy is a warning, not an error.
        /// </summary>
        public static void PrintSkillsStatus(string scope, string targets, string path, bool json) {
            var context = SkillsContext(scope, targets, path);
            var report = PyRevitAgentSkillInstaller.Status(context);
            report.Warnings.AddRange(PyRevitAgentSkillInstaller.UserSkillWarnings(UserSkillsToCheck()));
            if (json) {
                Console.WriteLine(SkillsJson(report));
                return;
            }
            PrintSkillsReport(report);
            if (report.Actions.Any(action => action.State == SkillState.Stale))
                PrintSkillLine(StaleWarning(scope, targets, path));
            var pointer = StatusPointer(scope, report);
            if (pointer != null)
                PrintSkillLine(pointer);
            PrintClaudeConfigDirNote(context);
        }

        /// <summary>
        /// Which <c>agent skills</c> verb to run: <c>install</c>, <c>status</c> or <c>uninstall</c>, or <c>help</c> when help
        /// was asked for (even next to a verb) or no verb was given. Help must win, because <c>install -h</c> must write nothing.
        /// </summary>
        internal static string SkillsVerb(bool helpMode, bool install, bool status, bool uninstall) =>
            helpMode ? "help" : install ? "install" : status ? "status" : uninstall ? "uninstall" : "help";

        /// <summary>
        /// The closing line of <c>status</c>: the project-scope pointer when a user-scope run found every skill missing, else null.
        /// </summary>
        internal static string StatusPointer(string scope, SkillsReport report) {
            return report.Actions.All(action => action.State == SkillState.Missing) ? ProjectScopePointer(scope, "installed") : null;
        }

        /// <summary>
        /// A one-line pointer to <c>--scope=project</c> for a user-scope run that found nothing, or null for any other scope.
        /// </summary>
        internal static string ProjectScopePointer(string scope, string what) {
            return string.Equals(scope, "user", StringComparison.OrdinalIgnoreCase) ? $"No pyRevit skills {what} in the user profile; use --scope=project for a project folder." : null;
        }

        /// <summary>
        /// <c>pyrevit agent skills uninstall</c>: removes the pyRevit-owned skill folders of the chosen targets.
        /// An edited copy is kept unless <paramref name="force"/>.
        /// </summary>
        public static void UninstallSkills(string scope, string targets, string path, bool force) {
            var context = SkillContext.CreateForUninstall(targets, scope, path, Environment.CurrentDirectory, UserProfile(), PyRevitAgentSkills.ShippedSkillsDir, CopilotMcpClient.CopilotHomeOverride());
            var report = PyRevitAgentSkillInstaller.Uninstall(context, force);
            PrintSkillsReport(report);
            ThrowOnFailures(report);
            var summary = UninstallSummary(scope, report);
            if (summary != null)
                PrintSkillLine(summary);
            PrintClaudeConfigDirNote(context);
        }

        /// <summary>
        /// The closing line of <c>uninstall</c>: null when something was removed, the project-scope pointer when a
        /// user-scope run found no copy at all, else the plain "nothing removed" line (copies that were found but kept
        /// already have their own warning).
        /// </summary>
        internal static string UninstallSummary(string scope, SkillsReport report) {
            if (report.Actions.Any(action => action.State == SkillState.Removed))
                return null;
            return (report.Actions.Count == 0 ? ProjectScopePointer(scope, "removed") : null) ?? "No pyRevit skills removed.";
        }

        private static void PrintSkillsReport(SkillsReport report) {
            foreach (var action in report.Actions)
                PrintSkillLine($"{action.State.Label(),-9} {action.Skill} ({action.Target}: {action.Folder})");
            foreach (var warning in report.Warnings)
                PrintSkillLine("Warning: " + warning);
        }

        private static void ThrowOnFailures(SkillsReport report) {
            var failed = report.Actions.Count(action => action.State == SkillState.Failed);
            if (failed > 0)
                throw new PyRevitException($"{failed} skill(s) failed, see the warnings above.");
        }

        private static SkillContext SkillsContext(string scope, string targets, string path) {
            return SkillContext.Create(targets, scope, path, Environment.CurrentDirectory, UserProfile(), PyRevitAgentSkills.ShippedSkillsDir, CopilotMcpClient.CopilotHomeOverride());
        }

        private static string UserProfile() {
            return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        private static string UserSkillsToCheck() {
            return PyRevitConfigs.GetAgentUserSkillsEnabled() ? PyRevitAgentSkills.UserSkillsDir : null;
        }

        /// <summary>
        /// <c>pyrevit agent setup</c>: registers the pyrevit MCP server with the AI apps found on this machine,
        /// installs the user-scope skills for the ones that read skill folders and turns the agent host on.
        /// </summary>
        /// <param name="client">One client name from <see cref="PyRevitAgentSetup.ClientIds"/>, or null for every detected client.</param>
        /// <param name="force">Replace a registration that points at another pyrevit.exe.</param>
        /// <param name="json">Print a JSON array instead of plain lines; the agent host is still turned on, silently.</param>
        /// <remarks>
        /// An explicit <paramref name="client"/> skips detection, so a client whose tool is missing can still be
        /// registered; registration state and <paramref name="force"/> still apply. The agent host is enabled when
        /// any client ended up connected or already set up. Sets <see cref="Environment.ExitCode"/> per
        /// <see cref="PyRevitAgentSetup.ExitCode"/>.
        /// </remarks>
        /// <exception cref="PyRevitException"><paramref name="client"/> is not a known client name.</exception>
        public static void SetupAgent(string client, bool force, bool json) {
            var context = BuildSetupContext(
                client, force,
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                PyRevitAgentSkills.ShippedSkillsDir);
            if (!json)
                context.Starting = id => Console.WriteLine($"Setting up {PyRevitAgentSetup.DisplayName(id)}...");

            var results = PyRevitAgentSetup.Run(context);

            var hostNote = results.Any(r => r.Outcome == SetupOutcome.Connected || r.Outcome == SetupOutcome.AlreadySetUp)
                ? PyRevitAgentSetup.EnableAgentHost(
                    PyRevitConfigs.GetAgentEnabled,
                    () => PyRevitConfigs.IsAgentKeyManaged(PyRevitConsts.ConfigsAgentEnabledKey),
                    () => PyRevitConfigs.SetAgentEnabled(true),
                    McpClient.Elevated)
                : null;
            Console.WriteLine(PyRevitAgentSetup.FormatReport(
                results, json, json ? null : hostNote, hostEnabledNow: hostNote == PyRevitAgentSetup.HostEnabledNote));
            Environment.ExitCode = PyRevitAgentSetup.ExitCode(results);
        }

        /// <summary>
        /// Wires <see cref="PyRevitAgentSetup.Run"/> to the real client registrations and the skills installer,
        /// resolving every user-level path below <paramref name="home"/> and <paramref name="appData"/>.
        /// </summary>
        /// <param name="client">One client name, which skips detection, or null for every client.</param>
        /// <param name="shippedSkillsDir">The folder holding the shipped skills.</param>
        /// <exception cref="PyRevitException">
        /// <paramref name="client"/> is not a known client name, or <paramref name="home"/> or <paramref name="appData"/>
        /// is empty or not an absolute path, which would otherwise make config paths relative to the current folder.
        /// </exception>
        internal static SetupContext BuildSetupContext(string client, bool force, string home, string appData, string shippedSkillsDir) {
            RequireAbsoluteFolder(home, "user profile");
            RequireAbsoluteFolder(appData, "AppData");
            var explicitClient = client != null;
            if (explicitClient)
                PyRevitAgentSetup.ParseClient(client);

            return new SetupContext {
                Clients = explicitClient ? new[] { client.ToLowerInvariant() } : PyRevitAgentSetup.ClientIds,
                IsDetected = id => explicitClient || McpClient.For(PyRevitAgentSetup.ParseClient(id)).IsDetected(home, appData),
                GetRegistration = id => McpClient.For(PyRevitAgentSetup.ParseClient(id)).GetRegistration(home, appData),
                Blocked = id => {
                    var mcpClient = McpClient.For(PyRevitAgentSetup.ParseClient(id));
                    return mcpClient.BlockingProblem
                        ?? (mcpClient.UsesClientCli && McpClient.Elevated() ? "run it from a normal, non-elevated terminal" : null);
                },
                Register = id => PyRevitAgentSetup.Quietly(() =>
                    McpClient.For(PyRevitAgentSetup.ParseClient(id)).InstallToUserProfile(Environment.ProcessPath, home, appData)),
                InstallSkills = id => PyRevitAgentSetup.Quietly(() =>
                    InstallUserSkillsFor(PyRevitAgentSetup.ParseClient(id), home, shippedSkillsDir)),
                Force = force,
            };
        }

        private static void RequireAbsoluteFolder(string folder, string what) {
            if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathRooted(folder))
                throw new PyRevitException($"Could not resolve the {what} folder ({(string.IsNullOrWhiteSpace(folder) ? "empty" : folder)}), so nothing was changed.");
        }

        private static void InstallUserSkillsFor(McpClientKind kind, string home, string shippedSkillsDir) {
            var context = SkillContext.Create(
                PyRevitAgentSetup.SkillsTarget(kind), "user", null, Environment.CurrentDirectory, home, shippedSkillsDir);
            var report = PyRevitAgentSkillInstaller.Install(context, new SkillOptions());
            var written = report.Actions.Count(action => action.State == SkillState.Installed || action.State == SkillState.Updated || action.State == SkillState.Current);
            var notWritten = report.Actions
                .Where(action => action.State != SkillState.Installed && action.State != SkillState.Updated && action.State != SkillState.Current)
                .Select(action => $"{action.Skill} ({action.State.Label()})")
                .ToList();
            var warnings = report.Warnings.Select(WithoutForceHint).ToList();
            var replaceCommand = $"To replace edited skills run 'pyrevit agent skills install --scope=user --target={PyRevitAgentSetup.SkillsTarget(kind)} --force'.";
            var shadowing = kind == McpClientKind.Copilot ? RefreshCopilotSkillCopies(home, shippedSkillsDir) : null;
            if (notWritten.Count > 0 && written == 0)
                throw new PyRevitException($"no skills installed ({string.Join(", ", notWritten)}): {string.Join(" ", warnings)} {replaceCommand} {shadowing}".TrimEnd());
            var notes = new List<string>();
            if (notWritten.Count > 0)
                notes.Add($"skills installed except {string.Join(", ", notWritten)}: {string.Join(" ", warnings)} {replaceCommand}");
            else if (warnings.Count > 0)
                notes.Add($"skills installed, but {warnings.Count} warning(s): {string.Join(" ", warnings)}");
            if (shadowing != null)
                notes.Add(shadowing);
            if (kind == McpClientKind.Claude && ClaudeMcpClient.ConfigDirIsSet)
                notes.Add("skills went to ~/.claude/skills, which Claude Code may not read while CLAUDE_CONFIG_DIR is set");
            if (notes.Count > 0)
                throw new SkillWarning((notes[0].StartsWith("skills installed") ? string.Empty : "skills installed, but ") + string.Join("; ", notes));
        }

        /// <summary>
        /// Refreshes the skills pyRevit earlier installed with <c>--target=copilot</c>, which GitHub Copilot
        /// loads instead of the same-named ones in <c>~/.agents/skills</c>.
        /// </summary>
        /// <returns>
        /// The warnings of the refresh and the copies that could not be refreshed, or null when there are neither.
        /// No skill is added there.
        /// </returns>
        private static string RefreshCopilotSkillCopies(string home, string shippedSkillsDir) {
            var context = SkillContext.Create(
                SkillTargets.CopilotTarget, "user", null, Environment.CurrentDirectory, home, shippedSkillsDir, CopilotMcpClient.CopilotHomeOverride());
            var destination = context.Destinations[0];
            if (destination.Problem != null)
                return null;
            var report = PyRevitAgentSkillInstaller.Install(context, new SkillOptions { OwnedOnly = true });
            var kept = report.Actions
                .Where(action => action.State == SkillState.Edited || action.State == SkillState.Failed)
                .Select(action => $"{action.Skill} ({action.State.Label()})")
                .ToList();
            var notes = report.Warnings.Select(WithoutForceHint).ToList();
            if (kept.Count > 0)
                notes.Add($"GitHub Copilot reads {destination.SkillsDir} before ~/.agents/skills, and these copies there were not refreshed: {string.Join(", ", kept)}. "
                    + $"To replace edited ones run 'pyrevit agent skills install --scope=user --target={SkillTargets.CopilotTarget} --force'.");
            return notes.Count == 0 ? null : string.Join(" ", notes);
        }

        private static string WithoutForceHint(string warning) =>
            System.Text.RegularExpressions.Regex.Replace(warning, @"\s*Use --force to (?:replace|remove) it\.", string.Empty).Trim();

        /// <summary>
        /// Registers <c>pyrevit mcp</c> with an MCP client.
        /// </summary>
        /// <remarks>
        /// Registers the path of the <c>pyrevit.exe</c> that runs this command, so run it from
        /// the clone the client should use. Claude Code and Codex are configured through their
        /// own CLIs; the other clients through their JSON config files, updated in place so
        /// other servers in those files are kept.
        /// </remarks>
        public static void InstallMcp(McpClientKind client, bool project) {
            var command = Environment.ProcessPath;
            McpClient.For(client).Install(command, project);

            Console.WriteLine($"Registered MCP server \"{McpServerName}\" ({command} mcp) with {client}.");
            if (PyRevitConfigs.GetAgentEnabled())
                Console.WriteLine("Agent host remains enabled. Reload pyRevit or restart Revit, then restart the MCP client.");
            else if (PyRevitConfigs.IsAgentKeyManaged(PyRevitConsts.ConfigsAgentEnabledKey))
                Console.WriteLine("The agent host is disabled by your administrator, so the MCP server will not reach Revit.");
            else
                Console.WriteLine("Enable the agent host with 'pyrevit configs agent enable', reload pyRevit or restart Revit, then restart the MCP client.");
        }

        public static void UninstallMcp(McpClientKind client, bool project) {
            McpClient.For(client).Uninstall(project);
        }

        /// <summary>
        /// Removes the pyrevit MCP server from every client's user-level configuration, for the
        /// uninstaller. Never throws: a client that isn't installed, has no entry, or has a
        /// config that can't be rewritten is skipped with a message.
        /// </summary>
        /// <param name="ownedOnly">
        /// Keeps a registration whose command is not this <c>pyrevit.exe</c>, or whose command
        /// can't be read, so uninstalling one installation leaves another one's registration.
        /// </param>
        /// <remarks>
        /// Only the running account's own configs are touched, elevated or not. An elevated
        /// process must not rewrite files in another user's profile: that user controls the path
        /// and can redirect the write elsewhere with a junction or symlink.
        /// </remarks>
        public static void UninstallMcpFromAllClients(bool ownedOnly) {
            UninstallMcpFromAllClients(
                ownedOnly,
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        }

        /// <summary>
        /// Same as <see cref="UninstallMcpFromAllClients(bool)"/> for the profile folders given,
        /// so a test can run it against a temporary profile.
        /// </summary>
        /// <remarks>
        /// Without <paramref name="ownedOnly"/> the user-level configs are those of the running
        /// account, whatever folders are passed.
        /// </remarks>
        internal static void UninstallMcpFromAllClients(bool ownedOnly, string home, string appData) {
            foreach (var client in McpClient.All) {
                try {
                    client.UninstallFromUserProfile(ownedOnly, home, appData);
                }
                catch (Exception ex) {
                    Console.WriteLine($"Skipped {client.Kind}: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Starts a client's own CLI. Replaced by tests so they never run the real <c>claude</c>
        /// or <c>codex</c> against the developer's profile.
        /// </summary>
        internal static Action<string, string, bool> ClientCli = RunClientCliProcess;

        /// <summary>
        /// Runs a client's own CLI (<c>claude</c>, <c>codex</c>) by full path.
        /// </summary>
        /// <remarks>
        /// This command is often launched from Revit (Settings → Agent Runtime), and Revit's
        /// environment keeps the PATH from when Revit started, which misses tools installed since.
        /// So the tool is located on the PATH freshly read from the registry plus the usual install
        /// folders, and the child process gets that fresh PATH too. Relative PATH entries are
        /// dropped, <c>cmd.exe</c> is started by its full path under the system folder, and the
        /// child gets <c>NoDefaultCurrentDirectoryInExePath=1</c>, so neither the tool lookup nor
        /// the shim's own bare commands search the current folder first.
        /// An <c>.exe</c> starts directly. A <c>.cmd</c> or <c>.bat</c> shim (npm installs) needs
        /// <c>cmd.exe</c>, which would expand <c>%NAME%</c> in a quoted path, so such a call is
        /// refused when it contains <c>%</c>. The tool gets <see cref="ClientCliTimeout"/> to finish
        /// and is killed after that.
        /// </remarks>
        internal static void RunClientCliProcess(string tool, string arguments, bool ignoreFailure) {
            var executable = ResolveClientTool(tool);
            if (executable == null) {
                if (ignoreFailure)
                    return;
                throw new PyRevitException(
                    $"Could not find the '{tool}' command on PATH or in its usual install folders. "
                    + $"Install it or add its folder to PATH, then retry. To register by hand, run: {tool} {arguments}");
            }

            var viaCmd = !executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
            if (viaCmd && (executable + arguments).Contains('%')) {
                if (ignoreFailure)
                    return;
                throw new PyRevitException(
                    $"'{tool}' is a command script, and cmd.exe would expand the '%' in its arguments. Register by hand: {tool} {arguments}");
            }
            var startInfo = BuildClientStartInfo(executable, arguments);

            Process process;
            try {
                process = Process.Start(startInfo);
            }
            catch (Exception ex) {
                throw new PyRevitException($"Could not run '{tool}': {ex.Message}");
            }

            using (process) {
                var deadline = DateTime.UtcNow + ClientCliTimeout;
                var outputRead = process.StandardOutput.ReadToEndAsync();
                var errorRead = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit((int)ClientCliTimeout.TotalMilliseconds)) {
                    try {
                        process.Kill(entireProcessTree: true);
                    }
                    catch (Exception) {
                    }
                    if (ignoreFailure)
                        return;
                    throw new PyRevitException(
                        $"'{tool} {arguments}' did not finish within {ClientCliTimeout.TotalSeconds:0} seconds and was stopped.");
                }
                var remaining = deadline - DateTime.UtcNow;
                Task.WhenAny(Task.WhenAll(outputRead, errorRead), Task.Delay(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero))
                    .GetAwaiter().GetResult();
                var output = outputRead.IsCompletedSuccessfully ? outputRead.Result : string.Empty;
                var error = errorRead.IsCompletedSuccessfully ? errorRead.Result : string.Empty;
                if (ignoreFailure)
                    return;
                if (!string.IsNullOrWhiteSpace(output))
                    Console.WriteLine(output.Trim());
                if (process.ExitCode != 0)
                    throw new PyRevitException(
                        $"'{tool} {arguments}' failed (exit code {process.ExitCode}). "
                        + (string.IsNullOrWhiteSpace(error) ? $"Is {tool} installed and on PATH?" : error.Trim()));
            }
        }

        /// <summary>
        /// The process start for a client tool: an <c>.exe</c> directly, a <c>.cmd</c> or
        /// <c>.bat</c> shim through <c>cmd.exe</c> at its full path.
        /// </summary>
        /// <remarks>
        /// The child environment is this process's plus the fresh PATH and
        /// <c>NoDefaultCurrentDirectoryInExePath=1</c>, which stops <c>cmd.exe</c> from looking in the
        /// current folder before PATH for the bare commands a shim runs.
        /// </remarks>
        internal static ProcessStartInfo BuildClientStartInfo(string executable, string arguments) {
            var viaCmd = !executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
            var startInfo = new ProcessStartInfo(
                viaCmd ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : executable,
                viaCmd ? $"/d /s /c \"\"{executable}\" {arguments}\"" : arguments) {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            startInfo.Environment["PATH"] = FreshPath();
            startInfo.Environment["NoDefaultCurrentDirectoryInExePath"] = "1";
            return startInfo;
        }

        internal static TimeSpan ClientCliTimeout = TimeSpan.FromMinutes(2);

        /// <summary>
        /// Whether a client's own CLI can be found. Replaced by tests.
        /// </summary>
        internal static Func<string, bool> ClientToolFound = tool => ResolveClientTool(tool) != null;

        private static string ResolveClientTool(string tool) {
            return FindTool(tool, ToolSearchDirectories());
        }

        /// <summary>
        /// The first <paramref name="tool"/> executable in <paramref name="directories"/>, or null.
        /// </summary>
        /// <remarks>
        /// VS Code puts a <c>copilot</c> launcher on PATH that exists without Copilot CLI, so its folders are skipped.
        /// </remarks>
        internal static string FindTool(string tool, IEnumerable<string> directories) {
            foreach (var directory in directories.Where(directory => !IsVSCodeShimFolder(directory)))
                foreach (var extension in new[] { ".exe", ".cmd", ".bat" }) {
                    var candidate = Path.Combine(directory, tool + extension);
                    if (File.Exists(candidate))
                        return candidate;
                }
            return null;
        }

        private static bool IsVSCodeShimFolder(string directory) {
            var folder = Path.TrimEndingDirectorySeparator(directory);
            var name = Path.GetFileName(folder);
            return string.Equals(name, "copilot-shim", StringComparison.OrdinalIgnoreCase)
                || (string.Equals(name, "copilotCli", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(Path.GetFileName(Path.GetDirectoryName(folder)), "github.copilot-chat", StringComparison.OrdinalIgnoreCase));
        }

        private static IEnumerable<string> ToolSearchDirectories() {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var knownInstallFolders = new[] {
                Path.Combine(home, ".local", "bin"),
                Path.Combine(appData, "npm"),
                Path.Combine(home, "scoop", "shims"),
                Path.Combine(localAppData, "GitHub CLI", "copilot"),
            };
            return FreshPath().Split(Path.PathSeparator)
                .Concat(knownInstallFolders)
                .Where(directory => !string.IsNullOrWhiteSpace(directory))
                .Distinct(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The PATH of this process plus the machine and user values, expanded, without quotes and
        /// without relative entries (a tool found through the current folder is never run). UNC
        /// entries are kept.
        /// </summary>
        internal static string FreshPath() {
            var entries = new[] {
                    Environment.GetEnvironmentVariable("PATH"),
                    Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine),
                    Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User),
                }
                .Where(value => !string.IsNullOrEmpty(value))
                .Select(Environment.ExpandEnvironmentVariables)
                .SelectMany(value => value.Split(Path.PathSeparator))
                .Select(entry => entry.Trim().Trim('"').Trim())
                .Where(entry => entry.Length > 0 && Path.IsPathFullyQualified(entry))
                .Distinct(StringComparer.OrdinalIgnoreCase);
            return string.Join(Path.PathSeparator.ToString(), entries);
        }

        internal static JObject TryReadJson(string path) {
            try {
                return File.Exists(path) ? JObject.Parse(File.ReadAllText(path)) : null;
            }
            catch (Exception) {
                return null;
            }
        }
    }
}
