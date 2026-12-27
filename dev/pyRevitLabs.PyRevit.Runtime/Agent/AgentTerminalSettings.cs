using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>
    /// A terminal the agent panel shows, as its view model sees it.
    /// </summary>
    internal interface IAgentTerminal : IDisposable {
        /// <summary>The element that shows the terminal.</summary>
        object View { get; }

        /// <summary>Whether the command has ended or never started.</summary>
        bool HasEnded { get; }

        /// <summary>Raised on the UI thread when <see cref="HasEnded"/> becomes true.</summary>
        event Action Ended;

        void ApplyTheme(bool dark);
    }

    /// <summary>
    /// What the agent panel's terminal offers: whether there is one, the user's commands and the
    /// folder they start in.
    /// </summary>
    internal sealed class AgentTerminalSettings {
        public static readonly AgentTerminalSettings Off =
            new AgentTerminalSettings(false, new Dictionary<string, string>(), string.Empty);

        public AgentTerminalSettings(bool enabled, IDictionary<string, string> commands, string folder) {
            Enabled = enabled;
            Commands = commands
                .Where(entry => !string.IsNullOrWhiteSpace(entry.Key) && !string.IsNullOrWhiteSpace(entry.Value))
                .ToList();
            Folder = folder;
        }

        public bool Enabled { get; }
        public IList<KeyValuePair<string, string>> Commands { get; }
        public string Folder { get; }
    }

    /// <summary>
    /// The command line a terminal starts: Windows PowerShell, running the user's command when
    /// there is one and staying open after it.
    /// </summary>
    /// <remarks>
    /// Invariant: PowerShell is named by its full path, so a <c>powershell.exe</c> in the
    /// terminal's folder can't take its place.
    /// </remarks>
    internal static class AgentTerminalCommandLine {
        public static string For(string command) {
            var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            var line = Quote(shell) + " -NoLogo";
            return string.IsNullOrWhiteSpace(command) ? line : line + " -NoExit -Command " + Quote(command);
        }

        private static string Quote(string argument) {
            var quoted = new StringBuilder("\"");
            var backslashes = 0;
            foreach (var character in argument) {
                if (character == '\\') {
                    backslashes++;
                    continue;
                }
                if (character == '"')
                    quoted.Append('\\', backslashes * 2 + 1);
                else
                    quoted.Append('\\', backslashes);
                quoted.Append(character);
                backslashes = 0;
            }
            return quoted.Append('\\', backslashes * 2).Append('"').ToString();
        }
    }
}
