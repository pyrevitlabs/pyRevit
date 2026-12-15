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
        public string Path { get; }
        public string Template { get; }

        private AgentNewDocument(string path, string template) {
            Path = path;
            Template = template;
        }

        /// <summary>Parses a <c>create_project</c> request.</summary>
        /// <exception cref="AgentException">
        /// <c>invalid_params</c> when the path isn't a fully qualified <c>.rvt</c> path whose folder exists and
        /// whose file doesn't, or when a template is named that doesn't exist.
        /// </exception>
        public static AgentNewDocument ParseProject(JObject parameters) {
            return Parse(parameters, ".rvt", null);
        }

        /// <summary>Parses a <c>create_family</c> request.</summary>
        /// <exception cref="AgentException">
        /// <c>invalid_params</c> when the path isn't a fully qualified <c>.rfa</c> path whose folder exists and
        /// whose file doesn't, or when a template is named that isn't an existing <c>.rft</c> file.
        /// </exception>
        public static AgentNewDocument ParseFamily(JObject parameters) {
            return Parse(parameters, ".rfa", ".rft");
        }

        private static AgentNewDocument Parse(JObject parameters, string extension, string templateExtension) {
            var path = AgentParams.Get<string>(parameters, "path");
            if (string.IsNullOrWhiteSpace(path))
                throw new AgentException("invalid_params", $"'path' is required: the {extension} file to create.");
            if (!IsFullyQualified(path) || !path.EndsWith(extension, System.StringComparison.OrdinalIgnoreCase))
                throw new AgentException("invalid_params", $"'path' must be an absolute path ending in {extension}, with a drive or network share.");
            var folder = System.IO.Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                throw new AgentException("invalid_params", $"The folder '{folder}' does not exist. Create it first.");
            if (File.Exists(path))
                throw new AgentException("invalid_params", $"'{path}' already exists. Choose a path that doesn't exist.");

            var template = AgentParams.Get<string>(parameters, "template");
            if (string.IsNullOrWhiteSpace(template))
                template = null;
            else if (templateExtension != null && !template.EndsWith(templateExtension, System.StringComparison.OrdinalIgnoreCase))
                throw new AgentException("invalid_params", $"The template must be a {templateExtension} file, not '{template}'.");
            else if (!File.Exists(template))
                throw new AgentException("invalid_params", $"The template '{template}' does not exist.");
            return new AgentNewDocument(path, template);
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
            var template = Template ?? defaultTemplate;
            if (string.IsNullOrWhiteSpace(template))
                throw new AgentException("invalid_params", "Revit has no default project template. Pass 'template'.");
            if (!File.Exists(template))
                throw new AgentException("invalid_params", $"The template '{template}' does not exist.");
            return template;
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
        /// Finds the Generic Model family template in the folder, then in its language folders.
        /// </summary>
        /// <exception cref="AgentException">
        /// <c>invalid_params</c> naming the folders searched and asking for an explicit template.
        /// </exception>
        public static string FindDefaultFamilyTemplate(string familyTemplatePath) {
            if (string.IsNullOrWhiteSpace(familyTemplatePath) || !Directory.Exists(familyTemplatePath))
                throw new AgentException("invalid_params",
                    $"Revit has no family template folder ('{familyTemplatePath}'). Pass 'template': the path of a .rft file.");
            var searched = new[] { familyTemplatePath }
                .Concat(Directory.GetDirectories(familyTemplatePath).OrderBy(folder => folder, System.StringComparer.OrdinalIgnoreCase))
                .ToList();
            var found = searched
                .SelectMany(folder => DefaultFamilyTemplateNames.Select(name => System.IO.Path.Combine(folder, name)))
                .FirstOrDefault(File.Exists);
            if (found != null)
                return found;
            throw new AgentException("invalid_params",
                $"No default family template found: looked for {string.Join(" or ", DefaultFamilyTemplateNames.Select(name => $"'{name}'"))} in "
                + string.Join(", ", searched.Select(folder => $"'{folder}'")) + ". Pass 'template': the path of a .rft file.");
        }

        private static readonly string[] DefaultFamilyTemplateNames = { "Generic Model.rft", "Metric Generic Model.rft" };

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
        }

        private static bool IsSeparator(char c) => c == '\\' || c == '/';
    }
}
