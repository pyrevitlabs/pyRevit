using System;
using System.Collections.Generic;
using System.Linq;

namespace pyRevitCLI {
    /// <summary>The text the CLI prints when a command can't run.</summary>
    internal static class PyRevitCLIErrors {
        /// <summary>The help page of the configs command group named by <paramref name="word"/>.</summary>
        /// <returns><see cref="PyRevitCLICommandType.Configs"/> when the word names no group.</returns>
        internal static PyRevitCLICommandType ConfigsGroupHelpType(string word) => word switch {
            "routes" => PyRevitCLICommandType.ConfigsRoutes,
            "agent" => PyRevitCLICommandType.ConfigsAgent,
            "telemetry" => PyRevitCLICommandType.ConfigsTelemetry,
            "apptelemetry" => PyRevitCLICommandType.ConfigsAppTelemetry,
            _ => PyRevitCLICommandType.Configs,
        };

        /// <summary>
        /// What to tell the user when <c>pyrevit configs</c> fell through to the
        /// <c>&lt;option_path&gt;</c> form with a path that isn't <c>section:option</c>.
        /// </summary>
        /// <remarks>
        /// A path naming a configs command group (<c>agent unlock</c> with no setting) is a command
        /// missing an argument, so it gets that group's usage instead of the section:option hint.
        /// </remarks>
        internal static string InvalidOptionPathMessage(string optionPath, string optionValue) {
            var group = ConfigsGroupHelpType(optionPath);
            var usage = group == PyRevitCLICommandType.Configs ? null : PyRevitCLIAppHelps.HelpText(group);
            if (usage != null) {
                var command = string.IsNullOrEmpty(optionValue) ? optionPath : optionPath + " " + optionValue;
                return $"Error: \"pyrevit configs {command}\" is incomplete or not a valid command."
                    + Environment.NewLine + Environment.NewLine + usage;
            }
            return $"Error: \"{optionPath}\" is neither a configs command nor a \"section:option\" path. "
                + "Run 'pyrevit configs --help' to list the configs commands.";
        }

        /// <summary>
        /// The text the CLI prints for an error that ended a command, including the reasons it
        /// wraps, which often say what to fix. A reason a message above it already quotes is not
        /// repeated. With <paramref name="debug"/>, the full chain with stack traces.
        /// </summary>
        internal static string DescribeException(Exception ex, bool debug) {
            if (debug)
                return ex.ToString();
            var messages = new List<string>();
            for (var current = ex; current != null; current = current.InnerException)
                if (!messages.Any(message => message.Contains(current.Message)))
                    messages.Add(current.Message);
            return string.Join(Environment.NewLine, messages)
                + Environment.NewLine + "Run with \"--debug\" option to see debug messages";
        }
    }
}
