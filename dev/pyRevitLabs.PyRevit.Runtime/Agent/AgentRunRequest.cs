using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;

using pyRevitLabs.Common;
using pyRevitLabs.Json;
using pyRevitLabs.Json.Linq;
using pyRevitLabs.PyRevit;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    internal enum AgentEngine {
        IronPython,
        CPython,
    }

    /// <summary>
    /// A validated <c>run</c> request. Parsing happens on the pipe thread, so a malformed
    /// request never occupies the Revit main thread.
    /// </summary>
    internal sealed class AgentRunRequest {
        public string Script { get; private set; }

        /// <summary>
        /// The agent's one-line name for the run, shown in the approval prompt.
        /// </summary>
        /// <remarks>
        /// Invariant: holds no line breaks or other control and format characters, so a title
        /// can't add lines that pass for the change counts in the prompt, and is at most
        /// 200 characters, so it can't push the rest of the prompt off screen.
        /// </remarks>
        public string Title { get; private set; }
        public string Reason { get; private set; }
        public AgentRunMode Mode { get; private set; }
        public AgentEngine Engine { get; private set; }
        public string InputsJson { get; private set; }
        public string Workspace { get; private set; }

        /// <summary>
        /// The JSON-RPC <c>id</c> the client sent, kept in the run record so a caller that lost
        /// the answer can find what became of its request. Set by the request handler.
        /// </summary>
        public string RequestId { get; set; }

        /// <summary>
        /// Cancelled when the client that sent the request disconnects before the run's answer is
        /// sent. Set by the request handler; <c>default</c> (never cancelled) for in-process requests.
        /// </summary>
        public CancellationToken CallerGone { get; set; }

        /// <summary>
        /// Seconds the script may run before the runner stops it. Covers script execution
        /// only, not waiting to start or the approval prompt.
        /// </summary>
        public double TimeoutSeconds { get; private set; }

        /// <summary>
        /// <see cref="Stopwatch"/> timestamp of when the request was parsed on the pipe thread,
        /// so the run record can show how long it waited for the Revit main thread.
        /// </summary>
        public long ReceivedTimestamp { get; } = Stopwatch.GetTimestamp();

        /// <summary>When the request was parsed on the pipe thread, for the run record.</summary>
        public DateTime ReceivedUtc { get; } = DateTime.UtcNow;

        /// <summary>
        /// The MCP client's name as the MCP server forwards it, or null for a caller that names
        /// none, such as <c>pyrevit agent run</c>.
        /// </summary>
        public string Client { get; private set; }

        /// <summary>The Windows account Revit runs as.</summary>
        public string OsUser { get; } = Environment.UserName;

        /// <summary>
        /// The Revit user name, read on the main thread when the run starts; null in a record of a
        /// request refused before that.
        /// </summary>
        public string RevitUser { get; set; }

        /// <summary>
        /// Whether the request passed the checks on arrival, so its caller may stop waiting while Revit
        /// is busy. Set by the request handler.
        /// </summary>
        public bool Queued { get; set; }

        /// <summary>
        /// Whether the run passed every check that can refuse it on the main thread. Set by
        /// <see cref="AgentRunService"/> before the script starts.
        /// </summary>
        public bool Admitted { get; set; }

        /// <summary>
        /// Gives <paramref name="refusal"/> the outcome <c>not_run</c> when it refused the request
        /// between arrival and the start of the run, unless it already carries an outcome.
        /// </summary>
        /// <returns>
        /// Whether the refusal says the request never ran, so the host has to leave a record for a
        /// caller that got no answer.
        /// </returns>
        public bool MarkIfNotRun(AgentException refusal) {
            if (Queued && !Admitted && refusal.Details["outcome"] == null)
                refusal.Details["outcome"] = "not_run";
            return refusal.Details.Value<string>("outcome") == "not_run";
        }

        public const double DefaultTimeoutSeconds = 300;
        public const double MaxTimeoutSeconds = 3600;

        public string ModeName {
            get {
                switch (Mode) {
                    case AgentRunMode.DryRun: return "dry_run";
                    case AgentRunMode.Modify: return "modify";
                    default: return "query";
                }
            }
        }

        public static AgentRunRequest FromJson(JObject parameters) {
            var script = AgentParams.Get<string>(parameters, "script");
            if (string.IsNullOrWhiteSpace(script))
                throw new AgentException("invalid_params", "'script' is required.");

            var inputs = parameters["inputs"];
            if (inputs != null && inputs.Type != JTokenType.Null && inputs.Type != JTokenType.Object)
                throw new AgentException("invalid_params", "'inputs' must be an object.");
            var workspace = AgentParams.Get<string>(parameters, "workspace");
            if (!string.IsNullOrWhiteSpace(workspace) && (!Path.IsPathRooted(workspace) || IsNetworkOrDevicePath(workspace) || !Directory.Exists(workspace)))
                throw new AgentException("invalid_params", "'workspace' must be the absolute path of an existing local folder.");
            if (!string.IsNullOrWhiteSpace(workspace))
                RejectLinkedWorkspace(workspace);
            var timeoutSeconds = AgentParams.Get<double?>(parameters, "timeout_s") ?? DefaultTimeoutSeconds;
            if (double.IsNaN(timeoutSeconds) || timeoutSeconds <= 0 || timeoutSeconds > MaxTimeoutSeconds)
                throw new AgentException("invalid_params", $"'timeout_s' must be more than 0 and at most {MaxTimeoutSeconds}.");
            return new AgentRunRequest {
                Script = script,
                Title = AgentRequestText.Title(parameters) ?? "Agent run",
                Reason = AgentRequestText.Reason(parameters),
                Mode = ParseMode(AgentParams.Get<string>(parameters, "mode")),
                Engine = ParseEngine(AgentParams.Get<string>(parameters, "engine")),
                InputsJson = inputs == null || inputs.Type == JTokenType.Null
                    ? "{}"
                    : inputs.ToString(Formatting.None),
                Workspace = string.IsNullOrWhiteSpace(workspace) ? null : Path.GetFullPath(workspace),
                TimeoutSeconds = timeoutSeconds,
                Client = AgentRequestText.Client(parameters),
            };
        }

        /// <remarks>
        /// Checked before the folder is touched: looking up a UNC path connects to that host
        /// and sends it the user's Windows credentials.
        /// </remarks>
        private static bool IsNetworkOrDevicePath(string path) {
            return path.Length >= 2 && IsSeparator(path[0]) && IsSeparator(path[1]);
        }

        /// <remarks>
        /// Checked when the request is parsed, so it does not stop a folder from being swapped for
        /// a link before the run imports from it. Any folder on the path that reports the reparse
        /// attribute (junction, symlink, mount point) counts; cloud placeholder folders, such as a
        /// OneDrive root, do not report it and are not detected.
        /// </remarks>
        private static void RejectLinkedWorkspace(string workspace) {
            var folder = Path.GetFullPath(workspace);
            try {
                for (var current = new DirectoryInfo(folder); current != null; current = current.Parent)
                    if (current.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        throw new AgentException("invalid_params", $"'workspace' must not be or sit behind a link or junction; '{current.FullName}' is one.");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
                throw new AgentException("invalid_params", $"'workspace' could not be checked for links ({ex.Message}).");
            }
        }

        private static bool IsSeparator(char character) {
            return character == Path.DirectorySeparatorChar || character == Path.AltDirectorySeparatorChar;
        }

        public JObject ToJson() {
            var record = new JObject {
                ["title"] = Title,
                ["reason"] = Reason,
                ["mode"] = ModeName,
                ["engine"] = Engine == AgentEngine.CPython ? "cpython" : "ironpython",
                ["inputs"] = JsonText.Parse(InputsJson),
                ["workspace"] = Workspace,
                ["timeout_s"] = TimeoutSeconds,
                ["request_id"] = RequestId,
            };
            AddCaller(record);
            return record;
        }

        /// <summary>
        /// Adds who sent the request and when it arrived to a run record: <c>client</c>,
        /// <c>os_user</c>, <c>revit_user</c> and <c>received_utc</c>.
        /// </summary>
        /// <remarks>
        /// Invariant: every record of a run (request, provisional, final and not-run) carries the
        /// same caller fields, so an audit can answer who asked and when from any one of them.
        /// </remarks>
        public void AddCaller(JObject record) {
            record["client"] = Client;
            record["os_user"] = OsUser;
            record["revit_user"] = RevitUser;
            record["received_utc"] = UtcText(ReceivedUtc);
        }

        /// <summary>
        /// <paramref name="time"/> as a round-trip ISO 8601 UTC string, kept as text so readers
        /// that parse dates don't reformat it.
        /// </summary>
        public static string UtcText(DateTime time) {
            return time.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
        }

        private static AgentRunMode ParseMode(string mode) {
            switch ((mode ?? "query").ToLowerInvariant()) {
                case "query": return AgentRunMode.Query;
                case "dry_run": return AgentRunMode.DryRun;
                case "modify": return AgentRunMode.Modify;
                default:
                    throw new AgentException("invalid_params", "'mode' must be query, dry_run or modify.");
            }
        }

        /// <remarks>
        /// Invariant: an engine an administrator pinned is not only the default. A request that names
        /// a different one is refused with <c>engine_locked</c>.
        /// </remarks>
        private static AgentEngine ParseEngine(string engine) {
            var name = (engine ?? PyRevitConfigs.GetAgentEngine()).ToLowerInvariant();
            if (name != "ironpython" && name != "cpython")
                throw new AgentException("invalid_params", "'engine' must be ironpython or cpython.");

            var parsed = name == "cpython" ? AgentEngine.CPython : AgentEngine.IronPython;
            RequireEngineAllowed(parsed);
            return parsed;
        }

        /// <exception cref="AgentException">
        /// <c>engine_locked</c> when an administrator pinned the other engine.
        /// </exception>
        internal static void RequireEngineAllowed(AgentEngine engine) {
            var name = engine == AgentEngine.CPython ? "cpython" : "ironpython";
            if (PyRevitConfigs.IsAgentKeyManaged(PyRevitConsts.ConfigsAgentEngineKey)
                && name != PyRevitConfigs.GetAgentEngine())
                throw new AgentException(
                    "engine_locked",
                    "The pyRevit agent engine is locked to '" + PyRevitConfigs.GetAgentEngine()
                    + "' by your administrator.");
        }
    }

    /// <summary>
    /// Reads the agent's own words about a request, its <c>title</c> and <c>reason</c>, for the
    /// agent log, the run record and the agent panel's consent cards.
    /// </summary>
    /// <remarks>
    /// The MCP server refuses a missing or overlong title. The host only cleans and cuts,
    /// because the CLI and in-Revit callers send what they have; a title or reason that isn't a
    /// string is <c>invalid_params</c>.
    /// Invariant: the text holds no line breaks or other control and format characters, which
    /// become spaces, so it can't add lines that pass for the change counts in the approval
    /// prompt, and a cut never splits a character.
    /// </remarks>
    internal static class AgentRequestText {
        public const int MaxTitleLength = 200;
        public const int MaxReasonLength = 300;

        private static readonly Regex Breaks = new Regex(@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]+");

        public static string Title(JObject parameters) {
            return Read(parameters, "title", MaxTitleLength);
        }

        public static string Reason(JObject parameters) {
            return Read(parameters, "reason", MaxReasonLength);
        }

        /// <summary>
        /// The client name the MCP server forwards in <c>client</c>, cleaned and cut to
        /// <see cref="AgentActivity.MaxClientLength"/>; null when absent, blank or not a string,
        /// because the name comes from the client and only labels the request.
        /// </summary>
        public static string Client(JObject parameters) {
            var name = Clean((parameters?["client"] as JValue)?.Value as string);
            if (string.IsNullOrEmpty(name))
                return null;
            if (name.Length <= AgentActivity.MaxClientLength)
                return name;
            var length = AgentActivity.MaxClientLength;
            if (char.IsHighSurrogate(name[length - 1]))
                length--;
            return name.Substring(0, length);
        }

        /// <summary>
        /// <paramref name="raw"/> with each run of line breaks and other control and format
        /// characters, bidirectional overrides included, turned into one space, then trimmed.
        /// Null stays null.
        /// </summary>
        public static string Clean(string raw) {
            return raw == null ? null : Breaks.Replace(raw, " ").Trim();
        }

        /// <summary>Whether the text holds a character <see cref="Clean"/> would replace.</summary>
        public static bool NeedsCleaning(string raw) => Breaks.IsMatch(raw);

        private static string Read(JObject parameters, string name, int maxLength) {
            var text = Clean(AgentParams.Get<string>(parameters, name));
            return string.IsNullOrEmpty(text) ? null : Cut(text, maxLength);
        }

        private static string Cut(string text, int maxLength) {
            if (text.Length <= maxLength)
                return text;
            var length = maxLength - 1;
            if (char.IsHighSurrogate(text[length - 1]))
                length--;
            return text.Substring(0, length) + "…";
        }
    }
}
