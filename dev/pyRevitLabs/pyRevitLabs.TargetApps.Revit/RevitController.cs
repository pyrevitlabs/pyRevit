using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

using pyRevitLabs.Common;
using pyRevitLabs.NLog;

namespace pyRevitLabs.TargetApps.Revit {
    public class RevitController {
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();

        internal static Func<List<RevitProcess>> RevitProcessSource = ListSystemRevitProcesses;

        public static List<RevitProcess> ListRunningRevits() => RevitProcessSource();

        private static List<RevitProcess> ListSystemRevitProcesses() {
            var runningRevits = new List<RevitProcess>();

            // lets handle exceptions just in case user can not read processes
            try {
                foreach (Process ps in Process.GetProcesses()) {
                    if (RevitProcess.IsRevitProcess(ps))
                        runningRevits.Add(new RevitProcess(ps));
                }
            }
            catch (Exception ex) {
                logger.Debug($"Error getting Revit processes. | {ex}");
            }

            return runningRevits;
        }

        public static List<RevitProcess> ListRunningRevits(Version revitVersion) {
            var runningRevits = new List<RevitProcess>();
            foreach (RevitProcess revit in ListRunningRevits()) {
                try {
                    if (revit.RevitProduct?.Version == revitVersion)
                        runningRevits.Add(revit);
                }
                catch (Exception ex) {
                    logger.Debug($"Error getting Revit process by Version: \"{revitVersion}\" | {ex}");
                }
            }
            return runningRevits;
        }

        public static List<RevitProcess> ListRunningRevits(int revitYear) {
            var runningRevits = new List<RevitProcess>();
            foreach (RevitProcess revit in ListRunningRevits()) {
                try {
                    if (revit.RevitProduct?.ProductYear == revitYear)
                        runningRevits.Add(revit);
                }
                catch (Exception ex) {
                    logger.Debug($"Error getting Revit process by Year: \"{revitYear}\" | {ex}");
                }
            }
            return runningRevits;
        }

        /// <summary>Guards an operation that a running Revit would block, such as deleting its cache.</summary>
        /// <param name="isAffectedYear">Whether a running Revit of the given product year blocks the operation.</param>
        /// <exception cref="PyRevitException">
        /// An affected Revit, or one whose product year cannot be read, is running. The message lists the
        /// processes and names the CLI's <c>--force</c> flag.
        /// </exception>
        public static void EnsureNoRunningRevits(Func<int, bool> isAffectedYear) {
            var blocking = ListRunningRevits()
                .Where(revit => revit.RevitProduct == null || isAffectedYear(revit.RevitProduct.ProductYear))
                .ToList();
            if (blocking.Count == 0)
                return;

            var message = new List<string> { "Nothing was cleared because Revit is running:" };
            message.AddRange(blocking.Select(revit => "  " + revit));
            message.Add("Save your work and close Revit, or add --force to end these processes without saving.");
            if (blocking.Any(revit => revit.RevitProduct == null))
                message.Add("--force does not end a process whose Revit year cannot be read. Close it yourself.");
            throw new PyRevitException(string.Join(Environment.NewLine, message));
        }

        public static void KillRunningRevits(Version revitVersion) {
            foreach (RevitProcess revit in ListRunningRevits(revitVersion))
                revit.Kill();
        }

        public static void KillRunningRevits(int revitYear) {
            foreach (RevitProcess revit in ListRunningRevits(revitYear))
                revit.Kill();
        }

        public static void KillAllRunningRevits() {
            foreach (RevitProcess revit in ListRunningRevits())
                revit.Kill();
        }
    }
}
