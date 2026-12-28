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
    /// A folder a terminal can start in.
    /// </summary>
    /// <remarks>
    /// Invariant: only pyRevit's own folder is created. A folder the user configured is reported
    /// when it is missing, since an empty one in its place would start an agent without the
    /// instructions the user keeps there.
    /// </remarks>
    internal sealed class AgentTerminalFolder {
        /// <param name="name">What the user calls the folder, or null for the default one.</param>
        /// <param name="path">The folder's path, environment variables expanded.</param>
        /// <param name="isOwned">Whether it is pyRevit's own folder, not one the user configured.</param>
        public AgentTerminalFolder(string name, string path, bool isOwned = false) {
            Name = name;
            Path = path;
            IsOwned = isOwned;
        }

        public string Name { get; }
        public string Path { get; }
        public bool IsOwned { get; }

        /// <exception cref="DirectoryNotFoundException">The user's folder doesn't exist.</exception>
        public void Prepare() {
            if (IsOwned)
                Directory.CreateDirectory(Path);
            else if (!Directory.Exists(Path))
                throw new DirectoryNotFoundException("The folder doesn't exist. Create it, or change it in pyRevit Settings.");
        }
    }

    /// <summary>
    /// What the agent panel's terminal offers: whether there is one, the user's commands and the
    /// folders they can start in.
    /// </summary>
    internal sealed class AgentTerminalSettings {
        public static readonly AgentTerminalSettings Off =
            new AgentTerminalSettings(false, new Dictionary<string, string>(), new AgentTerminalFolder(null, string.Empty));

        public AgentTerminalSettings(
            bool enabled, IDictionary<string, string> commands, AgentTerminalFolder defaultFolder,
            IDictionary<string, string> namedFolders = null) {
            Enabled = enabled;
            Commands = Named(commands).ToList();
            DefaultFolder = defaultFolder;
            NamedFolders = Named(namedFolders ?? new Dictionary<string, string>())
                .Select(entry => new AgentTerminalFolder(entry.Key, entry.Value))
                .ToList();
        }

        public bool Enabled { get; }
        public IList<KeyValuePair<string, string>> Commands { get; }

        /// <summary>The folder a terminal starts in unless the user picks another.</summary>
        public AgentTerminalFolder DefaultFolder { get; }

        /// <summary>The other folders the user can pick; empty when none are configured.</summary>
        public IList<AgentTerminalFolder> NamedFolders { get; }

        private static IEnumerable<KeyValuePair<string, string>> Named(IDictionary<string, string> entries) {
            return entries.Where(entry => !string.IsNullOrWhiteSpace(entry.Key) && !string.IsNullOrWhiteSpace(entry.Value));
        }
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
