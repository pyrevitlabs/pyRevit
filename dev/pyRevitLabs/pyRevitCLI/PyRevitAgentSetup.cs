using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using pyRevitLabs.Common;
using pyRevitLabs.Json.Linq;

namespace pyRevitCLI {
    /// <summary>
    /// What setup found for one client's pyRevit MCP registration.
    /// </summary>
    internal enum RegistrationState {
        NotRegistered,
        RegisteredHere,
        RegisteredElsewhere,
    }

    /// <summary>
    /// The result of planning and running setup for one client.
    /// </summary>
    internal enum SetupOutcome {
        Connected,
        AlreadySetUp,
        SkippedNotFound,
        SkippedOtherInstall,
        SkippedBlocked,
        Failed,
    }

    /// <summary>
    /// One client's outcome. <c>Detail</c> is a plain-language reason or error message.
    /// </summary>
    internal record SetupResult(string Client, SetupOutcome Outcome, string Detail, bool SkillsInstalled);

    /// <summary>
    /// Returned (not thrown) by <see cref="SetupContext.InstallSkills"/> when skills were written but the installer
    /// also had something to say; the message, which must start with "skills installed", is appended to the client's
    /// detail and the client is not a failure.
    /// </summary>
    internal sealed class SkillWarning : Exception {
        public SkillWarning(string message) : base(message) { }
    }

    /// <summary>
    /// Injected detection and actions for <see cref="PyRevitAgentSetup.Run"/>; keeps the planner free of I/O.
    /// </summary>
    internal class SetupContext {
        /// <summary>Client ids to set up, in order.</summary>
        public IReadOnlyList<string> Clients { get; set; }

        /// <summary>Whether the client is present; an undetected client is never registered.</summary>
        public Func<string, bool> IsDetected { get; set; }

        /// <summary>Where the client's pyrevit registration points.</summary>
        public Func<string, RegistrationState> GetRegistration { get; set; }

        /// <summary>Registers the client; returns the failure instead of throwing, or null on success.</summary>
        public Func<string, Exception> Register { get; set; }

        /// <summary>The reason the client cannot be registered in this shell, or null; a blocked client is skipped.</summary>
        public Func<string, string> Blocked { get; set; }

        /// <summary>Called right before a client's registration starts, so slow clients show progress. Optional.</summary>
        public Action<string> Starting { get; set; }

        /// <summary>Installs the client's skills; returns the failure instead of throwing, or null on success; a <see cref="SkillWarning"/> means installed with a note. Must be idempotent.</summary>
        public Func<string, Exception> InstallSkills { get; set; }

        /// <summary>Replaces a registration that points at another pyrevit.exe.</summary>
        public bool Force { get; set; }
    }

    /// <summary>
    /// Plans and runs <c>pyrevit agent setup</c> per client.
    /// </summary>
    /// <remarks>
    /// Performs no I/O itself; every effect goes through <see cref="SetupContext"/>. A failure in one client
    /// never stops the next one.
    /// </remarks>
    internal static class PyRevitAgentSetup {
        private static readonly (string Id, McpClientKind Kind, string Display, string SkillsTarget)[] ClientTable = {
            ("claude", McpClientKind.Claude, "Claude Code", "claude"),
            ("codex", McpClientKind.Codex, "Codex", "agents"),
            ("cursor", McpClientKind.Cursor, "Cursor", "agents"),
            ("vscode", McpClientKind.VSCode, "VS Code", "agents"),
            ("opencode", McpClientKind.OpenCode, "opencode", "agents"),
            ("copilot", McpClientKind.Copilot, "GitHub Copilot", "agents"),
        };

        /// <summary>
        /// The client names <c>--client</c> accepts, in the order setup runs them.
        /// </summary>
        public static IReadOnlyList<string> ClientIds { get; } = ClientTable.Select(c => c.Id).ToList();

        /// <summary>
        /// Maps a <c>--client</c> value to its <see cref="McpClientKind"/>, ignoring case.
        /// </summary>
        /// <exception cref="PyRevitException">The name is not one of <see cref="ClientIds"/>.</exception>
        public static McpClientKind ParseClient(string name) {
            var match = ClientTable.Where(c => string.Equals(c.Id, name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (match.Count == 0)
                throw new PyRevitException($"Unknown client \"{name}\". Valid clients: {string.Join(", ", ClientIds)}.");
            return match[0].Kind;
        }

        /// <summary>
        /// The <c>agent skills</c> target whose folder the client reads.
        /// </summary>
        public static string SkillsTarget(McpClientKind kind) {
            return ClientTable.First(c => c.Kind == kind).SkillsTarget;
        }

        /// <summary>
        /// Runs <paramref name="action"/> with console output discarded and returns the exception it threw, or null.
        /// </summary>
        /// <remarks>
        /// The convention for every <see cref="SetupContext"/> action: failures come back as the returned
        /// <see cref="Exception"/>, never thrown. The client installers print per-client lines that would
        /// pollute the report and <c>--json</c>.
        /// </remarks>
        public static Exception Quietly(Action action) {
            var previous = Console.Out;
            Console.SetOut(TextWriter.Null);
            try {
                action();
                return null;
            }
            catch (Exception ex) {
                return ex;
            }
            finally {
                Console.SetOut(previous);
            }
        }

        /// <summary>
        /// Renders the results as plain lines with one next step, or as a JSON array when <paramref name="json"/> is set.
        /// A multi-line detail shows only its first line in the plain report; the JSON keeps the full text.
        /// A <paramref name="hostNote"/> goes after the client lines and before the next step. When
        /// <paramref name="hostEnabledNow"/> is set, the next step starts with reloading pyRevit or restarting Revit,
        /// because the host starts only on the next pyRevit load.
        /// </summary>
        public static string FormatReport(IReadOnlyList<SetupResult> results, bool json, string hostNote = null, bool hostEnabledNow = false) {
            if (json)
                return new JArray(results.Select(r => new JObject {
                    ["client"] = r.Client,
                    ["outcome"] = r.Outcome.ToString(),
                    ["detail"] = r.Detail,
                    ["skillsInstalled"] = r.SkillsInstalled,
                })).ToString(pyRevitLabs.Json.Formatting.Indented);

            var lines = results.Select(r => $"{DisplayName(r.Client),-16}{OutcomeText(r)}").ToList();
            if (hostNote != null)
                lines.Add(hostNote);
            var connected = results.Where(r => r.Outcome == SetupOutcome.Connected).Select(r => DisplayName(r.Client)).ToList();
            var reload = hostEnabledNow ? "reload pyRevit or restart Revit, " : string.Empty;
            if (connected.Count > 0)
                lines.Add($"Next: {reload}restart {string.Join(", ", connected)}, then ask the assistant about the open Revit model.");
            else if (results.Any(r => r.Outcome == SetupOutcome.AlreadySetUp)) {
                var already = string.Join(", ", results.Where(r => r.Outcome == SetupOutcome.AlreadySetUp).Select(r => DisplayName(r.Client)));
                lines.Add(hostEnabledNow
                    ? $"Next: {reload}restart {already}, then ask the assistant about the open Revit model."
                    : $"Next: if the assistant does not see pyRevit yet, restart {already}, then ask the assistant about the open Revit model.");
            }
            else if (results.All(r => r.Outcome == SetupOutcome.SkippedNotFound))
                lines.Add("No supported AI app was found. Name one with --client=<" + string.Join("|", ClientIds)
                    + ">, or run 'pyrevit mcp install <client>'.");
            return string.Join(Environment.NewLine, lines);
        }

        /// <summary>
        /// 1 when at least one client was attempted and none succeeded, otherwise 0.
        /// </summary>
        public static int ExitCode(IReadOnlyList<SetupResult> results) {
            var succeeded = results.Any(r => r.Outcome == SetupOutcome.Connected || r.Outcome == SetupOutcome.AlreadySetUp);
            return !succeeded && results.Any(r => r.Outcome == SetupOutcome.Failed) ? 1 : 0;
        }

        /// <summary>
        /// The note <see cref="EnableAgentHost"/> returns when it turned the host on.
        /// </summary>
        public const string HostEnabledNote = "Agent host enabled.";

        /// <summary>
        /// Turns the agent host on when it is off, and says what happened.
        /// </summary>
        /// <returns>
        /// A one-line note, or null when the host was already on. Never throws: an administrator-managed setting
        /// or a failing setter is reported in the note.
        /// </returns>
        /// <remarks>
        /// From an elevated shell the setting is not written: on a machine-wide install the elevated config target is
        /// the shared %ProgramData% config, which would turn the host on for every user, while setup is a per-account
        /// command. The note then says how to do it on purpose.
        /// </remarks>
        public static string EnableAgentHost(Func<bool> isEnabled, Func<bool> isManaged, Action enable, Func<bool> isElevated = null) {
            try {
                if (isEnabled())
                    return null;
                if (isManaged())
                    return "The agent host is disabled by your administrator, so the connected apps will not reach Revit.";
                if (isElevated != null && isElevated())
                    return "The agent host is off. Setup does not change it from an elevated terminal because that can change the machine-wide setting; run 'pyrevit configs agent enable' on purpose.";
                enable();
                return HostEnabledNote;
            }
            catch (Exception ex) {
                return "Could not enable the agent host (" + ex.Message + "). Run 'pyrevit configs agent enable'.";
            }
        }

        internal static string DisplayName(string id) {
            return ClientTable.Where(c => c.Id == id).Select(c => c.Display).FirstOrDefault() ?? id;
        }

        private static string OutcomeText(SetupResult result) {
            var detail = result.Detail.Split('\n')[0].TrimEnd('\r');
            switch (result.Outcome) {
                case SetupOutcome.Connected:
                case SetupOutcome.AlreadySetUp:
                    return detail;
                case SetupOutcome.Failed:
                    return "failed: " + detail;
                default:
                    return "skipped: " + detail;
            }
        }

        /// <summary>
        /// Sets up each client in order and returns one result per client.
        /// </summary>
        /// <remarks>
        /// Undetected clients are never registered. A client with a <see cref="SetupContext.Blocked"/> reason is
        /// skipped before its registration state is even read. A registration pointing at another pyrevit.exe is replaced
        /// only when <see cref="SetupContext.Force"/> is set. A registration already pointing here is not registered
        /// again, but its skills are still installed (idempotent). A skills failure keeps the client <see cref="SetupOutcome.Connected"/>.
        /// </remarks>
        public static IReadOnlyList<SetupResult> Run(SetupContext ctx) {
            var results = new List<SetupResult>();
            foreach (var client in ctx.Clients) {
                try {
                    results.Add(SetUpClient(ctx, client));
                }
                catch (Exception ex) {
                    results.Add(new SetupResult(client, SetupOutcome.Failed, ex.Message, false));
                }
            }
            return results;
        }

        private static SetupResult SetUpClient(SetupContext ctx, string client) {
            if (!ctx.IsDetected(client))
                return new SetupResult(client, SetupOutcome.SkippedNotFound, "not found on this machine", false);

            var blocked = ctx.Blocked?.Invoke(client);
            if (blocked != null)
                return new SetupResult(client, SetupOutcome.SkippedBlocked, blocked, false);

            var state = ctx.GetRegistration(client);
            if (state == RegistrationState.RegisteredHere) {
                return WithSkills(client, SetupOutcome.AlreadySetUp, "already set up", ctx.InstallSkills(client));
            }
            if (state == RegistrationState.RegisteredElsewhere && !ctx.Force)
                return new SetupResult(client, SetupOutcome.SkippedOtherInstall,
                    "already connected to a different pyRevit install; use --force to replace it", false);

            ctx.Starting?.Invoke(client);
            var failure = ctx.Register(client);
            if (failure != null)
                return new SetupResult(client, SetupOutcome.Failed, failure.Message, false);

            return WithSkills(client, SetupOutcome.Connected, "connected", ctx.InstallSkills(client));
        }

        private static SetupResult WithSkills(string client, SetupOutcome outcome, string detail, Exception skills) {
            if (skills == null)
                return new SetupResult(client, outcome, detail + ", skills installed", true);
            if (skills is SkillWarning)
                return new SetupResult(client, outcome, detail + ", " + skills.Message, true);
            return new SetupResult(client, outcome, detail + ", skills not installed: " + skills.Message, false);
        }
    }
}
