using System.IO;

using pyRevitLabs.Json.Linq;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>
    /// The validated parameters of a <c>create_project</c> request: where the new model is saved
    /// and the template it starts from.
    /// </summary>
    internal sealed class AgentNewProject {
        public string Path { get; }
        public string Template { get; }

        private AgentNewProject(string path, string template) {
            Path = path;
            Template = template;
        }

        /// <param name="defaultTemplate">
        /// Revit's default project template, used when the request names none; may be empty when
        /// Revit has none configured.
        /// </param>
        /// <exception cref="AgentException">
        /// <c>invalid_params</c> when the path isn't an absolute <c>.rvt</c> path whose folder exists and
        /// whose file doesn't, or when the template doesn't exist.
        /// </exception>
        public static AgentNewProject Parse(JObject parameters, string defaultTemplate) {
            var path = AgentParams.Get<string>(parameters, "path");
            if (string.IsNullOrWhiteSpace(path))
                throw new AgentException("invalid_params", "'path' is required: the .rvt file to create.");
            if (!System.IO.Path.IsPathRooted(path) || !path.EndsWith(".rvt", System.StringComparison.OrdinalIgnoreCase))
                throw new AgentException("invalid_params", "'path' must be an absolute path ending in .rvt.");
            var folder = System.IO.Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                throw new AgentException("invalid_params", $"The folder '{folder}' does not exist. Create it first.");
            if (File.Exists(path))
                throw new AgentException("invalid_params", $"'{path}' already exists. Choose a path that doesn't exist.");

            var template = AgentParams.Get<string>(parameters, "template");
            if (string.IsNullOrWhiteSpace(template))
                template = defaultTemplate;
            if (string.IsNullOrWhiteSpace(template))
                throw new AgentException("invalid_params", "Revit has no default project template. Pass 'template'.");
            if (!File.Exists(template))
                throw new AgentException("invalid_params", $"The template '{template}' does not exist.");
            return new AgentNewProject(path, template);
        }
    }
}
