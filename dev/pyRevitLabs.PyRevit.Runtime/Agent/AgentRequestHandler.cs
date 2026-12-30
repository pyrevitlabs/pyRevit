using System;
using System.Linq;
using System.Threading;

using Autodesk.Revit.DB;

using pyRevitLabs.Json;
using pyRevitLabs.Json.Linq;
using pyRevitLabs.NLog;
using pyRevitLabs.PyRevit;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>
    /// Maps JSON-RPC 2.0 request lines from the pipe to agent operations.
    /// </summary>
    /// <remarks>
    /// Runs on the pipe's connection threads, up to one per open connection at once, so
    /// <see cref="Handle"/> and everything it calls before the dispatcher must be thread-safe.
    /// Anything that touches the Revit API must go through
    /// <see cref="AgentDispatcher.Invoke"/>, except a request made in-process through
    /// <see cref="AgentHost.HandleRequest"/>, which already runs on the Revit main thread and
    /// executes the work directly. Errors reach the client as JSON-RPC errors whose
    /// <c>data.type</c> carries the <see cref="AgentException.Code"/> and whose other <c>data</c>
    /// fields come from <see cref="AgentException.Details"/> (for example <c>outcome</c>).
    /// Only a line that is not JSON is a <c>parse_error</c>; a parameter of the wrong JSON type is
    /// <c>invalid_params</c>, and any other failure is an <c>internal_error</c> with <c>outcome</c>
    /// <c>unknown</c>, since the work may already have run.
    /// Invariant: every request that reads or changes the model goes through
    /// <see cref="InvokeOnMainThread"/>, which is the session gate. It checks the session when the
    /// request arrives and again when Revit picks it up. Requests answered on the pipe thread
    /// (<c>ping</c>, <c>lookup_api</c>, <c>recording_status</c> and the session requests) stay
    /// open without a session, and so do <c>recording_start</c> and <c>recording_stop</c>, which
    /// touch nothing in the model. A recording shows what the user did, so it has its own
    /// consent: <c>recording_start</c> only leaves a request for the user to take in the agent
    /// panel, and starts a recording itself only while recordings start automatically.
    /// The pipe can request and pause a session, and end one the user started, but never start
    /// or resume one, or add a document to it. While sessions start automatically, Revit starts
    /// one when it picks up a request.
    /// A model request names the document it works in with <c>document</c>, a key from
    /// <c>get_context</c>; without one it works in the active document. The key is resolved on
    /// the main thread, and the gate refuses a document the session isn't on.
    /// A model request's result carries <c>since_last_call</c> when the user changed the
    /// session's document, view or selection since the previous one; changes the request makes
    /// itself are never reported back to it. A <c>get_context</c> with <c>keep_changes</c>
    /// reports <c>since_last_call</c> without clearing it, for a client that checks the context
    /// before a request it makes on the agent's behalf.
    /// </remarks>
    internal static class AgentRequestHandler {
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();
        private static readonly TimeSpan DefaultStartTimeout = TimeSpan.FromSeconds(30);
        private const double MaxStartTimeoutSeconds = 3600;

        /// <param name="line">One JSON-RPC request line.</param>
        /// <param name="callerGone">Cancelled when the client disconnects before the answer is sent.
        /// Only a <c>run</c> request, to discard a change set that waits for approval, and the requests that
        /// create or open a document use it.</param>
        public static string Handle(string line, CancellationToken callerGone = default) {
            JToken id = null;
            string method = null;
            var loadAtStart = AgentHost.SessionLoad;
            JObject request;
            try {
                request = AgentRequestLine.Parse(line);
            }
            catch (JsonException ex) {
                return Failure(null, -32700, ex.Message, "parse_error");
            }

            try {
                id = request["id"];
                method = (request["method"] as JValue)?.Value as string ?? string.Empty;
                var parameters = request["params"] as JObject ?? new JObject();
                return Success(id, Dispatch(method, parameters, id, callerGone));
            }
            catch (AgentException ex) {
                return Failure(id, -32000, ex.Message, ex.Code, ex.Details);
            }
            catch (Exception ex) {
                logger.Error(ex, "Agent request failed");
                var details = new JObject { ["outcome"] = "unknown" };
                var rollbackFailure = AgentCaptureGroup.RollbackFailureOf(ex);
                if (rollbackFailure != null)
                    details["rollback_failure"] = rollbackFailure;
                return Failure(id, -32603, "The agent request failed inside Revit; the pyRevit log has the details.",
                    "internal_error", details);
            }
            finally {
                if (method != null)
                    AgentHost.NoteRequest(method, loadAtStart);
            }
        }

        private static JToken Dispatch(string method, JObject parameters, JToken id, CancellationToken callerGone) {
            AgentHost.RefreshConfigIfChanged();
            AgentHost.ApplyAdminStartPins();
            AgentHost.Activity.NoteClient((parameters["client"] as JValue)?.Value as string);
            if (method != "ping")
                RequireEnabled();
            switch (method) {
                case "ping":
                    var pong = new JObject {
                        ["pong"] = true,
                        ["pid"] = AgentHost.ProcessId,
                        ["pipe"] = AgentHost.PipeName,
                        ["revit_version"] = AgentHost.RevitVersion,
                        ["session"] = AgentSessions.Describe(),
                        ["disabled_by_admin"] = IsDisabledByAdmin(),
                    };
                    if (AgentParams.Get<bool?>(parameters, "identity") == true && int.TryParse(AgentHost.RevitVersion, out var pingYear)) {
                        var identity = AgentSessionIdentity.Describe(pingYear);
                        foreach (var key in new[] { "commit", "bin_commit", "bin_stale", "bin_hint" })
                            if (identity.TryGetValue(key, out var value))
                                pong[key] = value;
                    }
                    return pong;
                case "session_status":
                    return AgentSessions.Describe();
                case "request_session":
                    var requested = AgentSessions.Tracker.Request(AgentParams.Get<string>(parameters, "reason"), DateTime.UtcNow);
                    if (requested && AgentHost.InlineApplication == null)
                        AgentPanel.RevealForRequest();
                    return new JObject {
                        ["requested"] = requested,
                        ["session"] = AgentSessions.Describe(),
                    };
                case "pause_session":
                    AgentSessions.PauseByClient();
                    return AgentSessions.Describe();
                case "end_session":
                    AgentSessions.EndByClient();
                    return AgentSessions.Describe();
                case "get_context":
                    var keepChanges = AgentParams.Get<bool?>(parameters, "keep_changes") == true;
                    return InvokeCapturingDialogs(
                        (app, _, __) => AgentContext.Describe(app), parameters, "context", null, keepChanges,
                        failFastOnModalDialog: true);
                case "run":
                    var runRequest = ParseParameters(() => AgentRunRequest.FromJson(parameters));
                    runRequest.RequestId = RequestIdOf(id);
                    runRequest.CallerGone = callerGone;
                    return InvokeRunOnMainThread(runRequest, parameters);
                case "inspect_elements":
                    var ids = ParseParameters(() => AgentInspector.ParseIds(parameters));
                    var includeParameters = AgentParams.Get<bool?>(parameters, "parameters") ?? true;
                    return InvokeCapturingDialogs(
                        (app, target, _) => AgentInspector.Inspect(target, ids, includeParameters), parameters,
                        "inspect", AgentRequestText.Title(parameters));
                case "show":
                    var showRequest = ParseParameters(() => AgentPresenter.Parse(parameters));
                    return InvokeCapturingDialogs(
                        (app, target, dialogs) => AgentPresenter.Show(app, target, showRequest, dialogs), parameters,
                        "show", AgentRequestText.Title(parameters) ?? showRequest.Action);
                case "capture":
                    var captureRequest = ParseParameters(() => AgentCapture.Parse(parameters));
                    return InvokeCapturingDialogs(
                        (app, target, _) => AgentCapture.Capture(app, target, captureRequest), parameters,
                        "capture", AgentRequestText.Title(parameters),
                        describe: result => AgentLogDetails.FromCapture(result as JObject ?? new JObject(), AgentPaths.CapturesDir));
                case "create_project":
                    var newProject = ParseParameters(() => AgentNewDocument.ParseProject(parameters));
                    return InvokeDocumentRequest(
                        app => AgentDocumentCreator.CreateProject(app, newProject, callerGone), parameters, "create_project", newProject.Path, callerGone);
                case "create_family":
                    var newFamily = ParseParameters(() => AgentNewDocument.ParseFamily(parameters));
                    return InvokeDocumentRequest(
                        app => AgentDocumentCreator.CreateFamily(app, newFamily, callerGone), parameters, "create_family", newFamily.Path, callerGone);
                case "open_document":
                    var openDocument = ParseParameters(() => AgentOpenDocument.Parse(parameters));
                    return InvokeDocumentRequest(
                        app => AgentDocumentCreator.Open(app, openDocument, callerGone), parameters, "open_document", openDocument.Path, callerGone);
                case "recording_start":
                    var recordingOptions = ParseParameters(() => AgentRecordingOptions.FromJson(parameters));
                    var recordingReason = AgentRequestText.Reason(parameters);
                    if (!AgentRecorder.StartsAutomatically)
                        return AgentRecorder.Request(recordingOptions, recordingReason);
                    return RunOnMainThread(
                        app => AgentRecorder.StartForClient(app, recordingOptions, recordingReason), StartTimeout(parameters));
                case "recording_stop":
                    return RunOnMainThread(_ => AgentRecorder.Stop("user"), StartTimeout(parameters));
                case "recording_status":
                    return AgentRecorder.Status();
                case "lookup_api":
                    var query = AgentParams.Get<string>(parameters, "name");
                    var lookup = AgentApiLookup.Lookup(query);
                    AgentHost.Activity.RecordLookup(
                        "lookup", query, AgentSessions.Tracker.CurrentSession,
                        (lookup as JObject)?.Value<bool?>("found") == false ? "not_found" : "ok", DateTime.UtcNow);
                    return lookup;
                default:
                    throw new AgentException("method_not_found", "Unknown method: " + method);
            }
        }

        /// <summary>
        /// Runs a request's parameter parsing, turning a value of the wrong JSON type that
        /// <see cref="AgentParams"/> didn't catch, such as an array item, into <c>invalid_params</c>.
        /// </summary>
        /// <remarks>
        /// Only for parsing that happens before any work starts: once the request has run, these
        /// conversion errors no longer mean the parameters were wrong.
        /// </remarks>
        private static T ParseParameters<T>(Func<T> parse) {
            try {
                return parse();
            }
            catch (Exception ex) when (ex is FormatException || ex is InvalidCastException || ex is OverflowException) {
                throw new AgentException("invalid_params", "A parameter has the wrong JSON type or is out of range.");
            }
        }

        /// <summary>
        /// The client's JSON-RPC id as the text it sent: a string id unescaped, a number as written.
        /// </summary>
        internal static string RequestIdOf(JToken id) {
            if (id == null || id.Type == JTokenType.Null)
                return null;
            return id.Type == JTokenType.String ? id.Value<string>() : id.ToString(Formatting.None);
        }

        /// <summary>
        /// Refuses a CPython run requested in-process while a CPython script is already executing.
        /// </summary>
        /// <remarks>
        /// CPython has one interpreter per process, so the agent run would execute nested inside the
        /// caller's script on the same thread, and that crashed Revit outright. A pipe request never
        /// nests, since it runs from Revit's idle callback.
        /// </remarks>
        private static void RefuseNestedCPython(AgentRunRequest request) {
            if (request.Engine != AgentEngine.CPython || AgentHost.InlineApplication == null)
                return;
            if (ScriptEngineManager.IsEngineTypeActive(ScriptEngineType.CPython))
                throw new AgentException(
                    "nested_cpython",
                    "A CPython agent run can't start from inside a CPython script. Use engine 'ironpython', or call from an IronPython command.");
        }

        /// <summary>
        /// Refuses work once <c>[agent] enabled</c> is off, so disabling the agent from outside
        /// Revit stops it at the next request instead of the next pyRevit reload. The error code is
        /// <c>disabled_by_admin</c> when an administrator pin in the machine config turned it off,
        /// and <c>agent_disabled</c> otherwise.
        /// </summary>
        /// <remarks>
        /// Checked again on the main thread just before the work starts, so a request queued
        /// before the agent was disabled never runs. The pin is read from the machine config on
        /// every request, so a lock applied while Revit is open needs no reload.
        /// </remarks>
        internal static void RequireEnabled() {
            if (AgentHost.IsEnabled())
                return;
            var disabled = IsKnownToBeDisabledByAdmin()
                ? new AgentException("disabled_by_admin",
                    "The pyRevit agent host is disabled by your administrator, so the request was not run.")
                : new AgentException("agent_disabled",
                    "The pyRevit agent is disabled in the pyRevit settings, so the request was not run.");
            disabled.Details["outcome"] = "not_run";
            throw disabled;
        }

        private static bool IsKnownToBeDisabledByAdmin() {
            try {
                return IsDisabledByAdmin();
            }
            catch (Exception ex) {
                logger.Debug("Could not read the agent admin pin: {0}", ex.Message);
                return false;
            }
        }

        private static bool IsDisabledByAdmin() {
            return PyRevitConfigs.IsAgentKeyManaged(PyRevitConsts.ConfigsAgentEnabledKey)
                && !PyRevitConfigs.GetAgentEnabled();
        }

        /// <summary>
        /// Runs a fixed, non-script request on the main thread with Revit dialogs closed and
        /// reported, so a dialog Revit opens mid-request can't hang the call.
        /// </summary>
        /// <remarks>
        /// Dismissed dialogs are added as <c>dialogs</c> to an object result, or to the
        /// <see cref="AgentException.Details"/> of a request that fails. <c>run</c> doesn't
        /// use this: its guard captures dialogs itself. <paramref name="failFastOnModalDialog"/>
        /// is for requests that tell the agent what Revit is doing or that open a
        /// document: they answer <c>revit_busy</c> naming the dialog as soon as a modal dialog blocks
        /// them, instead of after the start timeout. Requests that read or show the active model
        /// wait for the start timeout.
        /// </remarks>
        private static JToken InvokeCapturingDialogs(
            Func<Autodesk.Revit.UI.UIApplication, Document, AgentDialogCapture, JToken> work, JObject parameters, string kind,
            string title, bool keepChanges = false, Func<JToken, JObject> describe = null,
            bool failFastOnModalDialog = false, Func<Autodesk.Revit.UI.UIApplication, bool> confirmPolicy = null) {
            return InvokeOnMainThread((app, target) => {
                using (var dialogs = new AgentDialogCapture(app)) {
                    try {
                        var result = work(app, target, dialogs);
                        if (dialogs.Dialogs.Count > 0 && result is JObject response)
                            response["dialogs"] = dialogs.Dialogs;
                        return result;
                    }
                    catch (AgentException ex) when (dialogs.Dialogs.Count > 0) {
                        ex.Details["dialogs"] = dialogs.Dialogs;
                        throw;
                    }
                }
            }, parameters, kind, title, AgentRequestText.Reason(parameters), describe: describe, keepChanges: keepChanges,
                failFastOnModalDialog: failFastOnModalDialog, confirmPolicy: confirmPolicy);
        }

        private static JToken InvokeDocumentRequest(
            Func<Autodesk.Revit.UI.UIApplication, JToken> work, JObject parameters, string kind, string path,
            CancellationToken callerGone) {
            return InvokeCapturingDialogs((app, _, __) => work(app), parameters, kind, AgentRequestText.Title(parameters),
                describe: _ => AgentLogDetails.FromDocument(path), failFastOnModalDialog: true, confirmPolicy: app => AgentDocumentCreator.ConfirmPolicy(app, callerGone));
        }

        /// <summary>
        /// Runs a <c>run</c> request on the main thread behind the session gate. A request the host
        /// refused before running any of it, such as <c>revit_busy</c>, is marked <c>not_run</c>
        /// and leaves a <c>not_run</c> record so the caller can confirm that later.
        /// </summary>
        private static JToken InvokeRunOnMainThread(AgentRunRequest request, JObject parameters) {
            try {
                return InvokeOnMainThread(
                    (app, target) => AgentRunService.Execute(app, target, request), parameters,
                    request.ModeName, request.Title, request.Reason, request.Mode,
                    result => AgentLogDetails.FromRun(result as JObject ?? new JObject(), request.Script),
                    () => {
                        AgentPermissions.CheckRun(request.Mode, AgentRunService.ReadPolicy(), AgentRunService.ReadOnlySetByAdministrator());
                        AgentScripting.EnsureAvailable(request.Engine, AgentHost.RevitVersion);
                        RefuseNestedCPython(request);
                    });
            }
            catch (AgentException ex) when (ex.Details.Value<string>("outcome") == "not_run") {
                AgentRunService.RecordNotRun(request, ex);
                throw;
            }
        }

        /// <summary>
        /// Runs model work on the main thread behind the session gate, and records it in
        /// <see cref="AgentHost.Activity"/> for the agent panel, refusals included.
        /// </summary>
        /// <param name="work">
        /// The request's work, given the document it names; null only for a context read, which
        /// names none, or when the request names none and no document is active.
        /// </param>
        /// <param name="kind">What the panel calls the request; see <see cref="AgentRequestRecord.Kind"/>.</param>
        /// <param name="runMode">
        /// The mode of a <c>run</c> request, whose permission is checked again when Revit picks it
        /// up, because the policy may have changed while it was queued.
        /// </param>
        /// <param name="describe">Builds the log's summary of a successful result.</param>
        /// <param name="refuseEarly">
        /// Checks that refuse the request before it waits for Revit, such as the policy; their
        /// refusals are logged like the session gate's. They run after the session gate, so an
        /// agent without a session is told to ask for one, not refused for a reason that
        /// would only send it back with the same request.
        /// </param>
        /// <param name="keepChanges">
        /// Reports <c>since_last_call</c> without clearing it, so the next request reports it too.
        /// </param>
        /// <param name="confirmPolicy">
        /// Asks the user about a looser policy before the session gate decides, and returns whether it asked;
        /// null for requests that never ask here.
        /// </param>
        /// <remarks>
        /// Whether a document-opening request needs a session depends on the policy in force, which
        /// only the main thread may read, so on arrival only a pause stops one. One whose session ended while its
        /// prompt was up gets no <c>since_last_call</c>, which names the session's documents.
        /// </remarks>
        private static JToken InvokeOnMainThread(
            Func<Autodesk.Revit.UI.UIApplication, Document, JToken> work, JObject parameters, string kind, string title, string reason,
            AgentRunMode? runMode = null, Func<JToken, JObject> describe = null, Action refuseEarly = null,
            bool keepChanges = false, bool failFastOnModalDialog = false, Func<Autodesk.Revit.UI.UIApplication, bool> confirmPolicy = null) {
            var startTimeout = StartTimeout(parameters);
            var documentKey = DocumentKey(parameters);
            var record = AgentHost.Activity.Arrive(kind, title, reason, AgentSessions.Tracker.CurrentSession, DateTime.UtcNow);
            var namesDocument = kind != "context" && !AgentPermissions.OpensDocuments(kind);
            try {
                AgentSessions.CheckOnArrival(AgentPermissions.OpensDocuments(kind));
                refuseEarly?.Invoke();
                JToken GatedWork(Autodesk.Revit.UI.UIApplication app) {
                    AgentHost.Activity.Start(record, DateTime.UtcNow);
                    var target = namesDocument ? ResolveDocument(app, documentKey, runMode) : null;
                    var policyPromptAnswered = confirmPolicy != null && confirmPolicy(app);
                    AgentSessions.CheckOnDequeue(
                        app, target, AgentPermissions.NeedsNoSession(kind, AgentRunService.PolicyInForce(), policyPromptAnswered));
                    if (runMode.HasValue) {
                        AgentHost.RefreshConfigIfChanged();
                        AgentPermissions.CheckRun(runMode.Value, AgentRunService.ReadPolicy(), AgentRunService.ReadOnlySetByAdministrator());
                    }
                    var sinceLastCall = AgentAwarenessWatch.SinceLastCall(app);
                    JToken done;
                    try {
                        using (AgentAwarenessWatch.Awareness.Suppress())
                            done = work(app, target);
                    }
                    catch {
                        AgentAwarenessWatch.Rebaseline(app);
                        throw;
                    }
                    if (!keepChanges)
                        AgentAwarenessWatch.Reset(app);
                    var sessionEnded = AgentPermissions.OpensDocuments(kind) && AgentSessions.Tracker.State == AgentSessionState.Inactive;
                    if (sinceLastCall != null && !sessionEnded && done is JObject response)
                        response["since_last_call"] = sinceLastCall;
                    return done;
                }
                var result = RunOnMainThread(GatedWork, startTimeout, failFastOnModalDialog);
                AgentHost.Activity.Finish(record, OutcomeOf(result), DateTime.UtcNow, Describe(describe, result));
                return result;
            }
            catch (AgentException ex) {
                AgentHost.Activity.Finish(record, ex.Code, DateTime.UtcNow);
                throw;
            }
            catch (Exception) {
                AgentHost.Activity.Finish(record, "internal_error", DateTime.UtcNow);
                throw;
            }
        }

        /// <summary>
        /// Runs work on the Revit main thread and waits for it, outside the session gate. A request
        /// made in-process already runs there and executes the work directly.
        /// </summary>
        /// <remarks>
        /// Invariant: only <see cref="InvokeOnMainThread"/> and the recording requests call this.
        /// Starting or stopping a recording subscribes to Revit events, so it needs the main
        /// thread, but it reads and changes nothing in the model, so it needs no session. Whether
        /// a start is allowed at all is <see cref="AgentRecorder"/>'s own consent.
        /// </remarks>
        private static JToken RunOnMainThread(
            Func<Autodesk.Revit.UI.UIApplication, JToken> work, TimeSpan startTimeout, bool failFastOnModalDialog = false) {
            var inline = AgentHost.InlineApplication;
            if (inline != null)
                return work(inline);
            var dispatcher = AgentHost.Dispatcher
                ?? throw new AgentException("host_not_ready", "The agent host is not started.");
            return dispatcher.Invoke(app => {
                AgentHost.RefreshConfigIfChanged();
                RequireEnabled();
                return work(app);
            }, startTimeout, failFastOnModalDialog);
        }

        /// <exception cref="AgentException"><c>invalid_params</c> when <c>start_timeout_s</c> is out of range.</exception>
        private static TimeSpan StartTimeout(JObject parameters) {
            var seconds = AgentParams.Get<double?>(parameters, "start_timeout_s");
            if (!seconds.HasValue)
                return DefaultStartTimeout;
            if (double.IsNaN(seconds.Value) || seconds.Value <= 0 || seconds.Value > MaxStartTimeoutSeconds)
                throw new AgentException("invalid_params",
                    $"'start_timeout_s' must be more than 0 and at most {MaxStartTimeoutSeconds}.");
            return TimeSpan.FromSeconds(seconds.Value);
        }

        /// <exception cref="AgentException"><c>invalid_params</c> when <c>document</c> isn't a key.</exception>
        private static string DocumentKey(JObject parameters) {
            var token = parameters["document"];
            if (token == null || token.Type == JTokenType.Null)
                return null;
            if (token.Type != JTokenType.String || string.IsNullOrWhiteSpace(token.Value<string>()))
                throw new AgentException("invalid_params", "'document' must be a document key from get_context, such as 'doc-3f9a1c27b4e0-1'.");
            return token.Value<string>();
        }

        /// <summary>
        /// The document a request names by key, or the active document when it names none, as a
        /// request from the CLI may. Null for a query run that names
        /// <see cref="AgentDocumentBinding.NoDocumentKey"/>.
        /// </summary>
        /// <exception cref="AgentException">
        /// <c>unknown_document</c> when no open document has the key; <c>invalid_params</c> for a
        /// query run that names <see cref="AgentDocumentBinding.NoDocumentKey"/> while a document is
        /// open.
        /// </exception>
        private static Document ResolveDocument(Autodesk.Revit.UI.UIApplication app, string key, AgentRunMode? runMode) {
            if (key == null)
                return app.ActiveUIDocument?.Document;
            if (AgentDocumentBinding.IsNoDocument(key, runMode, () => app.Application.Documents.Cast<Document>().Any(open => !open.IsLinked)))
                return null;
            return AgentDocuments.Keys.Find(key) ?? throw UnknownDocument(app, key);
        }

        /// <summary>
        /// The refusal for a <c>document</c> that is no open document's key. When it is the title
        /// or path of exactly one open document, the message gives that document's key, so the
        /// caller can send the key instead; a title or path never selects a document itself.
        /// A path names only a document in the session, or in the one that starts automatically
        /// with the next request, so a guessed path can't confirm that another model
        /// is open.
        /// </summary>
        private static AgentException UnknownDocument(Autodesk.Revit.UI.UIApplication app, string key) {
            var open = app.Application.Documents.Cast<Document>()
                .Where(document => !document.IsLinked)
                .Select(document => (
                    Key: AgentDocuments.Keys.KeyOf(document),
                    Title: document.Title,
                    Path: AgentSessions.CoversOnceStarted(document) ? document.PathName : null));
            var named = AgentDocumentBinding.Named(key, open);
            return new AgentException("unknown_document", named.HasValue
                ? $"'{key}' isn't a document key; requests name documents by key. '{named.Value.Title}' has the key '{named.Value.Key}'."
                : $"No open document has the key '{key}': it was closed, or the key is wrong. "
                    + "Call get_context for the keys of the open documents.");
        }

        /// <remarks>
        /// The log's summary is a convenience; failing to build it must never fail the request.
        /// </remarks>
        private static JObject Describe(Func<JToken, JObject> describe, JToken result) {
            if (describe == null)
                return null;
            try {
                return describe(result);
            }
            catch (Exception ex) {
                logger.Debug("Could not summarize an agent request for the panel: {0}", ex.Message);
                return null;
            }
        }

        /// <summary>
        /// How a request ended, as the agent panel shows it: <c>ok</c>, <c>committed</c>,
        /// <c>rejected</c>, or the error type of a run that failed.
        /// </summary>
        private static string OutcomeOf(JToken result) {
            if (!(result is JObject response) || response["decision"] == null)
                return "ok";
            switch (response.Value<string>("status")) {
                case "error":
                    return (response["error"] as JObject)?.Value<string>("type") ?? "error";
                case "rejected":
                    return "rejected";
                default:
                    return response.Value<string>("decision") == "committed" ? "committed" : "ok";
            }
        }

        private static string Success(JToken id, JToken result) {
            return new JObject {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["result"] = result,
            }.ToString(Formatting.None);
        }

        private static string Failure(JToken id, int code, string message, string type, JObject details = null) {
            var data = new JObject { ["type"] = type };
            if (details != null)
                foreach (var property in details.Properties())
                    data[property.Name] = property.Value;
            return new JObject {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["error"] = new JObject {
                    ["code"] = code,
                    ["message"] = message,
                    ["data"] = data,
                },
            }.ToString(Formatting.None);
        }
    }
}
