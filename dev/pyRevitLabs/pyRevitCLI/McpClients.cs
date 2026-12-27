using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Text;
using System.Text.RegularExpressions;

using pyRevitLabs.Common;
using pyRevitLabs.Json;
using pyRevitLabs.Json.Linq;

using Console = Colorful.Console;

namespace pyRevitCLI {
    /// <summary>
    /// One MCP client that <c>pyrevit mcp install|uninstall</c> can register the pyrevit server with.
    /// </summary>
    /// <remarks>
    /// Adding a client means adding a subclass to <see cref="All"/>; nothing else switches on
    /// <see cref="McpClientKind"/>.
    /// </remarks>
    internal abstract class McpClient {
        public static readonly IReadOnlyList<McpClient> All = new McpClient[] {
            new ClaudeMcpClient(),
            new CodexMcpClient(),
            new CursorMcpClient(),
            new VSCodeMcpClient(),
            new OpenCodeMcpClient(),
            new CopilotMcpClient(),
        };

        /// <summary>
        /// The tool timeout written for clients whose own default is too short for a run. Matches the longest
        /// agent script timeout_s; the approval wait runs outside timeout_s.
        /// </summary>
        public const int ToolTimeoutSeconds = 3600;

        public static McpClient For(McpClientKind kind) {
            return All.First(client => client.Kind == kind);
        }

        public abstract McpClientKind Kind { get; }

        public void Install(string command, bool project) {
            if (project)
                RejectLinkedProjectTargets();
            InstallRegistration(command, project);
        }

        protected abstract void InstallRegistration(string command, bool project);

        /// <summary>
        /// Whether registering runs the client's own command line tool, which setup refuses from an elevated shell.
        /// </summary>
        public virtual bool UsesClientCli => false;

        /// <summary>
        /// A reason registering this client must not be attempted now, or null. Setup skips a client that has one.
        /// </summary>
        public virtual string BlockingProblem => null;

        /// <summary>
        /// Whether this shell is elevated. Replaced by tests.
        /// </summary>
        internal static Func<bool> Elevated = IsElevated;

        private static bool IsElevated() {
            using (var identity = System.Security.Principal.WindowsIdentity.GetCurrent()) {
                return new System.Security.Principal.WindowsPrincipal(identity)
                    .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
        }

        /// <summary>
        /// Registers at user scope, resolving the client's config below <paramref name="home"/> and
        /// <paramref name="appData"/> instead of the real profile folders.
        /// </summary>
        /// <remarks>
        /// Clients configured through their own CLI ignore both folders; the CLI decides where it writes.
        /// </remarks>
        public virtual void InstallToUserProfile(string command, string home, string appData) {
            Install(command, project: false);
        }

        public void Uninstall(bool project) {
            if (project)
                RejectLinkedProjectTargets();
            var server = PyRevitCLIAgentCmds.McpServerName;
            Console.WriteLine(RemoveRegistration(project)
                ? $"Removed MCP server \"{server}\" from {Kind}."
                : $"No MCP server \"{server}\" is registered with {Kind}.");
        }

        /// <summary>
        /// Removes the user-level registration for the uninstaller.
        /// </summary>
        /// <param name="ownedOnly">
        /// Keeps a registration whose command is not this <c>pyrevit.exe</c>, or can't be read.
        /// </param>
        /// <remarks>
        /// Without <paramref name="ownedOnly"/> the running account's configs are used, whatever
        /// <paramref name="home"/> and <paramref name="appData"/> say.
        /// </remarks>
        public abstract void UninstallFromUserProfile(bool ownedOnly, string home, string appData);

        /// <returns>Whether there was a registration to remove.</returns>
        protected abstract bool RemoveRegistration(bool project);

        /// <summary>
        /// Whether this client looks installed for the account whose profile is <paramref name="home"/> and <paramref name="appData"/>.
        /// </summary>
        /// <remarks>
        /// Clients with a command line tool (claude, codex, opencode) are detected only when that
        /// tool is found; a leftover config folder alone does not count. GitHub Copilot is detected by its
        /// <c>copilot</c> tool or its desktop app. Cursor and VS Code are detected when their user config
        /// folder exists. Read-only.
        /// </remarks>
        public abstract bool IsDetected(string home, string appData);

        /// <summary>
        /// Whether the user-level config registers the pyrevit server to this <c>pyrevit.exe</c>,
        /// to another one, or not at all.
        /// </summary>
        /// <remarks>
        /// Read-only and never throws: a config that is missing, unreadable or unparsable is
        /// reported as <see cref="RegistrationState.NotRegistered"/>, and the write that follows
        /// surfaces the real error. Claude and Codex are read from their config files, the same
        /// way <c>uninstall --owned</c> does.
        /// </remarks>
        public RegistrationState GetRegistration(string home, string appData) {
            string registered;
            try {
                registered = ReadUserRegisteredCommand(home, appData);
            }
            catch (Exception) {
                return RegistrationState.NotRegistered;
            }
            if (string.IsNullOrWhiteSpace(registered))
                return RegistrationState.NotRegistered;
            return IsThisInstall(registered) ? RegistrationState.RegisteredHere : RegistrationState.RegisteredElsewhere;
        }

        protected abstract string ReadUserRegisteredCommand(string home, string appData);

        /// <summary>
        /// The paths a project-scope install or removal touches: the current folder, plus the
        /// config file and its folder for clients that write one themselves.
        /// </summary>
        protected virtual string[] ProjectTargets() {
            return new[] { Environment.CurrentDirectory };
        }

        /// <summary>
        /// Refuses a project-scope write when a target, or any folder above it, is a link or
        /// junction, so the config isn't written outside the project.
        /// </summary>
        /// <remarks>
        /// Checked when the command runs; it does not guard against a swap before the write. Only
        /// folders that report the reparse-point attribute are refused; cloud placeholder folders
        /// are not detected.
        /// </remarks>
        private void RejectLinkedProjectTargets() {
            foreach (var target in ProjectTargets()) {
                var link = ReparsePoints.FindLink(target);
                if (link != null)
                    throw new PyRevitException($"{link} is a link or junction, so the project config is not changed; run this from the real project folder.");
            }
        }

        /// <summary>
        /// Stands for a pyrevit entry that exists but names no local command (a URL-based or empty entry), whose
        /// owner cannot be known; it never equals this install, so it counts as another install's registration.
        /// </summary>
        protected const string UnknownOwnerCommand = "<unknown owner>";

        protected static string CommandOrUnknownOwner(JToken entry, string command) {
            return entry == null || !string.IsNullOrWhiteSpace(command) ? command : UnknownOwnerCommand;
        }

        /// <summary>
        /// The file a symbolic link finally points to, or null for any other file. Replaced by tests, which run
        /// without the operating system permission to create one.
        /// </summary>
        internal static Func<string, string> LinkTarget = path => new FileInfo(path).ResolveLinkTarget(true)?.FullName;

        /// <summary>
        /// Replaces the config at <paramref name="path"/> with <paramref name="content"/> as UTF-8 without a BOM,
        /// through a temporary file beside it, so the file is never left half-written.
        /// </summary>
        /// <remarks>
        /// An existing file keeps its access rules, and the temporary file has them before it holds any content.
        /// A file that is a symbolic link stays one; its <see cref="LinkTarget"/> is replaced.
        /// </remarks>
        protected static void ReplaceFile(string path, string content) {
            var target = File.Exists(path) ? LinkTarget(path) ?? path : path;
            var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                if (File.Exists(target)) {
                    WriteWithAccessRulesOf(target, temporary, content);
                    File.Replace(temporary, target, null);
                }
                else {
                    File.WriteAllText(temporary, content, new UTF8Encoding(false));
                    File.Move(temporary, target);
                }
            }
            finally {
                DeleteLeftover(temporary, target);
            }
        }

        /// <summary>
        /// Deletes what a failed <see cref="ReplaceFile"/> left at <paramref name="temporary"/>.
        /// </summary>
        /// <remarks>
        /// <b>Important:</b> the file is kept when <paramref name="target"/> is missing, since Windows can fail a
        /// replacement after removing the replaced file. Never throws, so the replacement's own error is reported.
        /// </remarks>
        internal static void DeleteLeftover(string temporary, string target) {
            if (!File.Exists(temporary))
                return;
            if (!File.Exists(target)) {
                Console.WriteLine($"\"{target}\" was not written. Its new content is in \"{temporary}\".");
                return;
            }
            try {
                File.Delete(temporary);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
                Console.WriteLine($"Could not delete \"{temporary}\": {ex.Message}");
            }
        }

        /// <summary>
        /// Creates <paramref name="path"/> with the access rules of <paramref name="source"/> and then writes
        /// <paramref name="content"/> to it as UTF-8 without a BOM.
        /// </summary>
        internal static void WriteWithAccessRulesOf(string source, string path, string content) {
            var security = new FileInfo(source).GetAccessControl(AccessControlSections.Access);
            using var stream = new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None,
                                                         4096, FileOptions.None, security);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            writer.Write(content);
        }

        internal static bool IsInsideFolder(string directory, string folder) {
            var parent = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var target = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return target.StartsWith(parent, StringComparison.OrdinalIgnoreCase);
        }

        protected static bool IsThisInstall(string registered) {
            var current = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(registered) || string.IsNullOrWhiteSpace(current))
                return false;
            try {
                return string.Equals(Path.GetFullPath(registered.Trim()), Path.GetFullPath(current), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) {
                return false;
            }
        }
    }

    /// <summary>
    /// A client configured through its own command line tool.
    /// </summary>
    internal abstract class CliMcpClient : McpClient {
        protected abstract string Tool { get; }

        public override bool UsesClientCli => true;

        protected virtual bool SupportsProjectScope => true;

        protected abstract string AddArguments(string command, bool project);

        protected abstract string RemoveArguments(bool project);

        protected abstract string ReadRegisteredCommand(string home);

        public override bool IsDetected(string home, string appData) {
            return PyRevitCLIAgentCmds.ClientToolFound(Tool);
        }

        protected override string ReadUserRegisteredCommand(string home, string appData) {
            return ReadRegisteredCommand(home);
        }

        protected override void InstallRegistration(string command, bool project) {
            RejectUnsupportedScope(project);
            PyRevitCLIAgentCmds.ClientCli(Tool, RemoveArguments(project), true);
            PyRevitCLIAgentCmds.ClientCli(Tool, AddArguments(command, project), false);
        }

        protected override bool RemoveRegistration(bool project) {
            RejectUnsupportedScope(project);
            PyRevitCLIAgentCmds.ClientCli(Tool, RemoveArguments(project), false);
            return true;
        }

        public override void UninstallFromUserProfile(bool ownedOnly, string home, string appData) {
            if (ownedOnly && !IsThisInstall(ReadRegisteredCommand(home))) {
                Console.WriteLine($"Kept {Kind}: not registered to {Environment.ProcessPath}.");
                return;
            }
            if (ownedOnly && Elevated()) {
                Console.WriteLine($"Kept {Kind}: an elevated cleanup doesn't run its command line tool. Run 'pyrevit mcp uninstall {Kind.ToString().ToLowerInvariant()}' from a normal prompt.");
                return;
            }
            Uninstall(project: false);
        }

        private void RejectUnsupportedScope(bool project) {
            if (project && !SupportsProjectScope)
                throw new PyRevitException(Kind + " only supports user-level MCP servers; drop --project.");
        }
    }

    internal sealed class ClaudeMcpClient : CliMcpClient {
        public override McpClientKind Kind => McpClientKind.Claude;

        protected override string Tool => "claude";

        protected override string[] ProjectTargets() {
            var folder = Environment.CurrentDirectory;
            return new[] { folder, Path.Combine(folder, ".claude"), Path.Combine(folder, ".mcp.json") };
        }

        protected override string AddArguments(string command, bool project) {
            return $"mcp add --scope {Scope(project)} {PyRevitCLIAgentCmds.McpServerName} -- \"{command}\" mcp";
        }

        protected override string RemoveArguments(bool project) {
            return $"mcp remove --scope {Scope(project)} {PyRevitCLIAgentCmds.McpServerName}";
        }

        /// <summary>
        /// The value of <c>CLAUDE_CONFIG_DIR</c>, which Claude Code uses as its configuration folder. Replaced by tests.
        /// </summary>
        /// <remarks>
        /// The one rule, same as <c>CODEX_HOME</c> for Codex: unset or blank means <c>~/.claude.json</c>; an absolute
        /// value moves the registration file to <c>&lt;dir&gt;/.claude.json</c>, which is read for ownership (an
        /// unparsable one counts as another install's); a relative value cannot be resolved the way the claude CLI will,
        /// so every Claude install and removal is blocked and its state reads as another install's
        /// (<see cref="BlockingProblem"/>). Claude has no file edit path here: registration always goes through the CLI.
        /// </remarks>
        internal static Func<string> ConfigDirOverride = () => Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");

        /// <summary>Whether a non-blank <c>CLAUDE_CONFIG_DIR</c> is in effect, which may move where Claude Code reads skills.</summary>
        internal static bool ConfigDirIsSet => !string.IsNullOrWhiteSpace(ConfigDirOverride());

        private static bool ConfigDirIsRelative() {
            return ConfigDirIsSet && !Path.IsPathRooted(ConfigDirOverride());
        }

        public override string BlockingProblem =>
            ConfigDirIsRelative() ? $"CLAUDE_CONFIG_DIR is a relative path ({ConfigDirOverride()}); set it to an absolute folder or unset it." : null;

        private void RejectRelativeConfigDir() {
            var problem = BlockingProblem;
            if (problem != null)
                throw new PyRevitException(problem);
        }

        protected override void InstallRegistration(string command, bool project) {
            RejectRelativeConfigDir();
            base.InstallRegistration(command, project);
            if (project)
                CopilotMcpClient.WarnIfProjectRegistrationIsShadowed();
        }

        protected override bool RemoveRegistration(bool project) {
            RejectRelativeConfigDir();
            return base.RemoveRegistration(project);
        }

        protected override string ReadRegisteredCommand(string home) {
            if (ConfigDirIsRelative())
                return UnknownOwnerCommand;
            var path = ConfigDirIsSet ? Path.Combine(ConfigDirOverride(), ".claude.json") : Path.Combine(home, ".claude.json");
            var config = PyRevitCLIAgentCmds.TryReadJson(path);
            if (config == null && ConfigDirIsSet && File.Exists(path))
                return UnknownOwnerCommand;
            var entry = config?["mcpServers"]?[PyRevitCLIAgentCmds.McpServerName];
            return CommandOrUnknownOwner(entry, entry?.Value<string>("command"));
        }

        private static string Scope(bool project) {
            return project ? "project" : "user";
        }
    }

    /// <summary>
    /// Codex and the ChatGPT desktop app, which share <c>~/.codex/config.toml</c>.
    /// </summary>
    /// <remarks>
    /// Registered through the <c>codex</c> command line tool when it can be found; otherwise the
    /// <c>[mcp_servers.pyrevit]</c> table is written into the config file directly. Only that
    /// table is touched, so every other table, comment and the <c>tools.*</c> sub-tables are kept.
    /// </remarks>
    internal sealed class CodexMcpClient : CliMcpClient {
        internal static Func<string> CodexHomeOverride = () => Environment.GetEnvironmentVariable("CODEX_HOME");

        internal static Func<string> HomeFolder = () => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        public override McpClientKind Kind => McpClientKind.Codex;

        protected override string Tool => "codex";

        protected override bool SupportsProjectScope => false;

        protected override string AddArguments(string command, bool project) {
            return $"mcp add {PyRevitCLIAgentCmds.McpServerName} -- \"{command}\" mcp";
        }

        protected override string RemoveArguments(bool project) {
            return $"mcp remove {PyRevitCLIAgentCmds.McpServerName}";
        }

        protected override void InstallRegistration(string command, bool project) {
            RejectRelativeCodexHome();
            if (PyRevitCLIAgentCmds.ClientToolFound(Tool)) {
                base.InstallRegistration(command, project);
                return;
            }
            if (project)
                throw new PyRevitException(Kind + " only supports user-level MCP servers; drop --project.");
            var home = HomeFolder();
            UpdateConfig(home, text => CodexToml.Upsert(text, command, ToolTimeoutSeconds));
        }

        public override bool UsesClientCli => PyRevitCLIAgentCmds.ClientToolFound(Tool);

        public override void InstallToUserProfile(string command, string home, string appData) {
            RejectRelativeCodexHome();
            if (PyRevitCLIAgentCmds.ClientToolFound(Tool)) {
                base.InstallRegistration(command, project: false);
                return;
            }
            UpdateConfig(home, text => CodexToml.Upsert(text, command, ToolTimeoutSeconds));
        }

        protected override bool RemoveRegistration(bool project) {
            RejectRelativeCodexHome();
            if (PyRevitCLIAgentCmds.ClientToolFound(Tool)) {
                var registered = ReadRegisteredCommand(HomeFolder()) != null;
                base.RemoveRegistration(project);
                return registered;
            }
            if (project)
                throw new PyRevitException(Kind + " only supports user-level MCP servers; drop --project.");
            return UpdateConfig(HomeFolder(), CodexToml.Remove);
        }

        public override void UninstallFromUserProfile(bool ownedOnly, string home, string appData) {
            if (!ownedOnly || PyRevitCLIAgentCmds.ClientToolFound(Tool)) {
                base.UninstallFromUserProfile(ownedOnly, home, appData);
                return;
            }
            var owned = false;
            UpdateConfig(home, text => {
                if (!IsThisInstall(CodexToml.ReadCommand(text)))
                    return text;
                owned = true;
                return CodexToml.Remove(text);
            });
            if (!owned) {
                Console.WriteLine($"Kept {Kind}: not registered to {Environment.ProcessPath}.");
                return;
            }
            Console.WriteLine($"Removed MCP server \"{PyRevitCLIAgentCmds.McpServerName}\" from {Kind}.");
        }

        protected override string ReadRegisteredCommand(string home) {
            if (CodexHomeIsRelative())
                return UnknownOwnerCommand;
            var path = ConfigPath(home);
            return File.Exists(path) ? CodexToml.ReadCommand(File.ReadAllText(path)) : null;
        }

        /// <summary>
        /// The one rule for <c>CODEX_HOME</c>. Unset or blank means <c>.codex</c> under the profile. An absolute value
        /// is honored for reading; file edits additionally require it to be inside the profile. A relative value is
        /// unusable: the codex CLI would resolve it against its own working folder, which this process cannot know,
        /// so every Codex install, removal and ownership read fails closed instead of guessing
        /// (<see cref="BlockingProblem"/>, <see cref="RejectRelativeCodexHome"/>, <see cref="ReadRegisteredCommand"/>).
        /// </summary>
        private static bool CodexHomeIsRelative() {
            var configured = CodexHomeOverride();
            return !string.IsNullOrWhiteSpace(configured) && !Path.IsPathRooted(configured);
        }

        private static string RelativeCodexHomeMessage() {
            return $"CODEX_HOME is a relative path ({CodexHomeOverride()}); set it to an absolute folder or unset it.";
        }

        public override string BlockingProblem => CodexHomeIsRelative() ? RelativeCodexHomeMessage() : null;

        private static void RejectRelativeCodexHome() {
            if (CodexHomeIsRelative())
                throw new PyRevitException(RelativeCodexHomeMessage());
        }

        private static string CodexDirectory(string home) {
            var configured = CodexHomeOverride();
            return string.IsNullOrWhiteSpace(configured) ? Path.Combine(home, ".codex") : configured;
        }

        /// <summary>
        /// The folder this process may edit <c>config.toml</c> in: <see cref="CodexDirectory"/> when it is inside
        /// <paramref name="home"/>, so a file write or an elevated cleanup never touches a config beyond the running
        /// account's profile. Reading is not restricted.
        /// </summary>
        /// <exception cref="PyRevitException"><c>CODEX_HOME</c> is relative or outside the profile.</exception>
        private static string WritableCodexDirectory(string home) {
            RejectRelativeCodexHome();
            var configured = CodexDirectory(home);
            if (!IsInsideFolder(configured, home))
                throw new PyRevitException($"CODEX_HOME ({configured}) is outside your profile, so the Codex config is not edited; register with the codex command line tool or unset CODEX_HOME.");
            return configured;
        }

        private static string ConfigPath(string home) {
            return Path.Combine(CodexDirectory(home), "config.toml");
        }

        private static bool UpdateConfig(string home, Func<string, string> edit) {
            var path = Path.Combine(WritableCodexDirectory(home), "config.toml");
            var link = ReparsePoints.FindLink(path, home);
            if (link != null)
                throw new PyRevitException($"{link} is a link or junction, so {path} is not changed; register by hand instead.");

            var existing = File.Exists(path) ? ReadStrictUtf8(path) : string.Empty;
            var updated = edit(existing);
            if (updated == existing)
                return false;

            Directory.CreateDirectory(Path.GetDirectoryName(path));
            BackUpOnce(path);
            ReplaceFile(path, updated);
            Console.WriteLine("Updated " + path);
            return true;
        }

        private static string ReadStrictUtf8(string path) {
            var bytes = File.ReadAllBytes(path);
            var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            try {
                return new UTF8Encoding(false, true).GetString(bytes, offset, bytes.Length - offset);
            }
            catch (DecoderFallbackException) {
                throw new PyRevitException($"{path} is not valid UTF-8, so it is not changed; register by hand instead.");
            }
        }

        private static void BackUpOnce(string path) {
            var backup = path + ".pyrevit.bak";
            if (!File.Exists(path) || File.Exists(backup))
                return;
            try {
                File.Copy(path, backup, false);
            }
            catch (IOException) when (File.Exists(backup)) {
            }
        }
    }

    /// <summary>
    /// Text edits of the <c>[mcp_servers.pyrevit]</c> table in a Codex <c>config.toml</c>.
    /// </summary>
    /// <remarks>
    /// The table runs from its header to the next table header. Comments directly above the next
    /// header and the blank lines before it belong to what follows and are kept, as are the
    /// <c>[mcp_servers.pyrevit.tools.*]</c> sub-tables, which are headers of their own.
    /// </remarks>
    internal static class CodexToml {
        private const string TomlKey = @"(?:[A-Za-z0-9_-]+|""(?:[^""\\]|\\.)*""|'[^']*')";
        private static readonly Regex HeaderLine = new Regex(@"^\s*\[\[?\s*" + TomlKey + @"(?:\s*\.\s*" + TomlKey + @")*\s*\]\]?\s*(#.*)?\z", RegexOptions.Compiled);
        private const string McpServersKey = @"(?:mcp_servers|""mcp_servers""|'mcp_servers')";
        private const string PyRevitKey = @"(?:pyrevit|""pyrevit""|'pyrevit')";
        private static readonly Regex OwnHeaderLine = new Regex(@"^\s*\[\s*" + McpServersKey + @"\s*\.\s*" + PyRevitKey + @"\s*\]\s*(#.*)?\z");
        private static readonly Regex OwnSubTableHeaderLine = new Regex(@"^\s*\[\s*" + McpServersKey + @"\s*\.\s*" + PyRevitKey + @"\s*\.");
        private static readonly Regex CommandLine = new Regex(@"^\s*(?:command|""command""|'command')\s*=\s*(?<value>.*)\z");
        private static readonly Regex CommandValue = new Regex(@"^(?:""(?<basic>(?:[^""\\]|\\.)*)""|'(?<literal>[^']*)')\s*(?:#.*)?\z");

        /// <summary>
        /// Replaces the pyrevit table, or appends it when there is none.
        /// </summary>
        public static string Upsert(string text, string command, int toolTimeoutSeconds) {
            RejectUnsupportedDefinition(SplitLines(text));
            var newline = text.Length == 0 ? Environment.NewLine : text.Contains("\r\n") ? "\r\n" : "\n";
            var lines = SplitLines(text);
            var entry = new[] {
                "[mcp_servers." + PyRevitCLIAgentCmds.McpServerName + "]",
                "command = " + TomlString(command),
                "args = [\"mcp\"]",
                "tool_timeout_sec = " + toolTimeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            };

            if (!FindBlock(lines, out var start, out var end)) {
                while (lines.Count > 0 && lines[lines.Count - 1].Trim().Length == 0)
                    lines.RemoveAt(lines.Count - 1);
                if (lines.Count > 0)
                    lines.Add(string.Empty);
                lines.AddRange(entry);
                return string.Join(newline, lines) + newline;
            }

            lines.RemoveRange(start, end - start);
            lines.InsertRange(start, entry);
            return string.Join(newline, lines) + newline;
        }

        /// <summary>
        /// Removes the pyrevit table and leaves everything else as it was.
        /// </summary>
        public static string Remove(string text) {
            var lines = SplitLines(text);
            RejectUnsupportedDefinition(lines);
            var newline = text.Contains("\r\n") ? "\r\n" : "\n";
            var removed = false;
            if (FindBlock(lines, out var start, out var end)) {
                RemoveBlock(lines, start, end);
                removed = true;
            }
            while ((start = FindSubTable(lines)) >= 0) {
                RemoveBlock(lines, start, BlockEnd(lines, start));
                removed = true;
            }
            if (!removed)
                return text;
            return lines.Count == 0 ? string.Empty : string.Join(newline, lines) + newline;
        }

        private static readonly Regex BareKey = new Regex(@"^[A-Za-z0-9_-]+\z");

        /// <summary>
        /// The line with every quoted key-like token that denotes a bare-key name rewritten as that bare name, so
        /// <c>"\u0070yrevit"</c> and <c>'pyrevit'</c> compare equal to <c>pyrevit</c>. The one place key identity is
        /// normalised; every header and key regex runs on this form. A basic string whose escapes cannot be decoded
        /// is left as written (it never matches a name) and reported through <paramref name="undecodable"/>, which
        /// readers treat as "might be pyrevit" and the writer as a reason to refuse. Comments and multiline strings
        /// are left alone.
        /// </summary>
        private static string KeyForm(string line) {
            return KeyForm(line, out _);
        }

        private static string KeyForm(string line, out bool undecodable) {
            undecodable = false;
            var result = new StringBuilder();
            var pos = 0;
            while (pos < line.Length) {
                var c = line[pos];
                if (c == '#' || string.CompareOrdinal(line, pos, "\"\"\"", 0, 3) == 0 || string.CompareOrdinal(line, pos, "'''", 0, 3) == 0) {
                    result.Append(line, pos, line.Length - pos);
                    break;
                }
                if (c != '"' && c != '\'') {
                    result.Append(c);
                    pos++;
                    continue;
                }
                var close = pos + 1;
                while (close < line.Length && line[close] != c)
                    close += c == '"' && line[close] == '\\' ? 2 : 1;
                if (close >= line.Length) {
                    result.Append(line, pos, line.Length - pos);
                    break;
                }
                var inner = line.Substring(pos + 1, close - pos - 1);
                var name = c == '"' && inner.Contains('\\') ? TryDecodeBasicString(inner) : inner;
                undecodable |= name == null;
                result.Append(name != null && BareKey.IsMatch(name) ? name : line.Substring(pos, close - pos + 1));
                pos = close + 1;
            }
            return result.ToString();
        }

        private static readonly Regex McpServersTableLine = new Regex(@"^\s*\[\s*" + McpServersKey + @"\s*\]\s*(#.*)?\z");
        private static readonly Regex PyRevitInMcpServersLine = new Regex(@"^\s*" + PyRevitKey + @"\s*[.=]");
        private static readonly Regex RootDottedPyRevitLine = new Regex(@"^\s*" + McpServersKey + @"\s*\.\s*" + PyRevitKey + @"\s*[.=]");
        private static readonly Regex RootInlineMcpServersLine = new Regex(@"^\s*" + McpServersKey + @"\s*=");

        private static readonly Regex McpServersArrayHeaderLine = new Regex(@"^\s*\[\[\s*" + McpServersKey + @"\s*(?:\.|\]\])");

        private static readonly Regex PyRevitKeyInInlineValue = new Regex(@"(?:^|[{,\s])" + PyRevitKey + @"\s*[.=]");

        private static int FirstUndecodableLine(List<string> lines) {
            var insideString = InsideStringMask(lines);
            for (var i = 0; i < lines.Count; i++) {
                KeyForm(lines[i], out var undecodable);
                if (undecodable && !insideString[i])
                    return i;
            }
            return -1;
        }

        private static void RejectUnsupportedDefinition(List<string> lines) {
            var undecodable = FirstUndecodableLine(lines);
            if (undecodable >= 0)
                throw new PyRevitException($"config.toml has a string with an escape pyrevit cannot read on line {undecodable + 1}, so it is not edited; fix it or register by hand.");
            var line = UnsupportedDefinitionLines(lines).DefaultIfEmpty(-1).First();
            if (line >= 0)
                throw new PyRevitException($"config.toml defines mcp_servers as a dotted key or inline table on line {line + 1}, which pyrevit does not edit; move it into [mcp_servers.pyrevit] tables or register by hand.");
        }

        private static bool MayDefinePyRevit(List<string> lines, int index) {
            var keyed = KeyForm(lines[index]);
            if (!RootInlineMcpServersLine.IsMatch(keyed))
                return true;
            var value = keyed.Substring(keyed.IndexOf('=') + 1).Trim();
            if (!value.StartsWith("{") || value.Contains("\"\"\"") || value.Contains("'''"))
                return true;
            for (var next = index + 1; BracketDepth(value) > 0; next++) {
                if (next >= lines.Count)
                    return true;
                value += " " + KeyForm(lines[next]).Trim();
            }
            return PyRevitKeyInInlineValue.IsMatch(value);
        }

        private static int BracketDepth(string value) {
            var depth = 0;
            for (var i = 0; i < value.Length; i++) {
                var c = value[i];
                if (c == '#')
                    break;
                if (c == '"' || c == '\'') {
                    i++;
                    while (i < value.Length && value[i] != c)
                        i += c == '"' && value[i] == '\\' ? 2 : 1;
                }
                else if (c == '{' || c == '[')
                    depth++;
                else if (c == '}' || c == ']')
                    depth--;
            }
            return depth;
        }

        private static IEnumerable<int> UnsupportedDefinitionLines(List<string> lines) {
            var insideString = InsideStringMask(lines);
            var atRoot = true;
            var inMcpServers = false;
            for (var i = 0; i < lines.Count; i++) {
                if (insideString[i])
                    continue;
                if (HeaderLine.IsMatch(KeyForm(lines[i]))) {
                    atRoot = false;
                    inMcpServers = McpServersTableLine.IsMatch(KeyForm(lines[i]));
                    if (McpServersArrayHeaderLine.IsMatch(KeyForm(lines[i])))
                        yield return i;
                }
                else if ((inMcpServers && PyRevitInMcpServersLine.IsMatch(KeyForm(lines[i]))) || (atRoot && (RootDottedPyRevitLine.IsMatch(KeyForm(lines[i])) || RootInlineMcpServersLine.IsMatch(KeyForm(lines[i]))))) {
                    yield return i;
                }
            }
        }

        private static int FindSubTable(List<string> lines) {
            return FindHeader(lines, line => OwnSubTableHeaderLine.IsMatch(line) && HeaderLine.IsMatch(line));
        }

        private static int FindHeader(List<string> lines, Func<string, bool> isWanted) {
            var insideString = InsideStringMask(lines);
            for (var i = 0; i < lines.Count; i++) {
                if (!insideString[i] && isWanted(KeyForm(lines[i])))
                    return i;
            }
            return -1;
        }

        private static bool[] InsideStringMask(List<string> lines) {
            var mask = new bool[lines.Count];
            string open = null;
            for (var i = 0; i < lines.Count; i++) {
                mask[i] = open != null;
                var line = lines[i];
                var pos = 0;
                while (pos < line.Length) {
                    if (open == "\"\"\"") {
                        if (line[pos] == '\\') pos += 2;
                        else if (string.CompareOrdinal(line, pos, "\"\"\"", 0, 3) == 0) { open = null; pos += 3; while (pos < line.Length && line[pos] == '"') pos++; }
                        else pos++;
                    }
                    else if (open == "'''") {
                        if (string.CompareOrdinal(line, pos, "'''", 0, 3) == 0) { open = null; pos += 3; while (pos < line.Length && line[pos] == '\'') pos++; }
                        else pos++;
                    }
                    else if (line[pos] == '#') {
                        break;
                    }
                    else if (string.CompareOrdinal(line, pos, "\"\"\"", 0, 3) == 0) {
                        open = "\"\"\""; pos += 3;
                    }
                    else if (string.CompareOrdinal(line, pos, "'''", 0, 3) == 0) {
                        open = "'''"; pos += 3;
                    }
                    else if (line[pos] == '"') {
                        pos++;
                        while (pos < line.Length && line[pos] != '"') pos += line[pos] == '\\' ? 2 : 1;
                        pos++;
                    }
                    else if (line[pos] == '\'') {
                        pos = line.IndexOf('\'', pos + 1);
                        pos = pos < 0 ? line.Length : pos + 1;
                    }
                    else {
                        pos++;
                    }
                }
            }
            return mask;
        }

        private static void RemoveBlock(List<string> lines, int start, int end) {
            lines.RemoveRange(start, end - start);
            if (start < lines.Count && lines[start].Trim().Length == 0 && (start == 0 || lines[start - 1].Trim().Length == 0))
                lines.RemoveAt(start);
            if (start >= lines.Count) {
                while (lines.Count > 0 && lines[lines.Count - 1].Trim().Length == 0)
                    lines.RemoveAt(lines.Count - 1);
            }
        }

        /// <summary>
        /// The <c>command</c> of the pyrevit table, or null when pyrevit is not defined at all.
        /// </summary>
        /// <remarks>
        /// Fails closed: whenever pyrevit is defined but the command cannot be fully understood, the result is
        /// <see cref="UnreadableCommand"/>, which never equals this install, so the registration counts as another
        /// install's and is never replaced or removed without force. That covers a missing or empty command, a
        /// multiline, triple-quoted or non-string value, a bad or truncated escape anywhere in the file, and a definition as a dotted key,
        /// inline table or array of tables that mentions pyrevit (or cannot be shown not to). An inline
        /// <c>mcp_servers</c> table with no pyrevit key is absence (null); the writer still refuses to edit it, so
        /// setup reports that client as failed with the writer's message. The key may be bare or quoted, and the value a single-line basic string
        /// (TOML escapes decoded) or literal string. Lines inside multiline strings are never read as keys.
        /// </remarks>
        public static string ReadCommand(string text) {
            var lines = SplitLines(text.TrimStart('\uFEFF'));
            if (FirstUndecodableLine(lines) >= 0 || UnsupportedDefinitionLines(lines).Any(line => MayDefinePyRevit(lines, line)))
                return UnreadableCommand;
            if (!FindBlock(lines, out var start, out var end))
                return null;
            var insideString = InsideStringMask(lines);
            for (var i = start + 1; i < end; i++) {
                if (insideString[i])
                    continue;
                var line = CommandLine.Match(lines[i]);
                if (!line.Success) {
                    if (CommandLine.IsMatch(KeyForm(lines[i])))
                        return UnreadableCommand;
                    continue;
                }
                var value = CommandValue.Match(line.Groups["value"].Value.Trim());
                var command = !value.Success ? null
                    : value.Groups["literal"].Success ? value.Groups["literal"].Value
                    : TryDecodeBasicString(value.Groups["basic"].Value);
                return string.IsNullOrEmpty(command) ? UnreadableCommand : command;
            }
            return UnreadableCommand;
        }

        private static string TryDecodeBasicString(string raw) {
            try {
                return DecodeBasicString(raw);
            }
            catch (Exception) {
                return null;
            }
        }

        private static string DecodeBasicString(string raw) {
            var result = new StringBuilder();
            for (var i = 0; i < raw.Length; i++) {
                if (raw[i] != '\\') {
                    result.Append(raw[i]);
                    continue;
                }
                if (++i >= raw.Length)
                    return null;
                switch (raw[i]) {
                    case 'b': result.Append('\b'); break;
                    case 't': result.Append('\t'); break;
                    case 'n': result.Append('\n'); break;
                    case 'f': result.Append('\f'); break;
                    case 'r': result.Append('\r'); break;
                    case '"': result.Append('"'); break;
                    case '\\': result.Append('\\'); break;
                    case 'u':
                    case 'U':
                        var digits = raw[i] == 'u' ? 4 : 8;
                        if (i + digits >= raw.Length)
                            return null;
                        var hex = raw.Substring(i + 1, digits);
                        if (!hex.All(Uri.IsHexDigit))
                            return null;
                        var code = Convert.ToUInt32(hex, 16);
                        if (code > 0x10FFFF || (code >= 0xD800 && code <= 0xDFFF))
                            return null;
                        result.Append(char.ConvertFromUtf32((int)code));
                        i += digits;
                        break;
                    default:
                        return null;
                }
            }
            return result.ToString();
        }

        public const string UnreadableCommand = "<unreadable command>";

        private static List<string> SplitLines(string text) {
            var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).ToList();
            if (lines.Count > 0 && lines[lines.Count - 1].Length == 0)
                lines.RemoveAt(lines.Count - 1);
            return lines;
        }

        private static bool FindBlock(List<string> lines, out int start, out int end) {
            start = FindHeader(lines, line => OwnHeaderLine.IsMatch(line));
            end = start;
            if (start < 0)
                return false;
            end = BlockEnd(lines, start);
            return true;
        }

        private static int BlockEnd(List<string> lines, int start) {
            var insideString = InsideStringMask(lines);
            var end = start + 1;
            while (end < lines.Count && (insideString[end] || !HeaderLine.IsMatch(KeyForm(lines[end]))))
                end++;
            while (end > start + 1 && (lines[end - 1].Trim().Length == 0 || lines[end - 1].TrimStart().StartsWith("#")))
                end--;
            return end;
        }

        private static string TomlString(string value) {
            return value.Contains('\'') || value.Contains('\n') || value.Contains('\r')
                ? "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r") + "\""
                : "'" + value + "'";
        }
    }

    /// <summary>
    /// A client configured through a JSON file, updated in place so other servers in it are kept.
    /// </summary>
    internal abstract class JsonFileMcpClient : McpClient {
        protected abstract string ServersKey { get; }

        protected abstract JObject Entry(string command);

        protected abstract string ProjectConfigPath();

        protected abstract string UserConfigPath(string home, string appData);

        /// <summary>
        /// The user-level config about to be written or cleaned up.
        /// </summary>
        /// <exception cref="PyRevitException">The config must not be edited.</exception>
        protected virtual string WritableUserConfigPath(string home, string appData) {
            return UserConfigPath(home, appData);
        }

        protected virtual string RegisteredCommand(JToken entry) {
            return entry?.Value<string>("command");
        }

        protected override string ReadUserRegisteredCommand(string home, string appData) {
            var entry = PyRevitCLIAgentCmds.TryReadJson(UserConfigPath(home, appData))?[ServersKey]?[PyRevitCLIAgentCmds.McpServerName];
            return CommandOrUnknownOwner(entry, RegisteredCommand(entry));
        }

        public override bool IsDetected(string home, string appData) {
            return Directory.Exists(Path.GetDirectoryName(UserConfigPath(home, appData)));
        }

        protected override void InstallRegistration(string command, bool project) {
            UpdateJsonConfig(ConfigPath(project), ServersKey, Entry(command));
        }

        public override void InstallToUserProfile(string command, string home, string appData) {
            UpdateJsonConfig(WritableUserConfigPath(home, appData), ServersKey, Entry(command));
        }

        protected override bool RemoveRegistration(bool project) {
            return UpdateJsonConfig(ConfigPath(project), ServersKey, null);
        }

        protected override string[] ProjectTargets() {
            return new[] { Environment.CurrentDirectory, Path.GetDirectoryName(ProjectConfigPath()), ProjectConfigPath() };
        }

        public override void UninstallFromUserProfile(bool ownedOnly, string home, string appData) {
            if (!ownedOnly) {
                Uninstall(project: false);
                return;
            }

            var path = UserConfigPath(home, appData);
            try {
                var registered = RegisteredCommand(PyRevitCLIAgentCmds.TryReadJson(path)?[ServersKey]?[PyRevitCLIAgentCmds.McpServerName]);
                if (!IsThisInstall(registered)) {
                    if (registered != null)
                        Console.WriteLine($"Kept {Kind} in {path}: not registered to {Environment.ProcessPath}.");
                    return;
                }
                UpdateJsonConfig(WritableUserConfigPath(home, appData), ServersKey, null);
                Console.WriteLine($"Removed MCP server \"{PyRevitCLIAgentCmds.McpServerName}\" from {Kind} ({path}).");
            }
            catch (Exception ex) {
                Console.WriteLine($"Skipped {Kind} in {path}: {ex.Message}");
            }
        }

        private string ConfigPath(bool project) {
            return project
                ? ProjectConfigPath()
                : WritableUserConfigPath(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        }

        /// <summary>
        /// Adds (or with a null <paramref name="entry"/>, removes) the pyrevit server under
        /// <paramref name="serversKey"/> and leaves every other key untouched.
        /// </summary>
        /// <returns>False when there was no entry to remove, in which case nothing is written.</returns>
        private static bool UpdateJsonConfig(string path, string serversKey, JObject entry) {
            var serverName = PyRevitCLIAgentCmds.McpServerName;
            var config = File.Exists(path) ? PyRevitCLIAgentCmds.TryReadJson(path) : new JObject();
            if (config == null)
                throw new PyRevitException("Could not parse " + path + "; fix or remove it and retry.");
            var servers = config[serversKey] as JObject;
            if (entry == null && servers?.Property(serverName) == null)
                return false;
            if (File.Exists(path) && HasComments(path))
                throw new PyRevitException(
                    path + " contains comments, which rewriting it would drop. Add this under \""
                    + serversKey + "\" by hand instead:\n\"" + serverName + "\": "
                    + (entry ?? new JObject()).ToString(Formatting.Indented));

            if (servers == null) {
                servers = new JObject();
                config[serversKey] = servers;
            }

            if (entry == null)
                servers.Remove(serverName);
            else
                servers[serverName] = entry;

            Directory.CreateDirectory(Path.GetDirectoryName(path));
            ReplaceFile(path, config.ToString(Formatting.Indented));
            Console.WriteLine("Updated " + path);
            return true;
        }

        private static bool HasComments(string path) {
            var text = File.ReadAllText(path);
            var inString = false;
            for (var i = 0; i < text.Length - 1; i++) {
                var current = text[i];
                if (inString) {
                    if (current == '\\')
                        i++;
                    else if (current == '"')
                        inString = false;
                }
                else if (current == '"')
                    inString = true;
                else if (current == '/' && (text[i + 1] == '/' || text[i + 1] == '*'))
                    return true;
            }
            return false;
        }
    }

    internal sealed class CursorMcpClient : JsonFileMcpClient {
        public override McpClientKind Kind => McpClientKind.Cursor;

        protected override string ServersKey => "mcpServers";

        protected override JObject Entry(string command) {
            return new JObject {
                ["command"] = command,
                ["args"] = new JArray("mcp"),
            };
        }

        protected override string ProjectConfigPath() {
            return Path.Combine(Environment.CurrentDirectory, ".cursor", "mcp.json");
        }

        protected override string UserConfigPath(string home, string appData) {
            return Path.Combine(home, ".cursor", "mcp.json");
        }
    }

    internal sealed class VSCodeMcpClient : JsonFileMcpClient {
        public override McpClientKind Kind => McpClientKind.VSCode;

        protected override string ServersKey => "servers";

        protected override JObject Entry(string command) {
            return new JObject {
                ["type"] = "stdio",
                ["command"] = command,
                ["args"] = new JArray("mcp"),
            };
        }

        protected override string ProjectConfigPath() {
            return Path.Combine(Environment.CurrentDirectory, ".vscode", "mcp.json");
        }

        protected override string UserConfigPath(string home, string appData) {
            return Path.Combine(appData, "Code", "User", "mcp.json");
        }
    }

    /// <summary>
    /// OpenCode reads <c>opencode.jsonc</c> or <c>opencode.json</c>, globally from
    /// <c>~/.config/opencode</c> and per project from the project root. An existing file is
    /// updated; otherwise <c>opencode.json</c> is created.
    /// </summary>
    internal sealed class OpenCodeMcpClient : JsonFileMcpClient {
        public override McpClientKind Kind => McpClientKind.OpenCode;

        protected override string ServersKey => "mcp";

        protected override JObject Entry(string command) {
            return new JObject {
                ["type"] = "local",
                ["command"] = new JArray(command, "mcp"),
                ["enabled"] = true,
            };
        }

        public override bool IsDetected(string home, string appData) {
            return PyRevitCLIAgentCmds.ClientToolFound("opencode");
        }

        protected override string RegisteredCommand(JToken entry) {
            return (entry?["command"] as JArray)?.FirstOrDefault()?.Value<string>();
        }

        protected override string ProjectConfigPath() {
            return ConfigFile(Environment.CurrentDirectory);
        }

        protected override string UserConfigPath(string home, string appData) {
            return ConfigFile(Path.Combine(home, ".config", "opencode"));
        }

        private static string ConfigFile(string directory) {
            var jsonc = Path.Combine(directory, "opencode.jsonc");
            return File.Exists(jsonc) ? jsonc : Path.Combine(directory, "opencode.json");
        }
    }

    /// <summary>
    /// The GitHub Copilot app and Copilot CLI, which share <c>mcp-config.json</c> in <c>~/.copilot</c> or
    /// <c>COPILOT_HOME</c>, and per project <c>.github/mcp.json</c>.
    /// </summary>
    /// <remarks>
    /// Copilot in VS Code does not read these files; <see cref="VSCodeMcpClient"/> covers it.
    /// Copilot ignores <c>.github/mcp.json</c> when the same folder has a <c>.mcp.json</c>, so a project install is
    /// refused there. The project registration stays out of <c>.mcp.json</c> because that file is Claude Code's
    /// project config, where the two entries would replace and remove each other. For the same reason a project
    /// uninstall only reports an entry there, and fails while either project file still lists one Copilot reads.
    /// Important: the entry printed for <c>.mcp.json</c> has type <c>stdio</c>; Claude Code skips a <c>local</c> one.
    /// <para>
    /// <c>COPILOT_HOME</c> follows the <c>CODEX_HOME</c> rule: unset or blank means <c>~/.copilot</c>; an absolute
    /// value is read, and edited only when it is inside the profile; a relative value blocks the user-level
    /// registration and reads as another install's.
    /// </para>
    /// </remarks>
    internal sealed class CopilotMcpClient : JsonFileMcpClient {
        internal static Func<string> CopilotHomeOverride = () => Environment.GetEnvironmentVariable("COPILOT_HOME");

        /// <summary>
        /// The folder a machine-wide install of the desktop app goes into. Replaced by tests.
        /// </summary>
        internal static Func<string> ProgramFilesFolder = () => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        public override McpClientKind Kind => McpClientKind.Copilot;

        protected override string ServersKey => "mcpServers";

        protected override JObject Entry(string command) {
            return new JObject {
                ["type"] = "local",
                ["command"] = command,
                ["args"] = new JArray("mcp"),
                ["tools"] = new JArray("*"),
                ["timeout"] = ToolTimeoutSeconds * 1000,
            };
        }

        public override bool IsDetected(string home, string appData) {
            return PyRevitCLIAgentCmds.ClientToolFound("copilot") || DesktopAppInstalled(home);
        }

        private static bool DesktopAppInstalled(string home) {
            return new[] { Path.Combine(home, "AppData", "Local", "Programs"), ProgramFilesFolder() }
                .Where(folder => !string.IsNullOrWhiteSpace(folder))
                .Any(folder => File.Exists(Path.Combine(folder, "GitHub Copilot", "github.exe")));
        }

        public override string BlockingProblem =>
            CopilotHomeIsRelative() ? $"COPILOT_HOME is a relative path ({CopilotHomeOverride()}); set it to an absolute folder or unset it." : null;

        protected override string ReadUserRegisteredCommand(string home, string appData) {
            return CopilotHomeIsRelative() ? UnknownOwnerCommand : base.ReadUserRegisteredCommand(home, appData);
        }

        protected override void InstallRegistration(string command, bool project) {
            if (project) {
                RejectIgnoredProjectConfig(command);
                RejectBareServerList(ProjectConfigPath());
            }
            base.InstallRegistration(command, project);
        }

        private void RejectIgnoredProjectConfig(string command) {
            var preferred = PreferredProjectConfigPath();
            if (!File.Exists(preferred))
                return;
            var server = PyRevitCLIAgentCmds.McpServerName;
            throw new PyRevitException(
                $"Copilot ignores {ProjectConfigPath()} while {preferred} exists, so nothing was written. In that file, set "
                + $"\"{server}\" under \"mcpServers\" to this entry, replacing one already there; Claude Code reads it too:\n"
                + $"\"{server}\": {SharedProjectEntry(command).ToString(Formatting.Indented)}");
        }

        private JObject SharedProjectEntry(string command) {
            var entry = Entry(command);
            entry["type"] = "stdio";
            return entry;
        }

        protected override bool RemoveRegistration(bool project) {
            var removed = base.RemoveRegistration(project);
            if (project)
                RejectRemainingProjectRegistration();
            return removed;
        }

        private void RejectRemainingProjectRegistration() {
            var server = PyRevitCLIAgentCmds.McpServerName;
            foreach (var path in new[] { PreferredProjectConfigPath(), ProjectConfigPath() }) {
                var config = PyRevitCLIAgentCmds.TryReadJson(path);
                if (config == null && File.Exists(path))
                    throw new PyRevitException($"Could not parse {path}; fix or remove it and retry.");
                if (ListsServer(config))
                    throw new PyRevitException($"{path} still lists \"{server}\", which Copilot reads; remove that entry by hand.");
            }
        }

        private static bool ListsServer(JObject config) {
            var server = PyRevitCLIAgentCmds.McpServerName;
            return (config?["mcpServers"] as JObject)?[server] != null || config?[server] != null;
        }

        /// <summary>
        /// Prints a warning when the current folder has a Copilot registration in <c>.github/mcp.json</c>, which
        /// Copilot ignores once a <c>.mcp.json</c> is beside it.
        /// </summary>
        internal static void WarnIfProjectRegistrationIsShadowed() {
            var path = CopilotProjectConfigPath();
            if (!ListsServer(PyRevitCLIAgentCmds.TryReadJson(path)))
                return;
            Console.WriteLine(
                $"Warning: Copilot now ignores {path} and runs the entry in {PreferredProjectConfigPath()}, which has no timeout, "
                + $"so long runs fail there; add \"timeout\": {ToolTimeoutSeconds * 1000} to \"{PyRevitCLIAgentCmds.McpServerName}\" in that file.");
        }

        private static string PreferredProjectConfigPath() {
            return Path.Combine(Environment.CurrentDirectory, ".mcp.json");
        }

        private static string CopilotProjectConfigPath() {
            return Path.Combine(Environment.CurrentDirectory, ".github", "mcp.json");
        }

        protected override string ProjectConfigPath() {
            return CopilotProjectConfigPath();
        }

        protected override string UserConfigPath(string home, string appData) {
            return Path.Combine(ConfigDirectory(home), "mcp-config.json");
        }

        protected override string WritableUserConfigPath(string home, string appData) {
            var problem = BlockingProblem;
            if (problem != null)
                throw new PyRevitException(problem);
            var directory = ConfigDirectory(home);
            if (!IsInsideFolder(directory, home))
                throw new PyRevitException($"COPILOT_HOME ({directory}) is outside your profile, so the Copilot config is not edited; register in Copilot itself or unset COPILOT_HOME.");
            var path = UserConfigPath(home, appData);
            var link = ReparsePoints.FindLink(path, home);
            if (link != null)
                throw new PyRevitException($"{link} is a link or junction, so {path} is not changed; register by hand instead.");
            return path;
        }

        private static bool CopilotHomeIsRelative() {
            var configured = CopilotHomeOverride();
            return !string.IsNullOrWhiteSpace(configured) && !Path.IsPathFullyQualified(configured);
        }

        private static string ConfigDirectory(string home) {
            var configured = CopilotHomeOverride();
            return string.IsNullOrWhiteSpace(configured) ? Path.Combine(home, ".copilot") : configured;
        }

        private static void RejectBareServerList(string path) {
            var config = PyRevitCLIAgentCmds.TryReadJson(path);
            if (config == null || config["mcpServers"] != null)
                return;
            if (config.Properties().Any(property => property.Value is JObject server && (server["command"] != null || server["url"] != null)))
                throw new PyRevitException($"{path} lists its servers at the top level, so adding \"mcpServers\" would hide them; move them under \"mcpServers\" or register by hand.");
        }
    }
}
