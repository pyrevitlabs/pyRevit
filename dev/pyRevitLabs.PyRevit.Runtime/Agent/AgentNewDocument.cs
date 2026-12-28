using System.IO;
using System.Linq;

using pyRevitLabs.Json.Linq;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>
    /// The validated parameters of a request that creates a document: where the new model is saved
    /// and the template it starts from.
    /// </summary>
    /// <remarks>
    /// Everything that doesn't need Revit lives here, so a test project can compile it: path and
    /// template validation, and finding the default family template in a folder.
    /// </remarks>
    internal sealed class AgentNewDocument {
        /// <summary>
        /// Longest <c>path</c> or <c>template</c> accepted: well past the 260 characters of a classic Windows path,
        /// and short enough that two of them and a title leave the approval prompt's buttons on the screen.
        /// </summary>
        public const int MaxPathLength = 400;

        public string Path { get; }
        public string Title { get; }
        public string Template { get; }

        private AgentNewDocument(string path, string template, string title) {
            Path = path;
            Title = title;
            Template = template;
        }

        /// <summary>Parses a <c>create_project</c> request.</summary>
        /// <exception cref="AgentException">
        /// <c>invalid_params</c> when the path isn't a fully qualified <c>.rvt</c> path, or when
        /// <see cref="RequireReadable"/> refuses it or the template.
        /// </exception>
        public static AgentNewDocument ParseProject(JObject parameters) {
            return Parse(parameters, ".rvt", null);
        }

        /// <summary>Parses a <c>create_family</c> request.</summary>
        /// <exception cref="AgentException">
        /// <c>invalid_params</c> when the path isn't a fully qualified <c>.rfa</c> path, or when a template is
        /// named that isn't a <c>.rft</c> file, or when <see cref="RequireReadable"/> refuses either.
        /// </exception>
        public static AgentNewDocument ParseFamily(JObject parameters) {
            return Parse(parameters, ".rfa", ".rft");
        }

        private static AgentNewDocument Parse(JObject parameters, string extension, string templateExtension) {
            var path = AgentParams.Get<string>(parameters, "path");
            if (string.IsNullOrWhiteSpace(path))
                throw new AgentException("invalid_params", $"'path' is required: the {extension} file to create.");
            RequireReadable(path, "path");
            if (!IsFullyQualified(path) || !path.EndsWith(extension, System.StringComparison.OrdinalIgnoreCase))
                throw new AgentException("invalid_params", $"'path' must be an absolute path ending in {extension}, with a drive or network share.");

            var template = AgentParams.Get<string>(parameters, "template");
            if (string.IsNullOrWhiteSpace(template))
                template = null;
            else
                RequireReadable(template, "template");
            if (template != null && templateExtension != null && !template.EndsWith(templateExtension, System.StringComparison.OrdinalIgnoreCase))
                throw new AgentException("invalid_params", $"The template must be a {templateExtension} file, not '{template}'.");
            return new AgentNewDocument(path, template, AgentRequestText.Title(parameters));
        }

        /// <summary>
        /// Checks the named files on disk. Parsing doesn't, so call this once the request is allowed.
        /// </summary>
        /// <exception cref="AgentException">
        /// <c>invalid_params</c> when the path's folder doesn't exist, its file does, or the named template doesn't.
        /// </exception>
        public void RequireFiles() {
            var folder = System.IO.Path.GetDirectoryName(Path);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                throw new AgentException("invalid_params", $"The folder '{folder}' does not exist. Create it first.");
            if (File.Exists(Path))
                throw new AgentException("invalid_params", $"'{Path}' already exists. Choose a path that doesn't exist.");
            if (Template != null && !File.Exists(Template))
                throw new AgentException("invalid_params", $"The template '{Template}' does not exist.");
        }

        /// <param name="defaultTemplate">
        /// Revit's default project template, used when the request named none; may be empty when
        /// Revit has none configured.
        /// </param>
        /// <returns>The template to create the project from.</returns>
        /// <exception cref="AgentException">
        /// <c>invalid_params</c> when no template was named and the default is missing.
        /// </exception>
        public string ResolveTemplate(string defaultTemplate) {
            if (Template != null)
                return Template;
            if (string.IsNullOrWhiteSpace(defaultTemplate))
                throw new AgentException("invalid_params", "Revit has no default project template. Pass 'template'.");
            if (!File.Exists(defaultTemplate))
                throw new AgentException("invalid_params", $"Revit's default template '{defaultTemplate}' does not exist. Pass 'template'.");
            return defaultTemplate;
        }

        /// <param name="familyTemplatePath">
        /// Revit's family template folder, which may hold the language folders or the templates themselves.
        /// </param>
        /// <returns>The template to create the family from: the one named, else the default Generic Model template.</returns>
        /// <exception cref="AgentException">
        /// <c>invalid_params</c> when no template was named and the default isn't found.
        /// </exception>
        public string ResolveFamilyTemplate(string familyTemplatePath) {
            return Template ?? FindDefaultFamilyTemplate(familyTemplatePath);
        }

        /// <summary>
        /// Finds the Generic Model family template in the folder or its language folders, by its English
        /// file names; the metric one is used only when no folder has the other.
        /// </summary>
        /// <exception cref="AgentException">
        /// <c>invalid_params</c> asking for an explicit template, and naming the folders searched or the one that can't be read.
        /// </exception>
        public static string FindDefaultFamilyTemplate(string familyTemplatePath) {
            if (string.IsNullOrWhiteSpace(familyTemplatePath) || !Directory.Exists(familyTemplatePath))
                throw new AgentException("invalid_params",
                    $"Revit has no family template folder ('{familyTemplatePath}'). Pass 'template': the path of a .rft file.");
            string[] languageFolders;
            try {
                languageFolders = Directory.GetDirectories(familyTemplatePath);
            }
            catch (System.Exception ex) when (ex is IOException || ex is System.UnauthorizedAccessException) {
                throw new AgentException("invalid_params",
                    $"Revit's family template folder '{familyTemplatePath}' could not be read: {ex.Message} Pass 'template': the path of a .rft file.");
            }
            var searched = new[] { familyTemplatePath }
                .Concat(languageFolders.OrderBy(folder => folder, System.StringComparer.OrdinalIgnoreCase))
                .ToList();
            var found = DefaultFamilyTemplateNames
                .SelectMany(name => searched.Select(folder => System.IO.Path.Combine(folder, name)))
                .FirstOrDefault(File.Exists);
            if (found != null)
                return found;
            throw new AgentException("invalid_params",
                $"No default family template found: looked for {string.Join(" or ", DefaultFamilyTemplateNames.Select(name => $"'{name}'"))} in "
                + string.Join(", ", searched.Select(folder => $"'{folder}'")) + ". Pass 'template': the path of a .rft file.");
        }

        private static readonly string[] DefaultFamilyTemplateNames = { "Generic Model.rft", "Metric Generic Model.rft" };

        /// <summary>
        /// Refuses a path that the approval prompt would show differently from the file Windows opens: one with
        /// line breaks or other control or format characters, or with a <c>.</c> or <c>..</c> folder. Also refuses one
        /// too long to show, see <see cref="MaxPathLength"/>.
        /// </summary>
        /// <remarks>
        /// Works on the text alone: <c>Path.GetFullPath</c> can read the disk, which must wait until the request is allowed.
        /// </remarks>
        /// <exception cref="AgentException"><c>invalid_params</c> naming the parameter.</exception>
        internal static void RequireReadable(string path, string name) {
            if (path.Length > MaxPathLength)
                throw new AgentException("invalid_params", $"'{name}' is longer than {MaxPathLength} characters. Use a shorter path.");
            if (AgentRequestText.NeedsCleaning(path))
                throw new AgentException("invalid_params", $"'{name}' contains a line break or another control or format character. Use a path without them.");
            if (path.Split('\\', '/').Select(folder => folder.TrimEnd(' ')).Any(folder => folder == "." || folder == ".."))
                throw new AgentException("invalid_params", $"'{name}' contains a '.' or '..' folder. Pass the resolved path.");
        }

        /// <exception cref="AgentException"><c>invalid_params</c> when .NET Framework refuses the path's length.</exception>
        internal static bool IsFullyQualified(string path) {
            try {
                var root = System.IO.Path.GetPathRoot(path);
                if (root == null || root.Length < 3)
                    return false;
                var driveRoot = root[1] == ':' && IsSeparator(root[2]);
                var networkRoot = IsSeparator(root[0]) && IsSeparator(root[1]);
                return driveRoot || networkRoot;
            }
            catch (System.ArgumentException) {
                return false;
            }
            catch (PathTooLongException) {
                throw new AgentException("invalid_params", "'path' is too long for Windows. Choose a shorter one.");
            }
        }

        private static bool IsSeparator(char c) => c == '\\' || c == '/';
    }
}
