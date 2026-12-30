using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;

using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.UI;

using pyRevitLabs.Json.Linq;
using pyRevitLabs.NLog;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>
    /// Wraps one agent run in a <see cref="TransactionGroup"/> per open document and watches
    /// every document while the script runs.
    /// </summary>
    /// <remarks>
    /// While armed, the guard:
    /// <list type="bullet">
    /// <item>records added, modified and deleted element ids from <c>DocumentChanged</c>, for the
    /// run's document and, separately, for every other document;</item>
    /// <item>holds a group on every other open, editable, non-linked document, so changes a
    /// script makes there through <c>app.Documents</c> can be rolled back;</item>
    /// <item>records failure messages, deletes warnings, and rolls back pending transactions that
    /// have errors, in every non-linked document, so a failure in a family or a new document
    /// fails the run with Revit's message instead of raising a dialog;</item>
    /// <item>closes Revit dialogs instead of letting them block the main thread;</item>
    /// <item>handles and records exceptions that reach the main thread's WPF dispatcher unhandled,
    /// such as one from a window's <c>Closed</c> handler, which would otherwise end the Revit
    /// process;</item>
    /// <item>cancels synchronize, save, save-as, file-export, view-export and print operations while
    /// armed when Revit marks their event cancellable. A file export whose target lies inside the
    /// run's export folder is let through; see <see cref="AgentExportFolder"/>. It cancels
    /// closing only for documents that were open when the run started.</item>
    /// </list>
    /// Invariant: only the groups of the run's document and of the other documents in the agent
    /// session may be assimilated, and only when the run is kept. The groups on documents outside
    /// the session are always rolled back, so a run can never keep a change in a document the
    /// user didn't let agents work in.
    /// Invariant: every group must be closed before the ExternalEvent callback returns;
    /// Revit doesn't allow an open group to outlive the callback. <see cref="Dispose"/> rolls back
    /// anything still open and always unsubscribes every handler.
    /// A project or family the script opens from disk during the run counts as a document that
    /// was already open: changing it fails the run. It gets no group, so the script can still
    /// close it; its changes are discarded when it is closed without saving, by the script or by
    /// the host when the run ends. What changes in it while Revit opens it is only described; see
    /// <see cref="AgentOtherDocument.ChangesOnOpen"/>.
    /// Documents created during a run are also never saved while the
    /// guard is armed, so an unapproved run cannot persist them to disk.
    /// </remarks>
    internal sealed class AgentRunGuard : IDisposable {
        private const int MaxRecordedEntries = 200;

        private readonly UIApplication uiApp;
        private readonly Application app;
        private readonly Document doc;
        private readonly AgentChangeSet changes = new AgentChangeSet();
        private readonly JArray failures = new JArray();
        private readonly JArray blocked = new JArray();
        private readonly List<AgentOtherDocument> others = new List<AgentOtherDocument>();
        private readonly List<Document> openAtStart;
        private readonly List<Document> documentsCreatedDuringRun = new List<Document>();
        private readonly List<Document> documentsOpenedFromDisk = new List<Document>();
        private readonly Func<Document, bool> inSession;
        private TransactionGroup group;
        private AgentRollbackMarker marker;
        private bool ownRollbackUnverified;
        private bool assimilationRequested;
        private bool ownChangesKept;
        private bool documentEventsArmed;
        private AgentDialogCapture dialogCapture;
        private Dispatcher dispatcher;
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();
        private readonly AgentExportFolder exportFolder;

        /// <param name="inSession">
        /// Whether an open document is in the agent session, so the run may change it and keep the
        /// change with its own. Null lets the run keep changes to its own document only.
        /// </param>
        /// <param name="exportDir">Existing folder the run may export Revit files into, or null
        /// to block every export. It is resolved here, before the script runs.</param>
        public AgentRunGuard(
            UIApplication uiApp, Document doc, Func<Document, bool> inSession = null, string exportDir = null) {
            this.uiApp = uiApp;
            app = uiApp.Application;
            this.doc = doc;
            this.inSession = inSession;
            exportFolder = exportDir == null ? null : new AgentExportFolder(exportDir);
            openAtStart = AgentDocuments.Snapshot(app);
        }

        /// <summary>
        /// The documents open when the guard was created, before anything was armed, so the
        /// host can tell which background documents the run left behind even when arming failed.
        /// </summary>
        public IReadOnlyCollection<Document> OpenAtStart => openAtStart;

        public AgentChangeSet Changes => changes;
        public JArray Failures => failures;
        public JArray Dialogs => dialogCapture?.Dialogs ?? new JArray();
        public JArray Blocked => blocked;

        public List<string> CleanupFailures { get; } = new List<string>();

        /// <summary>
        /// Type and message of the exceptions the guard kept from going unhandled on the main thread
        /// while armed, each listed once. One fails a modify or dry run, since the script didn't
        /// see it and may have left work half done.
        /// </summary>
        public List<string> HandlerErrors { get; } = new List<string>();

        /// <summary>
        /// Titles of the documents attached to a central model whose rollback the host could not
        /// check, because Revit refused its marker element. The run still happens; a modification
        /// that survives a flushed undo history goes unnoticed there.
        /// </summary>
        public IList<string> RollbackUnverifiedTitles =>
            (ownRollbackUnverified ? new[] { doc.Title } : new string[0])
                .Concat(others.Where(other => other.RollbackUnverified).Select(other => other.Title))
                .ToList();
        public bool HasOpenGroup => group != null && group.HasStarted() && !group.HasEnded();

        /// <summary>
        /// True once the run was kept: its own document's group, or another session document's,
        /// was assimilated.
        /// </summary>
        public bool Committed { get; private set; }

        /// <summary>
        /// True when rolling back the group of the document the run works in threw, did not report
        /// it rolled back, left the model different from before the run (an element that existed
        /// before and that the run deleted is still missing, or one it added is still there), or
        /// did not undo every transaction the run committed, so the run's changes may still be in
        /// that model.
        /// </summary>
        /// <remarks>
        /// The model is checked even when the group already ended before the rollback was
        /// requested, unless the run asked to keep its changes.
        /// </remarks>
        public bool RollbackFailed { get; private set; }

        /// <summary>
        /// Why the rollback of the document the run works in failed, the first time it did: the
        /// exception Revit threw, the status it returned, or the element check that found the run's
        /// changes still in the model. Null while <see cref="RollbackFailed"/> is false.
        /// </summary>
        public string RollbackFailureReason { get; private set; }

        /// <summary>
        /// True when the script changed a document outside the agent session that was already open
        /// when the run started. Those changes are outside what the run may keep, so the run must
        /// fail.
        /// </summary>
        public bool ChangedOtherOpenDocument => ChangedOutsideSession.Any();

        /// <summary>
        /// Titles of the documents that make <see cref="ChangedOtherOpenDocument"/> true; never
        /// documents the run created.
        /// </summary>
        public IList<string> ChangedOtherOpenDocumentTitles => ChangedOutsideSession.Select(other => other.Title).ToList();

        /// <summary>
        /// The other documents in the session the script changed; their changes are kept with the
        /// run's own.
        /// </summary>
        public IList<AgentOtherDocument> ChangedSessionDocuments => others.Where(IsKeepable).ToList();

        /// <summary>
        /// Whether the script changed anything the run may keep: its own document, or another one
        /// in the session.
        /// </summary>
        public bool HasChanges => !changes.IsEmpty || others.Any(IsKeepable);

        /// <summary>
        /// Session documents whose changes Revit wouldn't keep after <see cref="Assimilate"/> kept
        /// others; each was rolled back and says why in <see cref="AgentOtherDocument.KeepError"/>.
        /// </summary>
        public IList<AgentOtherDocument> NotKept => others.Where(other => other.KeepError != null).ToList();

        private IEnumerable<AgentOtherDocument> ChangedOutsideSession =>
            others.Where(other => !other.OpenedDuringRun && !other.InSession && !other.Changes.IsEmpty);

        private static bool IsKeepable(AgentOtherDocument other) {
            return other.InSession && !other.Changes.IsEmpty;
        }

        /// <summary>
        /// True when the run modified or deleted elements in a document it may keep that is
        /// attached to a central model. Revit may then have borrowed them, which leaves it unable
        /// to roll the changes back.
        /// </summary>
        public bool MayHaveBorrowed =>
            MayHaveBorrowedIn(doc, changes)
            || others.Where(IsKeepable).Any(other => MayHaveBorrowedIn(other.Document, other.Changes));

        /// <summary>
        /// Whether changing existing elements of <paramref name="document"/> can borrow them from
        /// a central model.
        /// </summary>
        public static bool BorrowsFromCentral(Document document) {
            return document != null && document.IsWorkshared && !document.IsDetached;
        }

        private static bool MayHaveBorrowedIn(Document document, AgentChangeSet changeSet) {
            return BorrowsFromCentral(document) && changeSet.ChangesExistingElements;
        }

        public bool LeftTransactionOpenInOtherDocument => others.Any(other => other.HasOpenTransaction);

        /// <summary>
        /// Transactions Revit rolled back during the run because of error-level failures.
        /// The script's own Commit() still returns, so without this the run would look successful.
        /// </summary>
        public int ErrorRollbacks { get; private set; }
        public string FirstErrorDescription { get; private set; }

        public void Arm(string groupName) {
            app.DocumentChanged += OnDocumentChanged;
            app.FailuresProcessing += OnFailuresProcessing;
            app.DocumentSaving += OnDocumentSaving;
            app.DocumentSavingAs += OnDocumentSavingAs;
            app.FileExporting += OnFileExporting;
            app.ViewExporting += OnViewExporting;
            app.DocumentPrinting += OnDocumentPrinting;
            app.DocumentCreated += OnDocumentCreated;
            app.DocumentOpened += OnDocumentOpened;
            app.DocumentClosing += OnDocumentClosing;
            app.DocumentSynchronizingWithCentral += OnDocumentSynchronizingWithCentral;
            documentEventsArmed = true;

            dialogCapture = new AgentDialogCapture(uiApp);
            dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.UnhandledException += OnUnhandledException;

            foreach (var other in openAtStart) {
                if (other.IsLinked || IsWatchedDocument(other))
                    continue;
                var tracked = new AgentOtherDocument(other, openedDuringRun: false) {
                    InSession = inSession?.Invoke(other) == true,
                };
                tracked.StartGroup(groupName);
                others.Add(tracked);
            }

            if (doc == null || doc.IsReadOnly)
                return;

            group = new TransactionGroup(doc, groupName);
            if (group.Start() != TransactionStatus.Started)
                throw new InvalidOperationException(
                    $"Revit did not start the run's transaction group on '{doc.Title}', so the run could not be rolled back; the script was not run.");
            if (BorrowsFromCentral(doc)) {
                marker = AgentRollbackMarker.Place(doc);
                ownRollbackUnverified = marker == null;
            }
        }

        private void DisarmDialogCapture() {
            dialogCapture?.Disarm();
        }

        public void RollBack() {
            try {
                RollBackGroup();
            }
            finally {
                RollBackOtherDocuments();
            }
        }

        private void RollBackGroup() {
            try {
                if (HasOpenGroup) {
                    var status = group.RollBack();
                    if (status != TransactionStatus.RolledBack)
                        FailRollback($"Revit returned {status} when rolling back the run's transaction group.");
                    else
                        VerifyRolledBack();
                }
                else if (group != null && !assimilationRequested)
                    VerifyRolledBack();
            }
            catch (Exception ex) {
                FailRollback("Revit refused to roll back the run's transaction group: " + ex.Message);
                throw;
            }
        }

        private void VerifyRolledBack() {
            if (changes.LeavesTracesAfterRollback(doc))
                FailRollback(TracesAfterRollback);
            else if (marker != null && marker.SurvivedRollback(doc))
                FailRollback(UnrevertedCommits);
        }

        private const string TracesAfterRollback =
            "The model still shows the run's changes after the rollback: an element it deleted is "
            + "missing, or one it added is still there.";

        private const string UnrevertedCommits =
            "Revit did not undo every transaction the run committed. It clears its undo history when "
            + "a change borrows elements from a central model, and can't roll back what came before.";

        private void FailRollback(string reason) {
            RollbackFailed = true;
            if (RollbackFailureReason == null)
                RollbackFailureReason = reason;
        }

        /// <summary>
        /// Keeps the run: rolls back every document outside the session, then keeps the run's own
        /// document and each other session document it changed, as one undo entry in each.
        /// </summary>
        /// <remarks>
        /// Revit can't keep several documents at once. A session document that fails to keep after
        /// others were kept is rolled back and listed in <see cref="NotKept"/>, so the run can report
        /// the partial result. A failure to roll back a document outside the session throws before
        /// anything is kept.
        /// </remarks>
        public void Assimilate() {
            RollBackOtherDocuments(other => !IsKeepable(other));
            if (HasOpenGroup) {
                if (marker != null && !marker.Remove(doc))
                    CleanupFailures.Add($"Could not delete the marker element the host placed in '{doc.Title}' to check the rollback.");
                var status = group.Assimilate();
                if (status != TransactionStatus.Committed)
                    throw new InvalidOperationException(
                        $"Revit did not commit the run's changes (status {status}), so they are not reported as kept.");
                Committed = true;
                ownChangesKept = true;
            }
            foreach (var other in others.Where(IsKeepable)) {
                other.Keep();
                if (other.Kept)
                    Committed = true;
                if (other.MarkerNotRemoved)
                    CleanupFailures.Add($"Could not delete the marker element the host placed in '{other.Title}' to check the rollback.");
            }
            assimilationRequested = true;
        }

        /// <summary>
        /// The changes the run left in documents that stay open, kept or not rolled back, the run's
        /// own document first. Documents the run created are listed whether or not they stay open.
        /// </summary>
        public IList<(Document Document, AgentChangeSet Changes)> ChangesLeftInModels =>
            (ownChangesKept || RollbackFailed ? new[] { (Document: doc, Changes: changes) } : new (Document Document, AgentChangeSet Changes)[0])
                .Concat(others.Where(other => other.Kept || other.OpenedDuringRun || IsUnreverted(other))
                    .Select(other => (other.Document, other.Changes)))
                .Where(entry => entry.Document != null && !entry.Changes.IsEmpty)
                .ToList();

        /// <summary>
        /// Describes every other document the script changed, with confirmed rollback and
        /// discard outcomes. Refresh after disposing the guard and closing leftovers.
        /// </summary>
        public JArray DescribeOtherDocuments() {
            return new JArray(others.Where(other => !other.Changes.IsEmpty).Select(other => other.Describe()));
        }

        /// <summary>
        /// Explains each file that changed while Revit opened it. Call it after the host closed the
        /// documents the run left open, because it says when one is still open.
        /// </summary>
        public IList<string> DescribeChangesOnOpen() {
            return others.Where(other => !other.ChangesOnOpen.IsEmpty)
                .Select(other => $"'{other.Title}' changed while Revit opened it: {other.ChangesOnOpen.DescribeWithTransactions()}. "
                    + "This was before the script got the document, so it doesn't count as the script's change."
                    + (other.Document.IsValidObject ? " The document is still open and has these changes." : string.Empty))
                .ToList();
        }

        public bool HasUnrevertedOtherDocumentChanges => others.Any(IsUnreverted);

        /// <summary>
        /// The documents whose changes a rollback left in place, the run's own first.
        /// </summary>
        public IList<Document> NotRolledBack =>
            (RollbackFailed ? new[] { doc } : new Document[0])
                .Concat(others.Where(IsUnreverted).Select(other => other.Document))
                .ToList();

        private static bool IsUnreverted(AgentOtherDocument other) {
            return !other.OpenedDuringRun && !other.Changes.IsEmpty && !other.ChangesReverted && !other.Kept;
        }

        private void RollBackOtherDocuments(Func<AgentOtherDocument, bool> which = null) {
            var errors = new List<Exception>();
            foreach (var other in others.Where(which ?? (_ => true))) {
                try {
                    other.RollBack();
                }
                catch (Exception ex) {
                    errors.Add(ex);
                }
            }
            if (errors.Count > 0)
                throw new AggregateException("Could not roll back other documents.", errors);
        }

        public void Dispose() {
            try {
                RollBackGroup();
            }
            catch (Exception ex) {
                CleanupFailures.Add("Rolling back the run failed: " + ex.Message);
            }
            finally {
                TryCleanup(() => group?.Dispose());
                group = null;
                foreach (var other in others)
                    TryCleanup(other.Dispose);
                TryCleanup(DisarmDialogCapture);
                if (dispatcher != null) {
                    dispatcher.UnhandledException -= OnUnhandledException;
                    dispatcher = null;
                }
                if (documentEventsArmed) {
                    app.DocumentChanged -= OnDocumentChanged;
                    app.FailuresProcessing -= OnFailuresProcessing;
                    app.DocumentSaving -= OnDocumentSaving;
                    app.DocumentSavingAs -= OnDocumentSavingAs;
                    app.FileExporting -= OnFileExporting;
                    app.ViewExporting -= OnViewExporting;
                    app.DocumentPrinting -= OnDocumentPrinting;
                    app.DocumentCreated -= OnDocumentCreated;
                    app.DocumentOpened -= OnDocumentOpened;
                    app.DocumentClosing -= OnDocumentClosing;
                    app.DocumentSynchronizingWithCentral -= OnDocumentSynchronizingWithCentral;
                    documentEventsArmed = false;
                }
            }
        }

        private void TryCleanup(Action cleanup) {
            try {
                cleanup();
            }
            catch (Exception ex) {
                CleanupFailures.Add(ex.Message);
            }
        }

        private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e) {
            if (e.Handled)
                return;
            e.Handled = true;
            logger.Warn("An event handler failed during an agent run: {0}", e.Exception);
            var message = e.Exception.GetType().Name + ": " + e.Exception.Message;
            if (HandlerErrors.Count < MaxRecordedEntries && !HandlerErrors.Contains(message))
                HandlerErrors.Add(message);
        }

        private void OnDocumentChanged(object sender, DocumentChangedEventArgs e) {
            if (AgentRollbackMarker.IsWriting)
                return;
            var changed = e.GetDocument();
            if (IsWatchedDocument(changed))
                changes.Record(e);
            else if (changed != null)
                TrackOther(changed).Changes.Record(e);
        }

        private AgentOtherDocument TrackOther(Document other) {
            var tracked = others.FirstOrDefault(candidate => AgentDocuments.IsSame(candidate.Document, other));
            if (tracked == null) {
                tracked = new AgentOtherDocument(other, openedDuringRun: true);
                others.Add(tracked);
            }
            return tracked;
        }

        private void OnFailuresProcessing(object sender, FailuresProcessingEventArgs e) {
            if (AgentRollbackMarker.IsWriting)
                return;
            var accessor = e.GetFailuresAccessor();
            var failing = accessor.GetDocument();
            if (failing == null || failing.IsLinked)
                return;

            var hasErrors = false;
            foreach (var message in accessor.GetFailureMessages()) {
                var severity = message.GetSeverity();
                if (failures.Count < MaxRecordedEntries) {
                    failures.Add(new JObject {
                        ["severity"] = severity.ToString(),
                        ["description"] = message.GetDescriptionText(),
                        ["element_ids"] = new JArray(message.GetFailingElementIds().Select(AgentIds.ToValue)),
                        ["transaction"] = accessor.GetTransactionName(),
                        ["document"] = failing.Title,
                    });
                }

                if (severity == FailureSeverity.Warning)
                    accessor.DeleteWarning(message);
                else {
                    hasErrors = true;
                    if (FirstErrorDescription == null)
                        FirstErrorDescription = message.GetDescriptionText();
                }
            }

            if (hasErrors)
                ErrorRollbacks++;

            e.SetProcessingResult(
                hasErrors ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue);
        }

        private void OnDocumentCreated(object sender, DocumentCreatedEventArgs e) {
            var created = e.Document;
            if (created == null || created.IsLinked)
                return;
            documentsCreatedDuringRun.Add(created);
            if (IsWatchedDocument(created))
                return;
            others.FirstOrDefault(candidate => AgentDocuments.IsSame(candidate.Document, created))?.Changes.ForgetParts();
            others.Add(new AgentOtherDocument(created, openedDuringRun: true));
        }

        private void OnDocumentOpened(object sender, DocumentOpenedEventArgs e) {
            var opened = e.Document;
            if (opened == null || opened.IsLinked)
                return;
            documentsOpenedFromDisk.Add(opened);
            if (IsWatchedDocument(opened))
                return;
            var tracked = others.FirstOrDefault(candidate => AgentDocuments.IsSame(candidate.Document, opened));
            if (tracked != null) {
                tracked.MarkOpenedFromDisk();
                tracked.Changes.ForgetParts();
            }
            else
                others.Add(new AgentOtherDocument(opened, openedDuringRun: false, openedFromDisk: true));
        }

        private void OnDocumentSaving(object sender, DocumentSavingEventArgs e) {
            if (IsProtectedFromSave(e.Document))
                Block(e, e.Document, "save");
        }

        private void OnDocumentSavingAs(object sender, DocumentSavingAsEventArgs e) {
            if (IsProtectedFromSave(e.Document))
                Block(e, e.Document, "save_as");
        }

        private void OnFileExporting(object sender, FileExportingEventArgs e) {
            var insideExportFolder = exportFolder != null && exportFolder.Contains(e.Path);
            if (IsBackgroundExport(e)) {
                var entry = Block(e, null, "background_export", e.Path);
                if (entry != null && !insideExportFolder)
                    entry["outside_export_dir"] = true;
                return;
            }
            if (insideExportFolder)
                return;
            Block(e, null, "file_export", e.Path);
        }

        /// <remarks>
        /// A background export, such as a PDF export with <c>SetExportInBackground(true)</c> from
        /// Revit 2025, writes its files after the run ends, so the run could neither report them
        /// nor keep its export folder for them.
        /// </remarks>
        private static bool IsBackgroundExport(FileExportingEventArgs e) {
#if NETFRAMEWORK
            return false;
#else
            return e.BackgroundOperation;
#endif
        }

        private void OnViewExporting(object sender, ViewExportingEventArgs e) {
            Block(e, null, "view_export");
        }

        private void OnDocumentPrinting(object sender, DocumentPrintingEventArgs e) {
            Block(e, e.Document, "print");
        }

        private bool IsProtectedFromSave(Document target) {
            return WasOpenAtStart(target)
                || documentsCreatedDuringRun.Any(created => AgentDocuments.IsSame(created, target))
                || documentsOpenedFromDisk.Any(opened => AgentDocuments.IsSame(opened, target));
        }

        private void OnDocumentClosing(object sender, DocumentClosingEventArgs e) {
            others.FirstOrDefault(other => AgentDocuments.IsSame(other.Document, e.Document))?.RememberTitle();
            if (WasOpenAtStart(e.Document))
                Block(e, e.Document, "close");
        }

        private bool WasOpenAtStart(Document target) {
            return openAtStart.Any(open => AgentDocuments.IsSame(open, target));
        }

        private void OnDocumentSynchronizingWithCentral(object sender, DocumentSynchronizingWithCentralEventArgs e) {
            Block(e, e.Document, "synchronize_with_central");
        }

        /// <summary>
        /// Explains each cancelled operation, or returns null when none was cancelled. Revit
        /// reports a cancelled save only as a generic failure, so this ties it to the guard.
        /// Operations the guard could not cancel are not recorded and not described.
        /// </summary>
        public string DescribeBlockedOperations() {
            if (blocked.Count == 0)
                return null;
            var operations = blocked.Select(DescribeBlockedOperation).Distinct();
            var explanation = "operation_blocked: " + string.Join(", ", operations) + " not allowed in agent runs";
            explanation += blocked.Any(entry => !IsExportOperation(entry)) ? "; the user must do it in Revit." : ".";
            if (blocked.Any(entry => entry.Value<string>("operation") == "file_export"
                    || entry.Value<bool?>("outside_export_dir") == true))
                explanation += " Revit exports may only write into the run's export_dir.";
            if (blocked.Any(entry => entry.Value<string>("operation") == "background_export"))
                explanation += " Background exports finish after the run, so export without SetExportInBackground.";
            return explanation;
        }

        private static bool IsExportOperation(JToken entry) {
            var operation = entry.Value<string>("operation");
            return operation == "file_export" || operation == "background_export";
        }

        private static string DescribeBlockedOperation(JToken entry) {
            var operation = entry.Value<string>("operation");
            var document = entry.Value<string>("document");
            var path = entry.Value<string>("path");
            if (document != null)
                return $"{operation} of '{document}'";
            return path == null ? operation : $"{operation} to '{path}'";
        }

        /// <summary>
        /// Cancels the operation and records it in <see cref="Blocked"/>, returning the recorded
        /// entry, or null when Revit doesn't let it be cancelled.
        /// </summary>
        private JObject Block(RevitAPIPreEventArgs e, Document target, string operation, string path = null) {
            if (!e.Cancellable)
                return null;
            e.Cancel();
            var entry = new JObject {
                ["operation"] = operation,
                ["document"] = target?.Title,
            };
            if (path != null)
                entry["path"] = path;
            blocked.Add(entry);
            return entry;
        }

        private bool IsWatchedDocument(Document other) {
            return AgentDocuments.IsSame(other, doc);
        }
    }

    /// <summary>
    /// A document other than the run's own, watched for the length of one agent run.
    /// </summary>
    /// <remarks>
    /// Invariant: <see cref="HasOpenTransaction"/> reports only a transaction the run left
    /// open. A document that already had one when tracking started, for example after an
    /// earlier failure, must not fail every later run.
    /// </remarks>
    internal sealed class AgentOtherDocument : IDisposable {
        private readonly bool modifiableAtStart;
        private bool openedFromDisk;
        private bool rolledBack;
        private string lastTitle;
        private TransactionGroup group;
        private AgentRollbackMarker marker;

        /// <summary>
        /// Whether the document is attached to a central model but Revit refused the marker
        /// element, so its rollback is not checked.
        /// </summary>
        public bool RollbackUnverified { get; private set; }

        /// <summary>Whether Revit refused to delete the marker when the changes were kept.</summary>
        public bool MarkerNotRemoved { get; private set; }

        public AgentOtherDocument(Document document, bool openedDuringRun, bool openedFromDisk = false) {
            Document = document;
            OpenedDuringRun = openedDuringRun;
            this.openedFromDisk = openedFromDisk;
            lastTitle = document.Title;
            modifiableAtStart = document.IsModifiable;
        }

        public Document Document { get; }
        public bool OpenedDuringRun { get; private set; }

        /// <summary>
        /// The title of the document, or for a closed one the title <see cref="RememberTitle"/> kept.
        /// </summary>
        /// <remarks>
        /// Read only when it is needed, because Revit renames a detached model after its
        /// <c>DocumentOpened</c> event.
        /// </remarks>
        public string Title => Document.IsValidObject ? Document.Title : lastTitle;

        public AgentChangeSet Changes { get; private set; } = new AgentChangeSet();

        /// <summary>
        /// What an updater or another add-in changed in a file from disk while Revit opened it.
        /// </summary>
        /// <remarks>
        /// Invariant: holds only what was recorded before the guard's first <c>DocumentOpened</c>
        /// handler for the document ran. The script gets the document after that, so its own
        /// transactions are never in here; only an updater it registered before can add to them.
        /// The guard subscribes when the run starts, so an add-in that subscribed when Revit
        /// started is called before it.
        /// </remarks>
        public AgentChangeSet ChangesOnOpen { get; private set; } = new AgentChangeSet();

        /// <summary>Whether the agent session holds the document, so the run may keep its changes.</summary>
        public bool InSession { get; set; }

        /// <summary>Whether the run's changes in the document were kept.</summary>
        public bool Kept { get; private set; }

        /// <summary>Why Revit wouldn't keep the run's changes in the document, or null.</summary>
        public string KeepError { get; private set; }

        public bool HasOpenTransaction => !modifiableAtStart && Document.IsValidObject && Document.IsModifiable;

        private bool HasOpenGroup => group != null && group.HasStarted() && !group.HasEnded();

        public bool ChangesReverted => rolledBack || (openedFromDisk && !Document.IsValidObject);

        /// <summary>
        /// Counts the document as opened from a file, and moves what changed in it until now to
        /// <see cref="ChangesOnOpen"/>.
        /// </summary>
        /// <remarks>
        /// Invariant: does nothing for a document that was open at the start or was marked before,
        /// so another <c>DocumentOpened</c> can't excuse what the script changed in it.
        /// </remarks>
        public void MarkOpenedFromDisk() {
            if (!OpenedDuringRun)
                return;
            openedFromDisk = true;
            OpenedDuringRun = false;
            ChangesOnOpen = Changes;
            Changes = new AgentChangeSet();
        }

        /// <summary>
        /// Keeps the title for the time after the document is closed.
        /// </summary>
        public void RememberTitle() => lastTitle = Title;

        /// <summary>
        /// Opens a group when the document can take one; a read-only document or one with a
        /// transaction already open is left unguarded.
        /// </summary>
        public void StartGroup(string groupName) {
            if (Document.IsReadOnly || Document.IsModifiable)
                return;
            try {
                group = new TransactionGroup(Document, groupName);
                if (group.Start() != TransactionStatus.Started) {
                    group.Dispose();
                    group = null;
                }
                else if (AgentRunGuard.BorrowsFromCentral(Document)) {
                    marker = AgentRollbackMarker.Place(Document);
                    RollbackUnverified = marker == null;
                }
            }
            catch (Exception) {
                group?.Dispose();
                group = null;
            }
        }

        public void RollBack() {
            try {
                if (HasOpenGroup)
                    rolledBack = group.RollBack() == TransactionStatus.RolledBack
                        && !Changes.LeavesTracesAfterRollback(Document)
                        && (marker == null || !marker.SurvivedRollback(Document));
            }
            catch (Exception) {
                if (Document.IsValidObject)
                    throw;
            }
        }

        /// <summary>
        /// Keeps the run's changes in the document as one undo entry. When Revit refuses, or does
        /// not report the changes committed, they are rolled back and <see cref="KeepError"/> says
        /// why. Without a group, which a document that couldn't take one at the start has, the
        /// changes are already in it.
        /// </summary>
        /// <remarks>
        /// Invariant: <see cref="Kept"/> is true only when Revit returned
        /// <see cref="TransactionStatus.Committed"/>, as for the run's own document. An
        /// assimilation Revit turned into a rollback ends the group, so the model is checked for
        /// the run's changes instead of rolling back again.
        /// </remarks>
        public void Keep() {
            if (!HasOpenGroup) {
                Kept = true;
                return;
            }
            var status = TransactionStatus.Uninitialized;
            try {
                if (marker != null && !marker.Remove(Document))
                    MarkerNotRemoved = true;
                status = group.Assimilate();
                if (status != TransactionStatus.Committed)
                    KeepError = $"Revit did not commit the changes (status {status}).";
            }
            catch (Exception ex) {
                KeepError = ex.Message;
            }
            Kept = KeepError == null;
            if (Kept)
                return;
            try {
                if (HasOpenGroup)
                    RollBack();
                else if (status == TransactionStatus.RolledBack)
                    rolledBack = !Changes.LeavesTracesAfterRollback(Document);
            }
            catch (Exception) {
            }
        }

        public JObject Describe() {
            var description = Changes.Summarize();
            description["document"] = Title;
            description["opened_during_run"] = OpenedDuringRun;
            description["in_session"] = InSession;
            description["kept"] = Kept;
            if (KeepError != null)
                description["keep_error"] = KeepError;
            if (OpenedDuringRun)
                description["scope"] = "created during the run; not rolled back";
            else
                description["rolled_back"] = rolledBack;
            if (openedFromDisk)
                description["discarded_on_close"] = !Document.IsValidObject;
            return description;
        }

        public void Dispose() {
            try {
                RememberTitle();
                RollBack();
            }
            catch (Exception) {
            }
            finally {
                group?.Dispose();
                group = null;
            }
        }
    }

    /// <summary>One <c>DocumentChanged</c> event, copied while its arguments are valid.</summary>
    internal sealed class AgentChangeEvent {
        public AgentChangeEvent(DocumentChangedEventArgs e) {
            Added = e.GetAddedElementIds().ToList();
            Modified = e.GetModifiedElementIds().ToList();
            Deleted = e.GetDeletedElementIds().ToList();
            Names = e.GetTransactionNames().ToList();
            Operation = e.Operation;
        }

        public IList<ElementId> Added { get; }
        public IList<ElementId> Modified { get; }
        public IList<ElementId> Deleted { get; }
        public IList<string> Names { get; }
        public UndoOperation Operation { get; }
    }

    /// <summary>
    /// Element ids touched during one agent run, accumulated across every transaction the
    /// script commits inside the run's group.
    /// </summary>
    internal sealed class AgentChangeSet {
        private readonly HashSet<ElementId> added = new HashSet<ElementId>();
        private readonly HashSet<ElementId> modified = new HashSet<ElementId>();
        private readonly HashSet<ElementId> deleted = new HashSet<ElementId>();
        private readonly List<string> transactions = new List<string>();
        private readonly List<AgentChangeEvent> parts = new List<AgentChangeEvent>();
        private bool recordedAddition;

        public bool IsEmpty => added.Count == 0 && modified.Count == 0 && deleted.Count == 0;

        public bool ChangesExistingElements => modified.Count > 0 || deleted.Count > 0;

        public ICollection<ElementId> Added => added.ToList();

        /// <summary>Each recorded change event, oldest first, not folded together.</summary>
        public IReadOnlyList<AgentChangeEvent> Parts => parts;

        /// <summary>
        /// Drops <see cref="Parts"/> recorded so far: what Revit changes while it creates or opens a
        /// document is that document's starting state. The other members keep it.
        /// </summary>
        public void ForgetParts() => parts.Clear();

        public ICollection<ElementId> Touched =>
            added.Concat(modified).Distinct().ToList();

        /// <summary>
        /// True when, after a rollback, an element that existed before the run and that the run
        /// deleted is still missing from <paramref name="document"/>, or an element it added is
        /// still there.
        /// </summary>
        /// <remarks>
        /// Warning: a group's <c>RollBack()</c> status cannot prove the rollback worked. A
        /// committed transaction that borrows elements from a central model flushes Revit's
        /// undo stack while the group is open; the group then still reports
        /// <c>RolledBack</c> and the run's changes stay in the model. Call it only after the
        /// rollback, and only for a document the change set was recorded from.
        /// <para>
        /// Modified elements are not compared, because the run records no state from before it;
        /// the rollback marker covers a modification that survives.
        /// </para>
        /// <para>
        /// Invariant: <c>deleted</c> may hold elements the run created itself. Loading a family
        /// creates elements that <c>DocumentChanged</c> never lists as added, and overwriting or
        /// reloading the family later reports them as deleted. They are missing after every
        /// rollback. Such elements only exist in a run that also recorded an added element (the
        /// family itself), so a run that never recorded one counts every missing deleted
        /// element. Otherwise only ids up to <see cref="AgentIds.HighestValue"/> count as
        /// elements that existed before the run. The highest id is read from the document after
        /// the rollback, only when a deleted element is missing; a failed rollback can only
        /// raise it and make this check stricter, and leaves the recorded added elements in the
        /// model, which the first half of this check reports. A lost element goes unnoticed
        /// only when the run recorded an addition that is gone from the model again, and the
        /// lost element has an id above every element left in the model.
        /// </para>
        /// </remarks>
        public bool LeavesTracesAfterRollback(Document document) {
            return added.Any(id => document.GetElement(id) != null)
                || DeletedElementsStillMissing(document);
        }

        private bool DeletedElementsStillMissing(Document document) {
            var missing = deleted.Where(id => document.GetElement(id) == null).ToList();
            if (missing.Count == 0)
                return false;
            if (!recordedAddition)
                return true;
            var highestExisting = AgentIds.HighestValue(document);
            return missing.Any(id => AgentIds.ToValue(id) <= highestExisting);
        }

        public void Record(DocumentChangedEventArgs e) {
            foreach (var id in e.GetAddedElementIds()) {
                added.Add(id);
                recordedAddition = true;
            }
            foreach (var id in e.GetDeletedElementIds()) {
                if (!added.Remove(id))
                    deleted.Add(id);
                modified.Remove(id);
            }
            foreach (var id in e.GetModifiedElementIds())
                if (!added.Contains(id))
                    modified.Add(id);
            transactions.AddRange(e.GetTransactionNames());
            parts.Add(new AgentChangeEvent(e));
        }

        /// <summary>
        /// Summarizes the change set. Must be called while the group is still open, because
        /// added and modified elements no longer exist in their changed form after a rollback.
        /// </summary>
        /// <remarks>
        /// <c>added_families</c> lists loaded families and every added type, system types such
        /// as <c>WallType</c> included, found among all added elements, not only the first
        /// <paramref name="maxSamples"/>, so a family load stays reviewable when regeneration
        /// adds many other elements. Families come first, then their types, then system types,
        /// so new system types can't push a loaded family past the cap.
        /// <para>
        /// <c>summary</c> is one line built from every change, not only the samples, for
        /// example <c>added 1 family (Door) with 3 types and 2 other elements (Legend
        /// Components), modified 1 element (Project Information), deleted 1 element</c>.
        /// Modified elements without a category, such as bookkeeping elements Revit updates on
        /// its own, are counted apart (<c>modified 1 element (Walls) and 2 without a category</c>)
        /// and add no category name.
        /// </para>
        /// </remarks>
        public JObject Describe(Document doc, int maxSamples) {
            var description = Summarize();
            description["summary"] = DescribeInOneLine(doc);
            description["by_category"] = CountByCategory(doc);
            description["added"] = DescribeElements(doc, added, maxSamples);
            description["added_families"] = DescribeElements(doc, FamiliesAndTypes(doc), maxSamples);
            description["modified"] = DescribeElements(doc, modified, maxSamples);
            description["deleted"] = new JArray(deleted.Take(maxSamples).Select(AgentIds.ToValue));
            return description;
        }

        public JObject Summarize() {
            return new JObject {
                ["added_count"] = added.Count,
                ["modified_count"] = modified.Count,
                ["deleted_count"] = deleted.Count,
                ["summary"] = DescribeInOneLine(null),
                ["transactions"] = new JArray(transactions.Distinct()),
            };
        }

        /// <summary>
        /// The counts and the names of the first transactions behind them, in one line.
        /// </summary>
        public string DescribeWithTransactions() {
            var names = transactions.Where(name => !string.IsNullOrEmpty(name)).Distinct().ToList();
            var summary = DescribeInOneLine(null);
            return names.Count > 0 ? summary + " (" + ListNames(names) + ")" : summary;
        }

        private JObject CountByCategory(Document doc) {
            var counts = new SortedDictionary<string, int>();
            foreach (var id in added.Concat(modified)) {
                var category = doc.GetElement(id)?.Category?.Name ?? "(no category)";
                counts[category] = counts.TryGetValue(category, out var count) ? count + 1 : 1;
            }
            var result = new JObject();
            foreach (var pair in counts)
                result[pair.Key] = pair.Value;
            return result;
        }

        private static JArray DescribeElements(Document doc, IEnumerable<ElementId> ids, int maxSamples) {
            var described = new JArray();
            foreach (var id in ids.Take(maxSamples)) {
                var element = doc.GetElement(id);
                described.Add(new JObject {
                    ["id"] = AgentIds.ToValue(id),
                    ["category"] = element?.Category?.Name,
                    ["name"] = SafeName(element),
                    ["class"] = element?.GetType().Name,
                });
            }
            return described;
        }

        private IEnumerable<ElementId> FamiliesAndTypes(Document doc) {
            return added
                .Select(id => new { Id = id, Rank = FamilyRank(doc.GetElement(id)) })
                .Where(entry => entry.Rank >= 0)
                .OrderBy(entry => entry.Rank)
                .Select(entry => entry.Id);
        }

        private static int FamilyRank(Element element) {
            if (element is Family)
                return 0;
            if (element is FamilySymbol)
                return 1;
            return element is ElementType ? 2 : -1;
        }

        private static string SafeName(Element element) {
            if (element == null)
                return null;
            try {
                return element.Name;
            }
            catch (Exception) {
                return null;
            }
        }

        private const int MaxSummaryNames = 3;

        private string DescribeInOneLine(Document doc) {
            var parts = new List<string>();
            if (added.Count > 0)
                parts.Add("added " + DescribeAdded(doc));
            if (modified.Count > 0)
                parts.Add("modified " + DescribeModified(doc));
            if (deleted.Count > 0)
                parts.Add("deleted " + Count(deleted.Count, "element"));
            return parts.Count > 0 ? string.Join(", ", parts) : "no changes";
        }

        private string DescribeModified(Document doc) {
            if (doc == null)
                return Count(modified.Count, "element");
            var categorized = modified.Select(id => doc.GetElement(id)).Where(element => element?.Category != null).ToList();
            var uncategorized = modified.Count - categorized.Count;
            if (categorized.Count == 0)
                return Count(uncategorized, "element") + " without a category";
            var phrase = Count(categorized.Count, "element") + CategoryNames(categorized);
            return uncategorized > 0 ? phrase + " and " + uncategorized + " without a category" : phrase;
        }

        private string DescribeAdded(Document doc) {
            if (doc == null)
                return Count(added.Count, "element");
            var elements = added.Select(id => doc.GetElement(id)).ToList();
            var families = elements.Where(element => FamilyRank(element) == 0).ToList();
            var familyTypes = elements.Count(element => FamilyRank(element) == 1);
            var systemTypes = elements.Count(element => FamilyRank(element) == 2);
            var others = elements.Where(element => FamilyRank(element) < 0).ToList();

            var phrases = new List<string>();
            if (families.Count > 0) {
                var phrase = (families.Count == 1 ? "1 family" : families.Count + " families")
                    + " (" + ListNames(families.Select(family => SafeName(family) ?? "?")) + ")";
                if (familyTypes > 0)
                    phrase += " with " + Count(familyTypes, "type");
                phrases.Add(phrase);
            }
            else if (familyTypes > 0)
                phrases.Add(Count(familyTypes, "family type"));
            if (systemTypes > 0)
                phrases.Add(Count(systemTypes, "system type"));
            if (others.Count > 0)
                phrases.Add(Count(others.Count, phrases.Count > 0 ? "other element" : "element") + CategoryNames(others));
            return phrases.Count == 1
                ? phrases[0]
                : string.Join(", ", phrases.Take(phrases.Count - 1)) + " and " + phrases[phrases.Count - 1];
        }

        private static string CategoryNames(IEnumerable<Element> elements) {
            var names = elements
                .Select(element => element?.Category?.Name)
                .Where(name => !string.IsNullOrEmpty(name))
                .GroupBy(name => name)
                .OrderByDescending(group => group.Count())
                .ThenBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => group.Key)
                .ToList();
            return names.Count > 0 ? " (" + ListNames(names) + ")" : string.Empty;
        }

        private static string ListNames(IEnumerable<string> names) {
            var all = names.ToList();
            var listed = string.Join(", ", all.Take(MaxSummaryNames));
            return all.Count > MaxSummaryNames ? listed + ", +" + (all.Count - MaxSummaryNames) + " more" : listed;
        }

        private static string Count(int count, string noun) {
            return count + " " + noun + (count == 1 ? string.Empty : "s");
        }
    }

    /// <summary>
    /// An element the host commits at the start of a run in a model attached to a central model,
    /// so a rollback that left earlier transactions in place can be told from one that did not.
    /// </summary>
    /// <remarks>
    /// Revit clears its undo history when a transaction borrows elements from a central model.
    /// The run's group then still reports <c>RolledBack</c> but only undoes what was committed
    /// after the flush, and the transaction names Revit lists for it can't show how many it
    /// covered. The marker is the first transaction in the group, so it survives exactly when
    /// the rollback missed something committed before the flush.
    /// Invariant: placing and removing it raise <c>DocumentChanged</c> and can raise failures;
    /// <see cref="IsWriting"/> tells the guard not to record those as changes or failures of the
    /// script. Only touched on the
    /// Revit main thread.
    /// </remarks>
    internal sealed class AgentRollbackMarker {
        private const string TransactionName = "pyRevit Agent rollback marker";
        [ThreadStatic]
        private static bool writing;
        private readonly ElementId id;

        private AgentRollbackMarker(ElementId id) {
            this.id = id;
        }

        public static bool IsWriting => writing;

        /// <summary>
        /// Commits the marker in <paramref name="document"/>, or returns null when Revit would not
        /// take it; the rollback of that document is then not checked against it.
        /// </summary>
        public static AgentRollbackMarker Place(Document document) {
            writing = true;
            try {
                using (var transaction = new Transaction(document, TransactionName)) {
                    if (transaction.Start() != TransactionStatus.Started)
                        return null;
                    var element = DataStorage.Create(document);
                    return transaction.Commit() == TransactionStatus.Committed
                        ? new AgentRollbackMarker(element.Id)
                        : null;
                }
            }
            catch (Exception) {
                return null;
            }
            finally {
                writing = false;
            }
        }

        public bool SurvivedRollback(Document document) {
            return document.IsValidObject && document.GetElement(id) != null;
        }

        /// <summary>
        /// Deletes the marker so that keeping the run does not keep it. Returns false when Revit
        /// refused, which leaves one unused <c>DataStorage</c> element in the model.
        /// </summary>
        public bool Remove(Document document) {
            writing = true;
            try {
                using (var transaction = new Transaction(document, TransactionName)) {
                    if (transaction.Start() != TransactionStatus.Started)
                        return false;
                    document.Delete(id);
                    return transaction.Commit() == TransactionStatus.Committed;
                }
            }
            catch (Exception) {
                return false;
            }
            finally {
                writing = false;
            }
        }
    }
}
