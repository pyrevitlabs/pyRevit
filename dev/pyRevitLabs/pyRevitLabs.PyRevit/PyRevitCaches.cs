using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Security.Principal;
using System.Text;

using pyRevitLabs.Common;
using pyRevitLabs.Common.Extensions;

using MadMilkman.Ini;
using pyRevitLabs.Json.Linq;
using pyRevitLabs.NLog;
using pyRevitLabs.TargetApps.Revit;

namespace pyRevitLabs.PyRevit {
    public static class PyRevitCaches {
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();

        // pyrevit cache folder
        // @reviewed
        public static string GetCacheDirectory(int revitYear) {
            return Path.Combine(PyRevitLabsConsts.PyRevitPath, revitYear.ToString());
        }

        // clear cache
        // @handled @logs
        /// <summary>Deletes the pyRevit data folder of a Revit year.</summary>
        /// <param name="revitYear">Product year of the folder.</param>
        /// <param name="force">Ends the running Revit processes of that year, losing unsaved work.</param>
        /// <exception cref="PyRevitException">
        /// A Revit of that year is running and <paramref name="force"/> is false. Nothing is deleted.
        /// </exception>
        public static void ClearCache(int revitYear, bool force = false) {
            // make sure all revit instances are closed
            if (CommonUtils.VerifyPath(PyRevitLabsConsts.PyRevitPath)) {
                if (force)
                    RevitController.KillRunningRevits(revitYear);
                else
                    RevitController.EnsureNoRunningRevits(year => year == revitYear);
                CommonUtils.DeleteDirectory(GetCacheDirectory(revitYear));
            }
            else
                logger.Debug($"{PyRevitLabsConsts.PyRevitPath} directory not found, nothing to clear.");
        }

        // clear all caches
        // @handled @logs
        /// <summary>Deletes the pyRevit data folders of all Revit years that have one.</summary>
        /// <param name="force">Ends the running Revit processes of those years, losing unsaved work.</param>
        /// <exception cref="PyRevitException">
        /// A Revit of one of those years is running and <paramref name="force"/> is false.
        /// Nothing is deleted for any year.
        /// </exception>
        public static void ClearAllCaches(bool force = false) {
            var cacheDirFinder = new Regex(@"\d\d\d\d");
            if (CommonUtils.VerifyPath(PyRevitLabsConsts.PyRevitPath)) {
                if (!force)
                    RevitController.EnsureNoRunningRevits(year => Directory.Exists(GetCacheDirectory(year)));
                foreach (string subDir in Directory.GetDirectories(PyRevitLabsConsts.PyRevitPath)) {
                    var dirName = Path.GetFileName(subDir);
                    if (cacheDirFinder.IsMatch(dirName))
                        ClearCache(int.Parse(dirName), force);
                }
            }
            else
                logger.Debug($"{PyRevitLabsConsts.PyRevitPath} directory not found, nothing to clear.");
        }


    }
}
