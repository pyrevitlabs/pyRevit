using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

using pyRevitLabs.NLog;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>
    /// Feeds <see cref="Ledger"/> from Revit: what changes in every document that has been in an
    /// agent session, until it is saved, synchronized or closed.
    /// </summary>
    /// <remarks>
    /// A document is tracked from the moment it joins a session and stays tracked after it leaves
    /// or the session ends, so its list still answers what is unsaved. Changes made while the host
    /// handles a request are not the user's and are skipped; what an agent run keeps is recorded
    /// by <see cref="RecordRun"/> instead. Changes brought in by reloading the latest central
    /// model are skipped too.
    /// Every element of a tracked document is read in short slices while Revit is idle, so a
    /// deleted element still has a name. One deleted before its slice has only its id.
    /// Invariant: every member runs on the Revit main thread, in a Revit API context.
    /// </remarks>
    internal static class AgentChangeWatch {
        internal static readonly AgentChangeLedger Ledger = new AgentChangeLedger();

        private const int MaxImmediateDescriptions = 2000;
        private static readonly TimeSpan IdleSlice = TimeSpan.FromMilliseconds(15);
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();

        private static readonly Dictionary<string, Document> tracked = new Dictionary<string, Document>();
        private static readonly Queue<(string Key, ElementId Id)> changedToDescribe = new Queue<(string, ElementId)>();
        private static readonly Queue<(string Key, ElementId Id)> unreadToDescribe = new Queue<(string, ElementId)>();
        private static UIApplication uiApplication;
        private static bool reloadingLatest;

        /// <summary>Subscribes to Revit's events once per process.</summary>
        public static void Attach(UIApplication uiApp) {
            if (uiApplication != null)
                return;
            uiApplication = uiApp;
            var app = uiApp.Application;
            app.DocumentChanged += OnDocumentChanged;
            app.DocumentSaved += OnDocumentSaved;
            app.DocumentSavedAs += OnDocumentSavedAs;
            app.DocumentSynchronizedWithCentral += OnDocumentSynchronizedWithCentral;
            app.DocumentReloadingLatest += OnDocumentReloadingLatest;
            app.DocumentReloadedLatest += OnDocumentReloadedLatest;
            app.DocumentClosed += OnDocumentClosed;
            uiApp.Idling += OnIdling;
        }

        /// <summary>
        /// Starts tracking every document of the session that isn't tracked yet. A document that
        /// can't be read is logged and left out, so it never stops the session.
        /// </summary>
        public static void TrackSessionDocuments() {
            if (uiApplication == null)
                return;
            foreach (var entry in AgentSessions.Tracker.Documents) {
                try {
                    Track(entry.Document as Document);
                }
                catch (Exception ex) {
                    logger.Warn("The agent panel can't list the changes of '{0}': {1}", entry.Title, ex.Message);
                }
            }
        }

        /// <summary>Records what a run left in tracked documents as the agent's.</summary>
        /// <param name="name">The name of the run's undo step.</param>
        public static void RecordRun(string name, IEnumerable<(Document Document, AgentChangeSet Changes)> changes) {
            foreach (var (document, changeSet) in changes) {
                try {
                    var key = KeyOfTracked(document);
                    if (key == null)
                        continue;
                    var parts = changeSet.Parts.ToList();
                    var created = parts.SelectMany(part => part.Added).Distinct().ToList();
                    var modified = parts.SelectMany(part => part.Modified).Distinct();
                    Describe(key, created.Concat(modified));
                    var gone = created.Where(id => document.GetElement(id) == null).Select(AgentIds.ToValue);
                    Ledger.Record(
                        key, AgentChangeSource.Agent, name,
                        parts.Select(part => PartOf(
                                part.Added, part.Modified, part.Deleted, part.Names,
                                part.Operation == UndoOperation.TransactionGroupRolledBack))
                            .Concat(new[] { new AgentChangePart(new long[0], new long[0], gone) })
                            .ToArray());
                }
                catch (Exception ex) {
                    logger.Warn("Could not record an agent run's changes for the agent panel: {0}", ex.Message);
                }
            }
        }

        private static AgentChangePart PartOf(
            IEnumerable<ElementId> added, IEnumerable<ElementId> modified, IEnumerable<ElementId> deleted,
            IEnumerable<string> names = null, bool isRollback = false) {
            return new AgentChangePart(
                added.Select(AgentIds.ToValue), modified.Select(AgentIds.ToValue), deleted.Select(AgentIds.ToValue),
                names, isRollback);
        }

        private static void Track(Document doc) {
            if (doc == null || !doc.IsValidObject || doc.IsLinked)
                return;
            var key = AgentDocuments.Keys.KeyOf(doc);
            if (Ledger.IsTracked(key))
                return;
            var ids = new FilteredElementCollector(doc).WhereElementIsNotElementType().ToElementIds()
                .Concat(new FilteredElementCollector(doc).WhereElementIsElementType().ToElementIds())
                .ToList();
            tracked[key] = doc;
            Ledger.Track(key, doc.Title, DateTime.UtcNow, ids.Count == 0 ? 0 : ids.Max(AgentIds.ToValue));
            foreach (var id in ids)
                unreadToDescribe.Enqueue((key, id));
        }

        private static string KeyOfTracked(Document doc) {
            if (doc == null || !doc.IsValidObject)
                return null;
            var key = AgentDocuments.Keys.KeyOf(doc);
            return tracked.ContainsKey(key) ? key : null;
        }

        private static void Describe(string key, IEnumerable<ElementId> ids) {
            var doc = tracked[key];
            var described = 0;
            foreach (var id in ids) {
                if (described++ < MaxImmediateDescriptions)
                    DescribeElement(doc, key, id);
                else
                    changedToDescribe.Enqueue((key, id));
            }
        }

        private static void DescribeElement(Document doc, string key, ElementId id) {
            try {
                var element = doc.GetElement(id);
                if (element != null)
                    Ledger.Describe(key, AgentIds.ToValue(id), InfoOf(element));
            }
            catch (Exception ex) {
                logger.Debug("Could not describe element {0} for the agent panel: {1}", id, ex.Message);
            }
        }

        private static AgentElementInfo InfoOf(Element element) {
            if (IsInternal(element))
                return new AgentElementInfo(AgentElementKind.Element, null, element.Name);
            var family = element as Family;
            var kind = element is ViewSheet ? AgentElementKind.Sheet
                : element is ViewSchedule ? AgentElementKind.Schedule
                : element is View ? AgentElementKind.View
                : family != null || element is ElementType ? AgentElementKind.FamilyOrType
                : AgentElementKind.Element;
            var category = family != null ? family.FamilyCategory?.Name : element.Category?.Name;
            var name = element is ViewSheet sheet ? sheet.SheetNumber + " - " + sheet.Name : element.Name;
            var typeName = element is ElementType type ? type.FamilyName : TypeNameOf(element);
            var levelId = element.LevelId;
            var levelName = levelId == null || levelId == ElementId.InvalidElementId
                ? null
                : element.Document.GetElement(levelId)?.Name;
            var isRegenerated = element is SpatialElement || element is SpatialElementTag || element is IndependentTag
                || element is Dimension || element is ViewSchedule;
            return new AgentElementInfo(kind, category, name, typeName, levelName, isRegenerated);
        }

        /// <summary>
        /// Whether Revit keeps this element for itself, such as the work plane grid, the sun
        /// settings or the viewport of a new view that is on no sheet. Such elements are listed
        /// like elements without a category.
        /// </summary>
        private static bool IsInternal(Element element) {
            if (element is ViewSchedule schedule && schedule.IsTitleblockRevisionSchedule)
                return true;
            if (element is Viewport viewport)
                return viewport.SheetId == ElementId.InvalidElementId;
            var category = element.Category;
            return category != null
                && (category.Id == new ElementId(BuiltInCategory.OST_IOSSketchGrid)
                    || category.Id == new ElementId(BuiltInCategory.OST_SunStudy));
        }

        private static string TypeNameOf(Element element) {
            var type = element.Document.GetElement(element.GetTypeId()) as ElementType;
            if (type == null)
                return null;
            return string.IsNullOrEmpty(type.FamilyName) ? type.Name : type.FamilyName + ": " + type.Name;
        }

        private static void OnIdling(object sender, IdlingEventArgs e) {
            Ledger.CloseBatch();
            if (changedToDescribe.Count == 0 && unreadToDescribe.Count == 0)
                return;
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < IdleSlice) {
                var changed = changedToDescribe.Count > 0;
                if (!changed && unreadToDescribe.Count == 0)
                    break;
                var (key, id) = changed ? changedToDescribe.Dequeue() : unreadToDescribe.Dequeue();
                if (tracked.TryGetValue(key, out var doc) && doc.IsValidObject && (changed || !Ledger.IsDescribed(key, AgentIds.ToValue(id))))
                    DescribeElement(doc, key, id);
            }
            if (changedToDescribe.Count > 0 || unreadToDescribe.Count > 0)
                e.SetRaiseWithoutDelay();
            else
                Ledger.NotifyDescribed();
        }

        private static void OnDocumentChanged(object sender, DocumentChangedEventArgs e) {
            try {
                if (AgentAwarenessWatch.Awareness.IsSuppressed || AgentRollbackMarker.IsWriting || reloadingLatest
                    || e.Operation == UndoOperation.TransactionRolledBack)
                    return;
                var key = KeyOfTracked(e.GetDocument());
                if (key == null)
                    return;
                var names = e.GetTransactionNames();
                var added = e.GetAddedElementIds();
                var modified = e.GetModifiedElementIds();
                Describe(key, added.Concat(modified));
                var part = PartOf(added, modified, e.GetDeletedElementIds());
                switch (e.Operation) {
                    case UndoOperation.TransactionUndone:
                        Ledger.Undo(key, names, part);
                        break;
                    case UndoOperation.TransactionRedone:
                        Ledger.Redo(key, names, part);
                        break;
                    case UndoOperation.TransactionGroupRolledBack:
                        Ledger.RollBack(key, names);
                        break;
                    default:
                        Ledger.Record(key, AgentChangeSource.User, names.FirstOrDefault(), part);
                        break;
                }
            }
            catch (Exception ex) {
                logger.Warn("Could not record a change for the agent panel: {0}", ex.Message);
            }
        }

        private static void OnDocumentSaved(object sender, DocumentSavedEventArgs e) {
            if (e.Status == RevitAPIEventStatus.Succeeded)
                Reset(e.Document, AgentBaselineCause.Saved);
        }

        private static void OnDocumentSavedAs(object sender, DocumentSavedAsEventArgs e) {
            if (e.Status == RevitAPIEventStatus.Succeeded)
                Reset(e.Document, AgentBaselineCause.Saved);
        }

        private static void OnDocumentSynchronizedWithCentral(object sender, DocumentSynchronizedWithCentralEventArgs e) {
            if (e.Status == RevitAPIEventStatus.Succeeded)
                Reset(e.Document, AgentBaselineCause.Synchronized);
        }

        private static void Reset(Document doc, AgentBaselineCause cause) {
            try {
                var key = KeyOfTracked(doc);
                if (key != null)
                    Ledger.Reset(key, doc.Title, cause, DateTime.UtcNow, AgentIds.HighestValue(doc));
            }
            catch (Exception ex) {
                logger.Warn("Could not reset the agent panel's changes: {0}", ex.Message);
            }
        }

        private static void OnDocumentReloadingLatest(object sender, DocumentReloadingLatestEventArgs e) {
            reloadingLatest = true;
        }

        private static void OnDocumentReloadedLatest(object sender, DocumentReloadedLatestEventArgs e) {
            reloadingLatest = false;
        }

        private static void OnDocumentClosed(object sender, DocumentClosedEventArgs e) {
            foreach (var key in tracked.Where(entry => !entry.Value.IsValidObject).Select(entry => entry.Key).ToList()) {
                tracked.Remove(key);
                Ledger.Forget(key);
            }
        }
    }
}
