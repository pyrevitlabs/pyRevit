using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

using pyRevitLabs.Common;
using pyRevitLabs.Json;
using pyRevitLabs.Json.Linq;
using pyRevitLabs.NLog;
using pyRevitLabs.PyRevit;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>
    /// Executes one agent <c>run</c> request end to end on the Revit main thread: guard,
    /// script, decision (roll back, ask, commit), and the run folder record.
    /// </summary>
    /// <remarks>
    /// Invariants:
    /// <list type="bullet">
    /// <item>A query or dry run rolls the model back. Where Revit can't, as after it borrowed
    /// elements from a central model, the run reports <c>rollback_incomplete</c>.</item>
    /// <item>A modify run changes the model only after the user approves it in Revit, unless the
    /// <c>[agent] policy</c> is <c>auto</c>, the user's explicit opt-in to skip the prompt.</item>
    /// <item>The policy is read before the script starts and again after it finishes, and the
    /// stricter of the two (<c>readonly</c> over <c>ask</c> over <c>auto</c>) decides. A switch
    /// to <c>readonly</c> while a run was queued or running still stops its commit, and a script
    /// that rewrites the policy can't loosen it for its own run.</item>
    /// <item>A looser policy than the one in force applies only after the user confirms it in
    /// Revit, so a script that rewrites the policy can't loosen it for later runs either. Only
    /// a modify run and a request to create or open a document ask; a query or dry run never waits on
    /// the prompt.</item>
    /// <item>A script error always rolls back.</item>
    /// <item><c>[agent] reckless</c> is read once before the script starts and only turns off
    /// the Python runner's in-script checks (timeout, per-line transaction tracking). Every
    /// guarantee in this list still holds for a reckless run, which the response marks with
    /// <c>"reckless": true</c>. Turning it on applies only after the user confirms it in Revit,
    /// like a looser policy, so a script that rewrites the config can't make later runs
    /// reckless. Unlike the policy prompt, any run mode asks, since reckless also affects
    /// queries and dry runs.</item>
    /// <item>A run works in the document its request names: the script's <c>doc</c>. Its
    /// <c>uidoc</c> is set only when that document is the active one.</item>
    /// <item>A modify run may also change the session's other documents. When it is kept, each
    /// changed document keeps its changes as one undo entry; Revit can't keep several documents
    /// at once, so one that fails to keep after others were kept is rolled back and the run
    /// reports <c>partially_committed</c>. A query or dry run rolls back every document.</item>
    /// <item>A run that changes a document outside the session is rolled back and pauses the
    /// session, if one is open, whatever its mode, the policy or any other error; when nothing
    /// else failed, it fails with <c>other_document_modified</c>.</item>
    /// <item>A modify run requires a document. Query and dry-run requests with no document
    /// remain subject to their individual operation restrictions.</item>
    /// <item>Documents a modify run opened or created stay open when it is committed or changes
    /// nothing: they join the session as the agent's, are listed in <c>opened_documents</c> with
    /// their keys, and are closed without saving when the session ends. After any other run,
    /// background ones are closed without saving and listed in <c>closed_documents</c>; see
    /// <see cref="AgentRunDecision.KeepsOpenedDocuments"/>. The guard blocks their save and
    /// save-as operations while the run is active.</item>
    /// <item>A host error reports <c>committed</c> only when the change set was already kept,
    /// and <c>rollback_incomplete</c> when its rollback failed.</item>
    /// </list>
    /// The host attempts to write <c>script.py</c>, <c>request.json</c> and <c>response.json</c>
    /// under <c>%APPDATA%\pyRevit\agent\runs\</c>; both JSON records carry the session id, the
    /// title of the document the request names, and the caller fields of
    /// <see cref="AgentRunRequest.AddCaller"/>; <c>response.json</c> adds <c>started_utc</c> and
    /// <c>finished_utc</c>. A failure to persist an outcome never changes an already-final
    /// model decision.
    /// </remarks>
    internal static class AgentRunService {
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();
        private static readonly Encoding Utf8 = new UTF8Encoding(false);

        private const int MaxResultChars = 256 * 1024;
        private const int MaxOutputChars = 64 * 1024;
        private const int MaxChangeSamples = 50;
        private const string ExportDirName = "exports";

        internal static AgentPolicy ReadPolicy() {
            var policy = PyRevitConfigs.GetAgentPolicy();
            if (policy == PyRevitConsts.ConfigsAgentPolicyReadOnly)
                return AgentPolicy.ReadOnly;
            return policy == PyRevitConsts.ConfigsAgentPolicyAuto ? AgentPolicy.Auto : AgentPolicy.Ask;
        }

        /// <summary>
        /// The configured policy, for a refusal on the main thread. A stricter one is also recorded as
        /// in force, so loosening it later needs the user's confirmation.
        /// </summary>
        /// <remarks>
        /// Returns the configured policy, not the one in force: a run whose config is looser than
        /// that must pass, to reach the prompt that loosens it.
        /// </remarks>
        internal static AgentPolicy RecordConfiguredPolicy() {
            var configured = ReadPolicy();
            policyInForce.Tighten(configured);
            return configured;
        }

        /// <summary>
        /// Whether an administrator capped the policy at <c>readonly</c>, so a refusal can say so.
        /// </summary>
        internal static bool ReadOnlySetByAdministrator() {
            return PyRevitConfigs.GetAgentPolicyCeiling() == PyRevitConsts.ConfigsAgentPolicyReadOnly;
        }

        private static readonly AgentPolicyInForce policyInForce = new AgentPolicyInForce();

        /// <summary>
        /// The policy the next run starts under unless the user confirms a looser one; never
        /// prompts. Main thread only.
        /// </summary>
        /// <remarks>
        /// Records a stricter configured policy, like every other place the host acts on one,
        /// so a policy reported as in force can't be loosened later without confirmation.
        /// </remarks>
        internal static string PolicyNameInForce() {
            return AgentApproval.Name(PolicyInForce());
        }

        internal static AgentPolicy PolicyInForce() {
            return policyInForce.Tighten(ReadPolicy());
        }

        /// <summary>
        /// Asks the user to confirm a configured policy looser than the one in force, as a modify run does,
        /// unless they already declined it. Main thread only.
        /// </summary>
        /// <returns>Whether the user was asked, whatever they answered.</returns>
        /// <exception cref="AgentException">
        /// The not-run refusal when the caller disconnected, before or while the prompt was up; a prompt closed
        /// for that reason isn't recorded as a No. After a prompt, also what <see cref="RecheckAfterPrompt"/> refuses.
        /// </exception>
        internal static bool ConfirmLooserPolicy(UIApplication app, CancellationToken callerGone) {
            AgentHost.RefreshConfigIfChanged();
            return AgentRunStart.ConfirmPolicy(
                policyInForce, ReadPolicy(),
                (inForce, configured) => {
                    using (AgentHost.Activity.BeginApproval())
                        return AgentApproval.ConfirmLoosening(app.MainWindowHandle, inForce, configured, callerGone);
                },
                () => RecheckAfterPrompt(callerGone, sessionNotNeeded: true)).Asked;
        }

        private static readonly AgentRecklessInForce recklessInForce = new AgentRecklessInForce();

        /// <summary>
        /// Whether the next run is reckless unless the user confirms turning it on; never
        /// prompts. Main thread only.
        /// </summary>
        internal static bool RecklessInForce() {
            return recklessInForce.Tighten(PyRevitConfigs.GetAgentReckless());
        }

        private static AgentRunVerdict CarryOut(
            UIApplication app, AgentRunVerdict verdict, AgentRunGuard guard, AgentScriptContext context, Document doc, UIDocument uidoc,
            AgentRunRequest request, string runId, string runDir, string sessionId, int exitCode, JObject changes,
            AgentTabHighlight.Lease highlight, AgentRunTimings timings) {
            switch (verdict) {
                case AgentRunVerdict.TransactionLeftOpen:
                    SetErrorIfMissing(context, "transaction_left_open",
                        "The script left a transaction open. Commit or roll back every transaction it starts.");
                    RollBackLeftOpenRun(guard, context, doc, runId);
                    return verdict;
                case AgentRunVerdict.ScriptFailed:
                    SetErrorIfMissing(context, "engine_error",
                        "The script engine failed with exit code " + exitCode + ". Check the pyRevit log.");
                    guard.RollBack();
                    return verdict;
                case AgentRunVerdict.OtherDocumentChanged:
                    context.SetError("other_document_modified",
                        "The script changed an open document outside the agent session. Agent runs may change "
                        + "only the session's documents. See 'changes.other_documents' for rollback and discard outcomes.",
                        null);
                    guard.RollBack();
                    return verdict;
                case AgentRunVerdict.NoDocument:
                    return verdict;
                case AgentRunVerdict.QueryModifiedModel:
                    guard.RollBack();
                    context.SetError("query_modified_model",
                        guard.NotRolledBack.Count > 0
                            ? "A query run changed the model and the host could not roll the changes back, so they may remain in "
                                + Titles(guard.NotRolledBack) + ". " + RecoveryAdvice(guard.NotRolledBack)
                                + " Use mode 'dry_run' or 'modify' for changes."
                            : "A query run changed the model; " + RolledBackClaim(guard, "the changes were rolled back") + ". Use mode 'dry_run' or 'modify'.",
                        null);
                    return verdict;
                case AgentRunVerdict.PolicyReadOnly:
                    try {
                        guard.RollBack();
                    }
                    finally {
                        context.SetError("policy_readonly",
                            guard.NotRolledBack.Count > 0
                                ? "The pyRevit agent policy changed to 'readonly' during the run and the host could not roll its changes back, so they may remain in "
                                    + Titles(guard.NotRolledBack) + ". " + RecoveryAdvice(guard.NotRolledBack)
                                : "The pyRevit agent policy changed to 'readonly' during the run; " + RolledBackClaim(guard, "its changes were rolled back") + ".",
                            null);
                    }
                    return verdict;
                case AgentRunVerdict.AutoCommit:
                    Commit(guard, doc, request, runId);
                    return verdict;
                case AgentRunVerdict.AskUser:
                    timings.Lap("decide");
                    AgentPendingRecord.Write(request, runId, runDir, sessionId, doc?.Title);
                    AgentHost.AwaitTabApproval(highlight);
                    AgentApprovalAnswer answer;
                    using (AgentHost.Activity.BeginApproval())
                        answer = AgentApproval.Ask(
                            app.MainWindowHandle, uidoc, doc, request.Title, guard.Changes, changes,
                            guard.ChangedSessionDocuments.Select(other => other.Describe()).ToList(), guard.Failures,
                            guard.MayHaveBorrowed, request.CallerGone);
                    timings.Lap("approval");
                    if (answer == AgentApprovalAnswer.Approved) {
                        Commit(guard, doc, request, runId);
                        return AgentRunVerdict.UserApproved;
                    }
                    guard.RollBack();
                    return answer == AgentApprovalAnswer.CallerGone
                        ? AgentRunVerdict.DiscardedCallerGone
                        : AgentRunVerdict.UserDiscarded;
                default:
                    guard.RollBack();
                    return verdict;
            }
        }

        private static string PartialCommitMessage(Document doc, AgentRunGuard guard, IList<AgentOtherDocument> notKept) {
            var kept = new List<string>();
            if (doc != null && !guard.Changes.IsEmpty)
                kept.Add("'" + doc.Title + "'");
            kept.AddRange(guard.ChangedSessionDocuments.Where(other => other.Kept).Select(other => "'" + other.Title + "'"));
            var lost = string.Join("; ", notKept.Select(other => $"'{other.Title}' ({other.KeepError})"));
            var unreverted = guard.NotRolledBack;
            return $"Revit kept the run's changes in {(kept.Count == 0 ? "no document" : string.Join(", ", kept))} but not in {lost}. "
                + (unreverted.Count == 0
                    ? "Those were rolled back: check them before running again, and redo only their part."
                    : $"Changes may remain in {Titles(unreverted)}, so check the documents before running again.");
        }

        /// <summary>
        /// Rolls back a run whose script left a transaction open, and adds the reason to the
        /// run's error when the rollback fails.
        /// </summary>
        /// <remarks>
        /// Revit may refuse to roll back the group while an inner transaction is still open or
        /// pending. That refusal must not become a <c>host_error</c>: the error keeps its type and
        /// gains the reason, and <c>decision</c> becomes <c>rollback_incomplete</c> from
        /// <see cref="AgentRunGuard.RollbackFailed"/>. The host never holds or finishes the
        /// script's own transactions.
        /// </remarks>
        private static void RollBackLeftOpenRun(AgentRunGuard guard, AgentScriptContext context, Document doc, string runId) {
            try {
                guard.RollBack();
            }
            catch (Exception ex) {
                logger.Error(ex, "Agent run {0}: rolling back a run that left a transaction open failed", runId);
                if (!guard.RollbackFailed)
                    guard.CleanupFailures.Add("Rolling back another document failed: " + ex.Message);
            }
            if (guard.RollbackFailed)
                context.SetError(
                    context.ErrorType,
                    context.ErrorMessage + " The host could not roll back the run either, so its changes may remain "
                        + $"in '{doc?.Title}': " + guard.RollbackFailureReason,
                    context.ErrorTraceback);
        }

        private static string RolledBackClaim(AgentRunGuard guard, string confirmed) {
            return guard.RollbackUnverifiedTitles.Count == 0
                ? confirmed
                : "the host asked Revit to roll them back but could not verify it in "
                    + string.Join(", ", guard.RollbackUnverifiedTitles.Select(title => "'" + title + "'"))
                    + ", so check the model";
        }

        private static string Titles(IEnumerable<Document> documents) {
            return string.Join(", ", documents.Select(document => $"'{document?.Title}'"));
        }

        private static string RecoveryAdvice(IEnumerable<Document> documents) {
            return documents.Any(AgentRunGuard.BorrowsFromCentral)
                ? "Revit may have cleared its undo history, so ask the user to close the model without saving "
                    + "or synchronizing it, and to relinquish the elements the run borrowed."
                : "Ask the user to undo them in Revit or close the document without saving.";
        }

        private static void Commit(AgentRunGuard guard, Document doc, AgentRunRequest request, string runId) {
            guard.Assimilate();
            AgentCommitSentinel.Remember(doc, runId, request.Title, guard.Changes.Added);
        }

        /// <remarks>
        /// The session is locked for the whole run, approval prompt included: the script can pause
        /// or end it, but can't start, resume or stop requiring one.
        /// Invariant: runs never nest. A script that calls <see cref="AgentHost.HandleRequest"/>
        /// would otherwise start a run inside its own guard, whose rollback undoes a change the
        /// inner run reports as kept.
        /// </remarks>
        /// <param name="doc">The document the request names, or null when it names none and none is active.</param>
        public static JToken Execute(UIApplication app, Document doc, AgentRunRequest request) {
            if (runInProgress)
                throw new AgentException("nested_run", "An agent run can't start from inside another agent run.");
            runInProgress = true;
            try {
                using (AgentSessions.Tracker.BeginRun())
                    return ExecuteRun(app, doc, request);
            }
            finally {
                runInProgress = false;
            }
        }

        private static bool runInProgress;

        private static void RequireCaller(CancellationToken callerGone) {
            if (callerGone.IsCancellationRequested)
                throw AgentException.NotRun("The caller disconnected before the request started.");
        }

        /// <summary>
        /// Repeats the checks a request passed before Revit asked the user something, since the config,
        /// an administrator pin, the session and the caller can all change during a prompt. It is
        /// also a run's first gate, then with no caller to check. Main thread only.
        /// </summary>
        /// <param name="sessionNotNeeded">See <see cref="AgentSessions.CheckOnArrival"/>.</param>
        /// <returns>The policy in force.</returns>
        /// <exception cref="AgentException">
        /// The not-run refusal when the caller is gone, <c>agent_disabled</c>, <c>disabled_by_admin</c>,
        /// or a refusal of <see cref="AgentSessions.CheckOnArrival"/>.
        /// </exception>
        internal static AgentPolicy RecheckAfterPrompt(CancellationToken callerGone, bool sessionNotNeeded = false) {
            AgentHost.RefreshConfigIfChanged();
            return AgentRunStart.Recheck(policyInForce, recklessInForce, ReadPolicy, PyRevitConfigs.GetAgentReckless, () => {
                RequireCaller(callerGone);
                AgentRequestHandler.RequireEnabled();
                AgentHost.ApplyAdminStartPins();
                AgentSessions.CheckOnArrival(sessionNotNeeded);
            });
        }

        /// <summary>
        /// The gate a run passes when it starts and again after each prompt that comes before the script.
        /// </summary>
        /// <remarks>
        /// Important: a run whose caller left while it was queued still runs, because the client can
        /// fetch it by its request id. Only a prompt makes the caller count.
        /// </remarks>
        private static AgentPolicy PassGate(AgentRunRequest request, bool afterPrompt) {
            var policy = RecheckAfterPrompt(afterPrompt ? request.CallerGone : CancellationToken.None);
            AgentRunRequest.RequireEngineAllowed(request.Engine);
            return policy;
        }

        private static JToken ExecuteRun(UIApplication app, Document doc, AgentRunRequest request) {
            var timings = new AgentRunTimings((Stopwatch.GetTimestamp() - request.ReceivedTimestamp) * 1000.0 / Stopwatch.Frequency);
            var uidoc = AgentDocuments.ActiveUIDocumentFor(app, doc);
            if (doc == null && request.Mode == AgentRunMode.Modify)
                throw new AgentException("no_active_document", "A modify run needs a document: name one, or open one in Revit.");
            if (doc != null && doc.IsReadOnly && request.Mode != AgentRunMode.Query)
                throw new AgentException("document_read_only", $"'{doc.Title}' is read-only.");
            if (doc != null && doc.IsModifiable)
                throw AgentException.NotRun($"Another transaction is open in '{doc.Title}'.");

            var (policyAtStart, reckless) = AgentRunStart.Settle(
                request.Mode, policyInForce, recklessInForce, ReadPolicy, PyRevitConfigs.GetAgentReckless, ReadOnlySetByAdministrator,
                afterPrompt => PassGate(request, afterPrompt),
                (inForce, configured) => {
                    using (AgentHost.Activity.BeginApproval())
                        return AgentApproval.ConfirmLoosening(app.MainWindowHandle, inForce, configured, request.CallerGone);
                },
                () => {
                    RequireCaller(request.CallerGone);
                    return AgentApproval.ConfirmReckless(app.MainWindowHandle);
                });
            request.Admitted = true;

            request.RevitUser = app.Application.Username;
            var highlight = AgentHost.BeginTabHighlight(app, doc, request.Title);
            try {
                var runId = Guid.NewGuid().ToString("N").Substring(0, 12);
                var runDir = AgentPaths.CreateRunDir(runId);
                var sessionId = AgentSessions.Tracker.SessionId;
                WriteRequestRecord(runDir, request, sessionId, doc?.Title);
                var exportDir = Directory.CreateDirectory(Path.Combine(runDir, ExportDirName)).FullName;

                var warnings = new JArray();
                var lostBefore = doc == null ? null : AgentCommitSentinel.Check(doc, afterRollback: false);
                if (lostBefore != null)
                    warnings.Add(lostBefore);

                var stopwatch = Stopwatch.StartNew();
                var context = new AgentScriptContext(app, runId, request.ModeName, request.Script, request.InputsJson, request.Workspace, request.TimeoutSeconds, reckless) {
                    Timings = timings,
                    Document = doc,
                    UIDocument = uidoc,
                    ExportDir = exportDir + Path.DirectorySeparatorChar,
                };
                var response = new JObject {
                    ["run_id"] = runId,
                    ["run_dir"] = runDir,
                    ["request_id"] = request.RequestId,
                    ["mode"] = request.ModeName,
                    ["title"] = request.Title,
                    ["reason"] = request.Reason,
                    ["session_id"] = sessionId,
                    ["document"] = doc?.Title,
                    ["document_key"] = doc == null ? null : AgentDocuments.Keys.KeyOf(doc),
                    ["document_path"] = string.IsNullOrEmpty(doc?.PathName) ? null : doc.PathName,
                };
                request.AddCaller(response);
                response["started_utc"] = AgentRunRequest.UtcText(DateTime.UtcNow);

                timings.Lap("prepare");
                AgentRunVerdict? finalVerdict = null;
                var guard = new AgentRunGuard(app, doc, AgentSessions.IsInSession, exportDir);
                using (guard) {
                    try {
                        guard.Arm("Agent: " + request.Title);
                        timings.Lap("guard_arm");
                        int exitCode;
                        using (AgentSessions.Tracker.BeginScript())
                        using (reckless ? null : AgentHost.Dispatcher?.BeginScript(TimeSpan.FromSeconds(request.TimeoutSeconds), runId, request.RequestId))
                            exitCode = AgentScriptRunner.Execute(context, request, runDir, AgentHost.SearchPaths);
                        timings.Lap("engine");

                        var transactionLeftOpen = (doc != null && doc.IsModifiable) || guard.LeftTransactionOpenInOtherDocument;
                        if (guard.ErrorRollbacks > 0 && !context.HasError)
                            context.SetError(
                                "revit_failure",
                                $"Revit rolled back {guard.ErrorRollbacks} transaction(s) because of errors: "
                                + $"{guard.FirstErrorDescription} See 'failures' for every message. Fix the cause "
                                + "(for example an opening wider than its host wall) and run again.",
                                null);
                        if (request.Mode != AgentRunMode.Query && guard.HandlerErrors.Count > 0)
                            SetErrorIfMissing(context, "handler_error",
                                "An event handler failed during the run, so the run was rolled back: " + guard.HandlerErrors[0]);
                        var changes = doc != null ? guard.Changes.Describe(doc, MaxChangeSamples) : guard.Changes.Summarize();
                        var otherDocuments = guard.DescribeOtherDocuments();
                        if (otherDocuments.Count > 0)
                            changes["other_documents"] = otherDocuments;
                        timings.Lap("changes");
                        AgentHost.RefreshConfigIfChanged();
                        var verdict = AgentRunDecision.Decide(new AgentRunFacts {
                            Mode = request.Mode,
                            HasDocument = doc != null,
                            TransactionLeftOpen = transactionLeftOpen,
                            ScriptFailed = context.HasError || exitCode != ScriptExecutorResultCodes.Succeeded,
                            ChangedOtherOpenDocument = guard.ChangedOtherOpenDocument,
                            HasChanges = guard.HasChanges,
                            Policy = AgentRunDecision.Stricter(policyAtStart, policyInForce.Tighten(ReadPolicy())),
                        });
                        timings.Lap("decide");
                        verdict = CarryOut(
                            app, verdict, guard, context, doc, uidoc, request, runId, runDir, sessionId, exitCode, changes, highlight,
                            timings);
                        finalVerdict = verdict;
                        timings.Lap("guard_release");

                        var approval = AgentRunDecision.Approval(verdict);
                        if (approval != null)
                            response["approval"] = approval;
                        response["status"] = AgentRunDecision.Status(verdict);
                        response["decision"] = AgentRunDecision.Decision(verdict, context.Started);
                        var notKept = guard.NotKept;
                        if (notKept.Count > 0) {
                            response["status"] = "error";
                            response["decision"] = "partially_committed";
                            context.SetError("partial_commit", PartialCommitMessage(doc, guard, notKept), null);
                        }
                        response["exit_code"] = exitCode;
                        response["changes"] = changes;
                        response["failures"] = guard.Failures;
                        response["dialogs"] = guard.Dialogs;
                        response["blocked"] = guard.Blocked;
                    }
                    catch (Exception ex) {
                        logger.Error(ex, "Agent run {0} failed in the host", runId);
                        context.SetError("host_error", ex.Message, ex.ToString());
                        response["status"] = "error";
                        response["decision"] = AgentRunDecision.AfterHostError(guard.Committed, context.Started);
                        response["failures"] = guard.Failures;
                        response["dialogs"] = guard.Dialogs;
                        response["blocked"] = guard.Blocked;
                    }
                }
                timings.Lap("guard_release");
                if (guard.RollbackFailed) {
                    response["status"] = "error";
                    response["decision"] = "rollback_incomplete";
                    response["rollback_failure"] = guard.RollbackFailureReason;
                    if (!guard.HasUnrevertedOtherDocumentChanges)
                        warnings.Add($"Changes may remain in {Titles(guard.NotRolledBack)}. " + RecoveryAdvice(guard.NotRolledBack));
                    SetErrorIfMissing(context, "rollback_incomplete",
                        $"The host could not roll back the run, so its changes may remain in {Titles(guard.NotRolledBack)}. "
                        + RecoveryAdvice(guard.NotRolledBack));
                }

                if (doc != null && context.Started && response.Value<string>("decision") != "committed"
                    && (!guard.RollbackFailed || !guard.Changes.LeavesTracesAfterRollback(doc))) {
                    var lostByRollback = AgentCommitSentinel.Check(doc, afterRollback: true);
                    if (lostByRollback != null) {
                        logger.Error("Agent run {0}: {1}", runId, lostByRollback);
                        warnings.Add(lostByRollback);
                    }
                }
                try {
                    var kept = finalVerdict.HasValue && AgentRunDecision.KeepsOpenedDocuments(request.Mode, finalVerdict.Value)
                        ? AgentSessions.AdoptOpenedDocuments(AgentDocuments.OpenedSince(app.Application, guard.OpenAtStart))
                        : null;
                    response["opened_documents"] = kept ?? new JArray();
                    if (kept != null) {
                        response["closed_documents"] = new JArray();
                        response["unclosed_documents"] = new JArray();
                    }
                    else {
                        var leftovers = AgentDocuments.CloseLeftovers(app.Application, guard.OpenAtStart);
                        response["closed_documents"] = leftovers["closed"];
                        response["unclosed_documents"] = leftovers["failed"];
                        if (((JArray)leftovers["failed"]).Count > 0)
                            warnings.Add("Could not close background documents the run left open: "
                                + string.Join(", ", leftovers["failed"].Values<string>()));
                    }
                }
                catch (Exception ex) {
                    logger.Warn("Agent run {0}: closing leftover documents failed: {1}", runId, ex.Message);
                    warnings.Add("Closing leftover documents failed: " + ex.Message);
                }
                if (guard.ChangedOtherOpenDocument) {
                    var changedTitles = guard.ChangedOtherOpenDocumentTitles;
                    if (AgentSessions.PauseForOtherDocument(changedTitles))
                        warnings.Add("The script changed an open document outside the session (" + string.Join(", ", changedTitles)
                            + "), so the agent session is paused until the user resumes it in Revit.");
                }
                var finalOtherDocuments = guard.DescribeOtherDocuments();
                foreach (var failure in guard.CleanupFailures)
                    warnings.Add("Guard cleanup failed: " + failure);
                foreach (var error in guard.HandlerErrors)
                    warnings.Add("An event handler failed during the run; the host caught the error so Revit stays open: " + error);
                if (guard.RollbackUnverifiedTitles.Count > 0)
                    warnings.Add("Revit refused the host's rollback check in " + string.Join(", ", guard.RollbackUnverifiedTitles.Select(title => "'" + title + "'"))
                        + ", so a rollback of a modification there is not verified. Check the model before relying on it.");
                try {
                    var exports = AgentExportCollector.Collect(exportDir);
                    if (exports.Length > 0)
                        response["exports"] = new JArray(exports);
                }
                catch (Exception ex) {
                    warnings.Add("Listing the run's exports failed: " + ex.Message);
                }
                var blockedExplanation = guard.DescribeBlockedOperations();
                if (blockedExplanation != null)
                    warnings.Add(blockedExplanation);
                if (finalOtherDocuments.Count > 0) {
                    var changes = response["changes"] as JObject;
                    if (changes == null) {
                        changes = new JObject();
                        response["changes"] = changes;
                    }
                    changes["other_documents"] = finalOtherDocuments;
                }
                if (guard.HasUnrevertedOtherDocumentChanges) {
                    response["status"] = "error";
                    response["decision"] = "rollback_incomplete";
                    if (response["rollback_failure"] == null)
                        response["rollback_failure"] = "Revit did not undo the run's changes in "
                            + Titles(guard.NotRolledBack) + ".";
                    warnings.Add("Changes remain in another open document. " + RecoveryAdvice(guard.NotRolledBack)
                        + " See 'changes.other_documents' for the documents that were not reverted.");
                    SetErrorIfMissing(context, "rollback_incomplete",
                        $"The host could not revert changes in {Titles(guard.NotRolledBack)}. "
                        + RecoveryAdvice(guard.NotRolledBack));
                }
                foreach (var change in guard.DescribeChangesOnOpen())
                    warnings.Add(change);
                response["warnings"] = warnings;
                timings.Lap("cleanup");

                AddScriptOutcome(response, context, runDir, request.Engine == AgentEngine.CPython ? "cpython" : "ironpython", warnings);
                response["elapsed_ms"] = stopwatch.ElapsedMilliseconds;
                timings.Lap("outcome");
                if (reckless)
                    response["reckless"] = true;
                response["timings_ms"] = timings.ToJson();
                response["finished_utc"] = AgentRunRequest.UtcText(DateTime.UtcNow);
                logger.Debug("[PERF] agent run {0} ({1}, {2}): {3}", runId, request.ModeName, response["engine"]?["implementation"], timings.Describe());

                try {
                    File.WriteAllText(Path.Combine(runDir, "response.json"), response.ToString(Formatting.Indented), Utf8);
                }
                catch (Exception ex) {
                    logger.Warn("Could not write agent run record: {0}", ex.Message);
                    warnings.Add("Could not write the agent run record: " + ex.Message);
                    response["record_written"] = false;
                }

                AgentRecorder.RecordAgentRun(response);
                return response;
            }
            finally {
                AgentHost.EndTabHighlight(highlight);
            }
        }

        private static void WriteRequestRecord(string runDir, AgentRunRequest request, string sessionId, string document) {
            var record = request.ToJson();
            record["session_id"] = sessionId;
            record["document"] = document;
            File.WriteAllText(Path.Combine(runDir, "script.py"), request.Script, Utf8);
            File.WriteAllText(Path.Combine(runDir, "request.json"), record.ToString(Formatting.Indented), Utf8);
        }

        /// <summary>
        /// Leaves a run folder for a request the host refused before running any of it, such as
        /// <c>revit_busy</c>, with
        /// <c>status</c> and <c>decision</c> <c>not_run</c>, and adds its <c>run_id</c> and
        /// <c>run_dir</c> to <paramref name="refusal"/>.
        /// </summary>
        /// <remarks>
        /// Without it a refused request leaves no trace, so a caller that got no answer can not tell
        /// a request that never ran from one still queued. Best effort: a failure to write the
        /// record only means the error carries no <c>run_id</c>.
        /// </remarks>
        public static void RecordNotRun(AgentRunRequest request, AgentException refusal) {
            try {
                var runId = Guid.NewGuid().ToString("N").Substring(0, 12);
                var runDir = AgentPaths.CreateRunDir(runId);
                var sessionId = AgentSessions.Tracker.SessionId;
                WriteRequestRecord(runDir, request, sessionId, null);
                var record = new JObject {
                    ["run_id"] = runId,
                    ["run_dir"] = runDir,
                    ["request_id"] = request.RequestId,
                    ["mode"] = request.ModeName,
                    ["title"] = request.Title,
                    ["reason"] = request.Reason,
                    ["session_id"] = sessionId,
                    ["status"] = "not_run",
                    ["decision"] = "not_run",
                    ["error"] = new JObject { ["type"] = refusal.Code, ["message"] = refusal.Message },
                };
                request.AddCaller(record);
                record["finished_utc"] = AgentRunRequest.UtcText(DateTime.UtcNow);
                File.WriteAllText(Path.Combine(runDir, "response.json"), record.ToString(Formatting.Indented), Utf8);
                refusal.Details["run_id"] = runId;
                refusal.Details["run_dir"] = runDir;
            }
            catch (Exception ex) {
                logger.Warn("Could not write the record of a refused agent request: {0}", ex.Message);
            }
        }

        private static void SetErrorIfMissing(AgentScriptContext context, string type, string message) {
            if (!context.HasError)
                context.SetError(type, message, null);
        }

        private static void AddScriptOutcome(
            JObject response, AgentScriptContext context, string runDir, string requestedEngine, JArray warnings) {
            var output = context.Output ?? string.Empty;
            response["output_truncated"] = context.OutputGapAt.HasValue || output.Length > MaxOutputChars;
            response["output"] = AgentTextCut.MarkGapAndKeepEnds(output, context.OutputGapAt, MaxOutputChars);

            response["result"] = null;
            response["result_truncated"] = false;
            if (context.ResultJson != null) {
                try {
                    if (context.ResultJson.Length > MaxResultChars) {
                        var resultPath = Path.Combine(runDir, "result.json");
                        AgentAtomicFile.WriteAllText(resultPath, context.ResultJson, Utf8);
                        response["result_truncated"] = true;
                        response["result_path"] = resultPath;
                    }
                    else {
                        response["result"] = JsonText.Parse(context.ResultJson);
                    }
                }
                catch (Exception ex) {
                    logger.Warn("Could not record agent script result: {0}", ex.Message);
                    warnings.Add("Could not record the script result: " + ex.Message);
                    response["result"] = null;
                    response["result_truncated"] = false;
                    response.Remove("result_path");
                }
            }

            response["engine"] = new JObject {
                ["requested"] = requestedEngine,
                ["implementation"] = context.EngineImplementation,
                ["python"] = context.EnginePythonVersion,
                ["sys_version"] = context.EngineVersionText,
            };

            response["error"] = context.HasError
                ? new JObject {
                    ["type"] = context.ErrorType,
                    ["message"] = context.ErrorMessage,
                    ["traceback"] = context.ErrorTraceback,
                }
                : null;
        }
    }

    internal enum AgentApprovalAnswer {
        Approved,
        Declined,
        CallerGone,
    }

    /// <summary>
    /// Asks the user, inside Revit, whether to keep the changes of a modify run.
    /// </summary>
    /// <remarks>
    /// Runs while the run's transaction group is still open, so the changed elements are
    /// selected and temporarily isolated in the live active view while the user decides.
    /// Invariant: the preview never outlives the prompt. Isolation is switched off again
    /// before this returns, so a kept change set never leaves the view isolated.
    /// Important: the prompt is a native Windows message box, not a Revit <c>TaskDialog</c>.
    /// Revit raises <c>DialogBoxShowing</c> for a <c>TaskDialog</c>, so a handler the script
    /// subscribed could answer the prompt for the user.
    /// </remarks>
    internal static class AgentApproval {
        private const int MaxListedCategories = 15;
        private const uint YesNoQuestionDefaultNo = 0x4 | 0x20 | 0x100;
        private const int Yes = 6;

        private static readonly Logger logger = LogManager.GetCurrentClassLogger();
        private const string PromptCaption = "pyRevit Agent";
        private const string PolicyPromptCaption = "pyRevit Agent policy";
        private const string BorrowedQuestion =
            "Keep these changes? Workshared model: if the run borrowed elements from the central model, "
            + "Revit can't undo it. No then leaves the changes in the model and the elements borrowed, and "
            + "Yes may not be undoable.";

        private static string KeepQuestion(bool severalDocuments, bool mayHaveBorrowed) {
            if (mayHaveBorrowed)
                return BorrowedQuestion;
            return (severalDocuments
                    ? "Keep these changes? Yes commits them as one undoable operation in each document. "
                    : "Keep these changes? Yes commits them as a single undoable operation. ")
                + "No rolls the model back to its state before the run.";
        }

        private delegate bool EnumThreadWindowsProc(IntPtr window, IntPtr parameter);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        private static extern bool EnumThreadWindows(uint threadId, EnumThreadWindowsProc callback, IntPtr parameter);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr window, StringBuilder text, int maxCount);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int MessageBox(IntPtr owner, string text, string caption, uint type);

        /// <exception cref="AgentException">
        /// The not-run refusal when <paramref name="callerGone"/> is cancelled before the user answers; a prompt
        /// that is up then closes.
        /// </exception>
        public static bool ConfirmLoosening(
            IntPtr owner, AgentPolicy inForce, AgentPolicy configured, CancellationToken callerGone) {
            var text = string.Format(
                "The pyRevit agent policy is set to '{1}', looser than '{0}'.{2}{2}"
                + "Allow agents to work under '{1}'? No keeps '{0}' until Revit restarts or the setting changes again.",
                Name(inForce), Name(configured), Environment.NewLine);
            var answer = AskUnlessCallerGone(owner, text, callerGone, PolicyPromptCaption);
            if (answer == AgentApprovalAnswer.CallerGone)
                throw AgentException.NotRun("The caller disconnected before the user confirmed the policy.");
            return answer == AgentApprovalAnswer.Approved;
        }

        /// <summary>
        /// Asks the user whether an agent may create a document (a project or a family) from a template and open it;
        /// No is the default.
        /// </summary>
        /// <param name="joinsSession">Whether Yes also adds the document to the open agent session, so the prompt must say so.</param>
        public static AgentApprovalAnswer ConfirmNewDocument(
            IntPtr owner, string noun, string title, string template, string path, bool joinsSession, CancellationToken callerGone) {
            var text = $"An agent wants to create a new {noun}." + Environment.NewLine + Environment.NewLine
                + OperationLine(title) + "Template: " + template + Environment.NewLine + "File: " + path + Environment.NewLine + Environment.NewLine
                + JoinsSessionLine(joinsSession) + "Create and open it? No creates nothing.";
            return AskUnlessCallerGone(owner, text, callerGone);
        }

        /// <summary>
        /// Asks the user whether an agent may open an existing project or family file; No is the default.
        /// </summary>
        /// <param name="joinsSession">Whether Yes also adds the document to the open agent session, so the prompt must say so.</param>
        /// <param name="mayBeOpen">Whether the file may turn out to be open already, in which case it doesn't join.</param>
        public static AgentApprovalAnswer ConfirmOpenDocument(
            IntPtr owner, string title, string path, bool joinsSession, bool mayBeOpen, CancellationToken callerGone) {
            var text = "An agent wants to open a document." + Environment.NewLine + Environment.NewLine
                + OperationLine(title) + "File: " + path + Environment.NewLine + Environment.NewLine
                + JoinsSessionLine(joinsSession, mayBeOpen) + "Open it? No opens nothing.";
            return AskUnlessCallerGone(owner, text, callerGone);
        }

        private static string JoinsSessionLine(bool joinsSession, bool mayBeOpen = false) {
            if (!joinsSession)
                return string.Empty;
            return (mayBeOpen ? "Unless it is already open, it joins" : "It joins") + " the agent session, so agents can work in it." + Environment.NewLine;
        }

        private static string OperationLine(string title) {
            return title == null ? string.Empty : "Operation: " + title + Environment.NewLine;
        }

        public static bool ConfirmAutomaticSessions(IntPtr owner) {
            var text = "pyRevit agent sessions are set to start automatically." + Environment.NewLine + Environment.NewLine
                + "An agent's first request then starts a session on every open document, without you starting one in the "
                + "agent panel. Allow agent sessions to start automatically? No keeps them starting in the agent panel "
                + "until Revit restarts or the setting changes again.";
            return MessageBox(owner, text, "pyRevit Agent sessions", YesNoQuestionDefaultNo) == Yes;
        }

        public static bool ConfirmAutomaticRecordings(IntPtr owner) {
            var text = "pyRevit agent recordings are set to start automatically." + Environment.NewLine + Environment.NewLine
                + "An agent or the pyRevit CLI can then start recording what happens in Revit, in every open document, "
                + "without asking you in the agent panel. Allow recordings to start automatically? No keeps them starting "
                + "in the agent panel until Revit restarts or the setting changes again.";
            return MessageBox(owner, text, "pyRevit Agent recordings", YesNoQuestionDefaultNo) == Yes;
        }

        public static bool ConfirmReckless(IntPtr owner) {
            var text = "pyRevit agent reckless mode is turned on." + Environment.NewLine + Environment.NewLine
                + "Reckless runs have no timeout and no in-script transaction checks. "
                + "Allow agents to run reckless? No keeps it off until Revit restarts or the setting changes again.";
            return MessageBox(owner, text, "pyRevit Agent reckless mode", YesNoQuestionDefaultNo) == Yes;
        }

        internal static string Name(AgentPolicy policy) => policy.ToString().ToLowerInvariant();

        /// <summary>
        /// Shows the approval prompt and returns the user's answer, or
        /// <see cref="AgentApprovalAnswer.CallerGone"/> when <paramref name="callerGone"/> is
        /// cancelled first.
        /// </summary>
        /// <remarks>
        /// Cancelling the token before the prompt opens skips it; cancelling it while the prompt is
        /// up closes the prompt as if the user had chosen No. An answer the user gave before the
        /// prompt closed still counts.
        /// </remarks>
        /// <param name="owner">Revit's main window, which the prompt belongs to.</param>
        /// <param name="uidoc">
        /// The active UI document when it is the run's document, or null when the run's document
        /// isn't active, so the changes can't be shown in a view.
        /// </param>
        /// <param name="otherDocuments">
        /// The other session documents the run changed, as <see cref="AgentOtherDocument.Describe"/>
        /// gives them; one answer keeps or discards every document's changes.
        /// </param>
        /// <param name="mayHaveBorrowed">
        /// Whether Revit may be unable to roll the run back, so the prompt must not promise it; see
        /// <see cref="AgentRunGuard.MayHaveBorrowed"/>.
        /// </param>
        public static AgentApprovalAnswer Ask(
            IntPtr owner, UIDocument uidoc, Document doc, string title, AgentChangeSet changeSet, JObject changes,
            IList<JObject> otherDocuments, JArray failures, bool mayHaveBorrowed, CancellationToken callerGone) {
            if (callerGone.IsCancellationRequested)
                return AgentApprovalAnswer.CallerGone;
            var previousSelection = uidoc?.Selection.GetElementIds();
            var preview = uidoc == null
                ? AgentViewPreview.NotShown(doc, $"'{doc.Title}' isn't the active document, so the changed elements can't be shown.")
                : AgentViewPreview.Show(uidoc, changeSet.Touched);

            var several = otherDocuments.Count > 0;
            var text = (several ? $"An agent wants to modify {otherDocuments.Count + 1} documents." : "An agent wants to modify the model.")
                + Environment.NewLine + Environment.NewLine
                + BuildSummary(title, doc.Title, changes, otherDocuments, failures, preview.Description)
                + Environment.NewLine + Environment.NewLine
                + KeepQuestion(several, mayHaveBorrowed);
            var answer = AskUnlessCallerGone(owner, text, callerGone);
            var approved = answer == AgentApprovalAnswer.Approved;
            try {
                preview.End();
            }
            catch (Exception) when (!approved) {
            }
            if (!approved && uidoc != null) {
                try {
                    uidoc.Selection.SetElementIds(previousSelection);
                }
                catch (Exception) {
                }
            }
            return answer;
        }

        /// <summary>
        /// Shows the approval message box, and closes it as unanswered when the caller goes away.
        /// </summary>
        private static AgentApprovalAnswer AskUnlessCallerGone(
            IntPtr owner, string text, CancellationToken callerGone, string caption = PromptCaption) {
            if (callerGone.IsCancellationRequested)
                return AgentApprovalAnswer.CallerGone;
            var dismissal = new PromptDismissal(GetCurrentThreadId(), caption);
            bool approved;
            using (callerGone.Register(() => Task.Run(dismissal.Run))) {
                approved = ShowPrompt(owner, text, caption);
                dismissal.PromptClosed();
            }
            if (approved)
                return AgentApprovalAnswer.Approved;
            return dismissal.Sent ? AgentApprovalAnswer.CallerGone : AgentApprovalAnswer.Declined;
        }

        /// <summary>
        /// Shows the approval message box and returns whether the user answered Yes. While it is
        /// open the Revit taskbar button flashes until Revit is foregrounded, and the flash is
        /// stopped before this returns, even when the message box throws.
        /// </summary>
        private static bool ShowPrompt(IntPtr window, string text, string caption) {
            FlashTaskbar(window, false);
            try {
                return MessageBox(window, text, caption, YesNoQuestionDefaultNo) == Yes;
            }
            finally {
                FlashTaskbar(window, true);
            }
        }

        private static void FlashTaskbar(IntPtr window, bool stop) {
            try {
                AgentUser32.Flash(window, stop);
            }
            catch (Exception ex) {
                logger.Debug("Could not {0} the taskbar flash: {1}", stop ? "stop" : "start", ex.Message);
            }
        }

        /// <summary>
        /// Closes the approval prompt for a caller that is gone and reports whether it did.
        /// </summary>
        /// <remarks>
        /// Invariant: <see cref="Sent"/> is set before the close command is posted and cleared only
        /// if posting fails. Posting wakes the main thread, which reads <see cref="Sent"/> as soon
        /// as the prompt returns, so setting it afterwards could record <c>discarded</c> for a
        /// prompt this closed.
        /// </remarks>
        private sealed class PromptDismissal {
            private const int Attempts = 50;
            private const int AttemptDelayMilliseconds = 40;
            private const uint WmCommand = 0x0111;
            private const int IdNo = 7;
            private readonly uint threadId;
            private readonly string promptCaption;
            private volatile bool closed;
            private volatile bool sent;

            public PromptDismissal(uint threadId, string promptCaption) {
                this.threadId = threadId;
                this.promptCaption = promptCaption;
            }

            public bool Sent => sent;

            public void PromptClosed() {
                closed = true;
            }

            public void Run() {
                for (var attempt = 0; attempt < Attempts && !closed; attempt++) {
                    var prompt = FindPrompt();
                    if (prompt != IntPtr.Zero) {
                        sent = true;
                        if (!PostMessage(prompt, WmCommand, (IntPtr)IdNo, IntPtr.Zero))
                            sent = false;
                        return;
                    }
                    Thread.Sleep(AttemptDelayMilliseconds);
                }
                if (!closed && !sent)
                    logger.Warn("The approval prompt window was not found, so it stays up for a caller that is gone");
            }

            private IntPtr FindPrompt() {
                var found = IntPtr.Zero;
                var caption = new StringBuilder(promptCaption.Length + 2);
                EnumThreadWindows(threadId, (window, _) => {
                    caption.Clear();
                    if (GetWindowText(window, caption, caption.Capacity) > 0 && caption.ToString() == promptCaption
                        && IsWindowVisible(window) && AgentWindows.IsDialog(window)) {
                        found = window;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);
                return found;
            }
        }

        private static string BuildSummary(
            string title, string document, JObject changes, IList<JObject> otherDocuments, JArray failures,
            string previewDescription) {
            var summary = new StringBuilder();
            summary.AppendLine("Document: " + document);
            summary.AppendLine(string.Format(
                "Added: {0}   Modified: {1}   Deleted: {2}",
                changes.Value<int>("added_count"),
                changes.Value<int>("modified_count"),
                changes.Value<int>("deleted_count")));
            summary.AppendLine("Operation: " + title);

            var byCategory = changes["by_category"] as JObject;
            if (byCategory != null && byCategory.Count > 0) {
                summary.AppendLine();
                foreach (var pair in byCategory.Properties().Take(MaxListedCategories))
                    summary.AppendLine("  " + pair.Name + ": " + pair.Value);
            }

            foreach (var other in otherDocuments) {
                summary.AppendLine();
                summary.AppendLine("Also in " + other.Value<string>("document") + ":");
                summary.AppendLine(string.Format(
                    "Added: {0}   Modified: {1}   Deleted: {2}",
                    other.Value<int>("added_count"),
                    other.Value<int>("modified_count"),
                    other.Value<int>("deleted_count")));
            }

            if (failures.Count > 0) {
                summary.AppendLine();
                summary.AppendLine(failures.Count + " warning(s) were raised and removed during the run.");
            }

            summary.AppendLine();
            summary.Append(previewDescription);
            return summary.ToString();
        }
    }

    /// <summary>
    /// Selects and temporarily isolates the changed elements in the active view for the
    /// duration of the approval prompt.
    /// </summary>
    /// <remarks>
    /// Isolation changes view state, so it runs in its own transaction inside the run's
    /// open group. <see cref="End"/> turns it off in a second transaction, so the group ends
    /// with no net view change whether it is assimilated or rolled back. A view that already
    /// has a temporary hide/isolate is left alone, so the user's own isolation is never lost.
    /// </remarks>
    /// <remarks>
    /// Invariant: a view that can't use temporary visibility modes (schedules, the project and
    /// system browsers) is never isolated. Revit accepts <c>IsolateElementsTemporary</c> there
    /// without complaint, but <see cref="End"/> then throws "View cannot use temporary
    /// visibility modes" and fails an approved run.
    /// </remarks>
    internal sealed class AgentViewPreview {
        private const string TransactionName = "pyRevit Agent preview";

        private readonly Document doc;
        private readonly View view;

        private AgentViewPreview(Document doc, View view, string description) {
            this.doc = doc;
            this.view = view;
            Description = description;
        }

        public string Description { get; }

        /// <summary>A preview that shows nothing, for changes that can't be shown in a view.</summary>
        public static AgentViewPreview NotShown(Document doc, string description) {
            return new AgentViewPreview(doc, null, description);
        }

        public static AgentViewPreview Show(UIDocument uidoc, ICollection<ElementId> touched) {
            var doc = uidoc.Document;
            var visibleCandidates = touched
                .Where(id => doc.GetElement(id)?.Category != null)
                .ToList();

            if (visibleCandidates.Count == 0)
                return new AgentViewPreview(doc, null, "None of the changed elements can be shown in a view.");

            try {
                uidoc.Selection.SetElementIds(visibleCandidates);
            }
            catch (Exception) {
            }

            var view = uidoc.ActiveView;
            if (view == null || view.IsTemplate || !view.CanUseTemporaryVisibilityModes() || view.IsTemporaryHideIsolateActive()) {
                uidoc.RefreshActiveView();
                return new AgentViewPreview(doc, null,
                    "The changed elements are selected in the active view.");
            }

            try {
                using (var transaction = new Transaction(doc, TransactionName)) {
                    if (transaction.Start() != TransactionStatus.Started)
                        throw new InvalidOperationException("Revit did not start the approval preview's temporary isolation.");
                    view.IsolateElementsTemporary(visibleCandidates);
                    if (transaction.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit did not commit the approval preview's temporary isolation.");
                }
                uidoc.RefreshActiveView();
                return new AgentViewPreview(doc, view,
                    "The changed elements are selected and temporarily isolated in the active view.");
            }
            catch (Exception) {
                uidoc.RefreshActiveView();
                return new AgentViewPreview(doc, null,
                    "The changed elements are selected in the active view (this view can't isolate them).");
            }
        }

        /// <summary>
        /// Turns the isolation off again.
        /// </summary>
        /// <exception cref="Exception">
        /// Revit refused the transaction. The caller must not keep the run then: assimilating the
        /// group would put the isolation into the user's undo entry and leave the view isolated.
        /// </exception>
        public void End() {
            if (view == null)
                return;
            using (var transaction = new Transaction(doc, TransactionName)) {
                transaction.Start();
                view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit did not end the approval preview's temporary isolation.");
            }
        }
    }
}
