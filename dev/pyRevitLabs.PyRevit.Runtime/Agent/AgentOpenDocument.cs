using System;
using System.IO;

using pyRevitLabs.Json.Linq;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>
    /// The validated parameters of an <c>open_document</c> request: the existing project or family
    /// file to open.
    /// </summary>
    /// <remarks>
    /// Everything that doesn't need Revit lives here, so a test project can compile it.
    /// </remarks>
    internal sealed class AgentOpenDocument {
        public string Path { get; }
        public string Title { get; }

        private AgentOpenDocument(string path, string title) {
            Path = path;
            Title = title;
        }

        /// <exception cref="AgentException">
        /// <c>invalid_params</c> when the path isn't a fully qualified <c>.rvt</c> or <c>.rfa</c> path, or
        /// <see cref="AgentNewDocument.RequireReadable"/> refuses it.
        /// </exception>
        public static AgentOpenDocument Parse(JObject parameters) {
            var path = AgentParams.Get<string>(parameters, "path");
            if (string.IsNullOrWhiteSpace(path))
                throw new AgentException("invalid_params", "'path' is required: the .rvt or .rfa file to open.");
            AgentNewDocument.RequireReadable(path, "path");
            if (!AgentNewDocument.IsFullyQualified(path))
                throw new AgentException("invalid_params", "'path' must be an absolute path with a drive or network share.");
            if (!path.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".rfa", StringComparison.OrdinalIgnoreCase))
                throw new AgentException("invalid_params", "'path' must end in .rvt or .rfa.");
            return new AgentOpenDocument(path, AgentRequestText.Title(parameters));
        }

        /// <summary>
        /// Checks that the file exists. Parsing doesn't, so call this once the request is allowed.
        /// </summary>
        /// <exception cref="AgentException"><c>invalid_params</c> when there is no such file.</exception>
        public void RequireFile() {
            if (!File.Exists(Path))
                throw new AgentException("invalid_params", $"'{Path}' does not exist.");
        }

        /// <summary>
        /// Whether the path may hold a Windows short name, such as <c>PROGRA~1</c>, which only the disk can expand.
        /// </summary>
        public bool MayHoldShortName => Path.IndexOf('~') >= 0;

        /// <summary>
        /// Whether an open document's path names the requested file, as far as that shows without touching the
        /// requested file, so it is safe before the request is allowed. A path that may hold a short name
        /// matches by its text only; <see cref="IsSamePath"/> decides those once the request is allowed.
        /// </summary>
        public bool MatchesWithoutDisk(string openPath) {
            return MayHoldShortName ? string.Equals(openPath, Path, StringComparison.OrdinalIgnoreCase) : IsSamePath(openPath, Path);
        }

        /// <summary>
        /// Whether two paths name the same file: compared by full path, ignoring case, since Windows
        /// does. An empty path, as an unsaved document has, matches nothing.
        /// </summary>
        /// <remarks>
        /// Important: a path with a short name is expanded on disk, so call this with a requested path only
        /// once the request is allowed.
        /// </remarks>
        public static bool IsSamePath(string first, string second) {
            if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second))
                return false;
            try {
                return string.Equals(System.IO.Path.GetFullPath(first), System.IO.Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) {
                return false;
            }
        }

        /// <summary>
        /// The refusal for a workshared project, which an agent never opens: opening one would touch
        /// the central model or create a local copy the user didn't ask for.
        /// </summary>
        public static AgentException WorksharedRefusal(string path) {
            return new AgentException("invalid_params",
                $"'{path}' is a workshared project, and agents don't open central or workshared files. Ask the user to open it in Revit "
                + "with Create New Local, then work in that document.");
        }
    }
}
