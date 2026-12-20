using System;
using System.Collections.Generic;
using System.Linq;

using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

using pyRevitLabs.Json.Linq;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>
    /// Tracks the documents open in Revit: the keys agents name them by, and the background
    /// documents a run leaves behind, which it closes.
    /// </summary>
    /// <remarks>
    /// A background document is a non-linked document with no view open in Revit: one created
    /// with <c>NewProjectDocument</c> or <c>NewFamilyDocument</c>, or opened with
    /// <c>OpenDocumentFile</c> or <c>EditFamily</c>. A later run can't change it, because it was
    /// open when that run started, so leaving it open only holds memory. A session that leaked
    /// dozens of them ended in a native crash of Revit.
    /// Invariant: documents open when the run started, linked documents, and documents with an
    /// open view (such as one opened with <c>OpenAndActivateDocument</c>) are never closed.
    /// </remarks>
    internal static class AgentDocuments {
        /// <summary>The keys agents name open documents by in this Revit process.</summary>
        public static readonly AgentDocumentKeys Keys = new AgentDocumentKeys();

        public static List<Document> Snapshot(Autodesk.Revit.ApplicationServices.Application app) {
            return app.Documents.Cast<Document>().ToList();
        }

        /// <summary>
        /// Whether two references are the same open document. Documents are compared by Revit's
        /// identity, never by title or path, and a closed document matches nothing.
        /// </summary>
        public static bool IsSame(Document first, Document second) {
            if (first != null && ReferenceEquals(first, second))
                return true;
            try {
                return first != null && second != null && first.IsValidObject && second.IsValidObject && first.Equals(second);
            }
            catch (Exception) {
                return false;
            }
        }

        /// <summary>
        /// The active UI document when <paramref name="document"/> is the active document, or null:
        /// only the active document has the view and selection the user sees.
        /// </summary>
        public static UIDocument ActiveUIDocumentFor(UIApplication app, Document document) {
            var active = app.ActiveUIDocument;
            return active != null && IsSame(active.Document, document) ? active : null;
        }

        /// <summary>
        /// The refusal for a request whose document must be the active one: <c>wrong_document</c>,
        /// saying what needs it and that the user can switch. A document with no window can't be
        /// switched to, so its refusal points to a run instead.
        /// </summary>
        public static AgentException NotActive(Document document, string needsIt) {
            if (IsBackground(document))
                return new AgentException("wrong_document",
                    $"'{document.Title}' is open without a window, so it can't become the active document in Revit, and {needsIt}. "
                    + "Read or change it with a run instead.");
            return new AgentException("wrong_document",
                $"'{document.Title}' isn't the active document in Revit, and {needsIt}. "
                + $"Ask the user to switch to '{document.Title}'.");
        }

        public static bool IsBackground(Document doc) {
            if (doc.IsLinked)
                return false;
            try {
                return new UIDocument(doc).GetOpenUIViews().Count == 0;
            }
            catch (Exception) {
                return false;
            }
        }

        /// <summary>
        /// The open documents that weren't open in <paramref name="openAtStart"/>, links left out:
        /// the ones a run opened or created and left open.
        /// </summary>
        public static List<Document> OpenedSince(Autodesk.Revit.ApplicationServices.Application app, IReadOnlyCollection<Document> openAtStart) {
            return app.Documents.Cast<Document>()
                .Where(open => !open.IsLinked && !openAtStart.Any(before => before.Equals(open)))
                .ToList();
        }

        /// <summary>
        /// Closes, without saving, every background document that wasn't open when the run
        /// started. Must run on the Revit main thread after the run guard is disposed.
        /// </summary>
        /// <returns>The closed documents' titles, and any that refused to close.</returns>
        public static JObject CloseLeftovers(Autodesk.Revit.ApplicationServices.Application app, IReadOnlyCollection<Document> openAtStart) {
            var leftovers = OpenedSince(app, openAtStart).Where(IsBackground).ToList();
            var closed = new JArray();
            var failed = new JArray();
            foreach (var leftover in leftovers) {
                var title = leftover.Title;
                try {
                    if (leftover.Close(false))
                        closed.Add(title);
                    else
                        failed.Add(title);
                }
                catch (Exception ex) {
                    failed.Add($"{title}: {ex.Message}");
                }
            }
            return new JObject { ["closed"] = closed, ["failed"] = failed };
        }

        /// <summary>
        /// Lists every open document, linked models included, for <c>get_context</c>.
        /// </summary>
        /// <remarks>
        /// Invariant: a document outside the session is listed by key and title only, with
        /// <c>in_session</c> false. Its file path stays out, so the user's consent to a session
        /// doesn't also hand over where other models live. <paramref name="isInSession"/> says which
        /// documents the session holds. Pass <paramref name="withPaths"/> only
        /// for the host's own matching, never for output an agent reads.
        /// </remarks>
        public static JArray Describe(UIApplication uiApp, Func<Document, bool> isInSession, bool withPaths = false) {
            var active = uiApp.ActiveUIDocument?.Document;
            return new JArray(uiApp.Application.Documents.Cast<Document>().Select(open => {
                var inSession = isInSession(open);
                var described = new JObject {
                    ["key"] = Keys.KeyOf(open),
                    ["title"] = open.Title,
                    ["in_session"] = inSession,
                };
                if (inSession || withPaths)
                    described["path"] = open.PathName;
                described["active"] = active != null && active.Equals(open);
                described["linked"] = open.IsLinked;
                described["background"] = IsBackground(open);
                described["modified"] = open.IsModified;
                return described;
            }));
        }
    }

    /// <summary>
    /// The keys agents name open documents by: <c>key</c> in the context's
    /// <c>open_documents</c> and <c>document</c>.
    /// </summary>
    /// <remarks>
    /// A key is an opaque id given to a document the first time it is described. Titles aren't
    /// unique and unsaved documents have no path, so neither can name a document.
    /// Invariants: a key names one document for the life of the process and is never given to
    /// another. A closed document's key names nothing, and the same file opened again gets a new
    /// key, so element ids read before it closed are never applied to what replaced it.
    /// Keys carry a token drawn once per instance, so a key an agent kept from an earlier Revit
    /// process is refused as unknown instead of naming whichever document the new process
    /// describes first.
    /// Comparing documents uses the Revit API, so call members on the Revit main thread.
    /// </remarks>
    internal sealed class AgentDocumentKeys {
        private const string Prefix = "doc-";

        private readonly object sync = new object();
        private readonly List<(Document Document, string Key)> known = new List<(Document, string)>();
        private readonly string processToken = Guid.NewGuid().ToString("N").Substring(0, 12);
        private int issued;

        /// <summary>The document's key, given now if it has none yet.</summary>
        public string KeyOf(Document document) {
            if (document == null)
                throw new ArgumentNullException(nameof(document));
            lock (sync) {
                ForgetClosed();
                foreach (var entry in known)
                    if (AgentDocuments.IsSame(entry.Document, document))
                        return entry.Key;
                var key = Prefix + processToken + "-" + ++issued;
                known.Add((document, key));
                return key;
            }
        }

        /// <summary>The open document <paramref name="key"/> names, or null when it names none.</summary>
        public Document Find(string key) {
            if (string.IsNullOrEmpty(key))
                return null;
            lock (sync) {
                ForgetClosed();
                foreach (var entry in known)
                    if (entry.Key == key)
                        return entry.Document;
                return null;
            }
        }

        private void ForgetClosed() {
            known.RemoveAll(entry => !IsOpen(entry.Document));
        }

        private static bool IsOpen(Document document) {
            try {
                return document.IsValidObject;
            }
            catch (Exception) {
                return false;
            }
        }
    }
}
