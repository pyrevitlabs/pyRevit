using System.IO;

using pyRevitLabs.Json.Linq;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>
    /// The validated parameters of a request that creates a document: where the new model is saved
    /// and the template it starts from.
    /// </summary>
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
            return Parse(parameters, ".rvt");
        }

        private static AgentNewDocument Parse(JObject parameters, string extension) {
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

        private static bool IsFullyQualified(string path) {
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
