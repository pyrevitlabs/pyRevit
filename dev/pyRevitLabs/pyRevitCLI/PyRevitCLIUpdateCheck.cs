using pyRevitLabs.Common;

namespace pyRevitCLI {
    /// <summary>
    /// The result vocabulary of <c>pyrevit extensions update --check</c>: the line printed for each extension
    /// and the exit code that tells a script whether there is an update for any extension.
    /// </summary>
    internal static class PyRevitCLIUpdateCheck {
        /// <summary>
        /// Exit code when there is an update for at least one checked extension. 0 means there is none, and -1 means
        /// an extension could not be checked, which takes precedence.
        /// </summary>
        internal const int ExitCodeUpdateAvailable = 1;

        internal static string Describe(string extName, UpdateCheckResult result) {
            if (result.WasRewritten && result.BehindBy == 0)
                return string.Format("{0}: {1} {2} removed from {3}", extName, result.AheadBy, Plural(result.AheadBy, "commit"), result.TrackedBranch);

            string ahead = result.AheadBy > 0
                ? string.Format(" ({0} local {1} ahead)", result.AheadBy, Plural(result.AheadBy, "commit"))
                : "";
            return result.UpdateAvailable
                ? string.Format("{0}: {1} {2} behind {3}{4}", extName, result.BehindBy, Plural(result.BehindBy, "commit"), result.TrackedBranch, ahead)
                : string.Format("{0}: up to date with {1}{2}", extName, result.TrackedBranch, ahead);
        }

        private static string Plural(int count, string noun) => count == 1 ? noun : noun + "s";
    }
}
