using System;
using System.Collections.Generic;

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
        Failed,
    }

    /// <summary>
    /// One client's outcome. <c>Detail</c> is a plain-language reason or error message.
    /// </summary>
    internal record SetupResult(string Client, SetupOutcome Outcome, string Detail, bool SkillsInstalled);

    /// <summary>
    /// Injected detection and actions for <see cref="PyRevitAgentSetup.Run"/>; keeps the planner free of I/O.
    /// </summary>
    internal class SetupContext {
        public IReadOnlyList<string> Clients { get; set; }
        public Func<string, bool> IsDetected { get; set; }
        public Func<string, RegistrationState> GetRegistration { get; set; }
        public Func<string, Exception> Register { get; set; }
        public Func<string, bool> ReadsSkillFolders { get; set; }
        public Func<string, Exception> InstallSkills { get; set; }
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
        /// <summary>
        /// Sets up each client in order and returns one result per client.
        /// </summary>
        /// <remarks>
        /// Undetected clients are never registered. A registration pointing at another pyrevit.exe is replaced
        /// only when <see cref="SetupContext.Force"/> is set. A registration already pointing here is left alone,
        /// skills included. A skills failure keeps the client <see cref="SetupOutcome.Connected"/>.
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

            var state = ctx.GetRegistration(client);
            if (state == RegistrationState.RegisteredHere)
                return new SetupResult(client, SetupOutcome.AlreadySetUp, "already set up", false);
            if (state == RegistrationState.RegisteredElsewhere && !ctx.Force)
                return new SetupResult(client, SetupOutcome.SkippedOtherInstall,
                    "already connected to a different pyRevit install; use --force to replace it", false);

            var failure = ctx.Register(client);
            if (failure != null)
                return new SetupResult(client, SetupOutcome.Failed, failure.Message, false);

            if (!ctx.ReadsSkillFolders(client))
                return new SetupResult(client, SetupOutcome.Connected, "connected", false);

            var skillsFailure = ctx.InstallSkills(client);
            return skillsFailure == null
                ? new SetupResult(client, SetupOutcome.Connected, "connected", true)
                : new SetupResult(client, SetupOutcome.Connected,
                    "connected, skills not installed: " + skillsFailure.Message, false);
        }
    }
}
