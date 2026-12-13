using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>
    /// Revit-free matching of a <c>document</c> value that isn't a key against the open documents'
    /// titles and paths, so the refusal can tell the caller which key it meant.
    /// </summary>
    /// <remarks>
    /// Invariant: requests name documents only by key. A title or path never selects a document;
    /// it only fills the hint in <c>unknown_document</c>, because titles aren't unique and an
    /// unsaved document has no path.
    /// A value with a directory separator is a path and is compared, normalised, with a document's
    /// path only; anything else is a title and is compared with its title only. Both ignore case.
    /// </remarks>
    internal static class AgentDocumentBinding {
        /// <summary>
        /// The <c>document</c> the MCP server sends for a query that names none. It is no document's
        /// key, so a host that doesn't know it refuses it as <c>unknown_document</c>.
        /// </summary>
        public const string NoDocumentKey = "none";

        /// <returns>
        /// Whether the request runs with no document: <paramref name="key"/> is
        /// <see cref="NoDocumentKey"/> and the request is a query run. For any other request it is
        /// an ordinary key, which no document has.
        /// </returns>
        /// <param name="runMode">The mode of a <c>run</c> request, or null for other requests.</param>
        /// <param name="anyDocumentOpen">
        /// Whether Revit has a document open, links aside; only called for <see cref="NoDocumentKey"/>.
        /// </param>
        /// <exception cref="AgentException">
        /// <c>invalid_params</c> for a query that names none while a document is open, so it
        /// never runs in a document the caller didn't choose.
        /// </exception>
        public static bool IsNoDocument(string key, AgentRunMode? runMode, Func<bool> anyDocumentOpen) {
            if (key != NoDocumentKey || runMode != AgentRunMode.Query)
                return false;
            if (anyDocumentOpen())
                throw new AgentException("invalid_params",
                    "'document' is required: the key of the document to work in, from get_context's open_documents.");
            return true;
        }

        public static bool Matches(string requested, string title, string path) {
            if (string.IsNullOrWhiteSpace(requested))
                return false;
            if (!LooksLikePath(requested))
                return string.Equals(requested, title, StringComparison.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(path))
                return false;
            return string.Equals(Normalize(requested), Normalize(path), StringComparison.OrdinalIgnoreCase);
        }

        /// <returns>
        /// The one open document whose title or path <paramref name="requested"/> is, or null
        /// when none or several are.
        /// </returns>
        public static (string Key, string Title, string Path)? Named(
            string requested, IEnumerable<(string Key, string Title, string Path)> open) {
            var matches = open.Where(document => Matches(requested, document.Title, document.Path)).Take(2).ToList();
            return matches.Count == 1 ? matches[0] : ((string, string, string)?)null;
        }

        private static bool LooksLikePath(string value) {
            return value.IndexOf('\\') >= 0 || value.IndexOf('/') >= 0;
        }

        private static string Normalize(string path) {
            try {
                return Path.GetFullPath(path).TrimEnd('\\', '/');
            }
            catch (Exception) {
                return path.TrimEnd('\\', '/');
            }
        }
    }
}
