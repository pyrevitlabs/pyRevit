using System;
using System.Diagnostics;
using System.IO;
using NUnit.Framework;
using pyRevitLabs.Common;

namespace pyRevitLabs.PyRevit.Integration.Tests {
    /// <summary>Clearing the pyRevit cache of a Revit year.</summary>
    /// <remarks>
    /// Clearing closes the running Revits of that year, so the tests use a year that no Revit has.
    /// </remarks>
    [TestFixture]
    [NonParallelizable]
    [Platform("Win")]
    [Category("HostFree")]
    [Category("Integration")]
    public class PyRevitCachesTests {
        private const int YearWithoutRevit = 1999;

        private string _root;
        private string _previousPyRevitPath;

        /// <summary>Points pyRevit's user folder to a temporary one.</summary>
        [SetUp]
        public void RedirectTheUserFolder() {
            _root = Path.Combine(Path.GetTempPath(), "pyRevitCaches_" + Guid.NewGuid().ToString("N"));
            _previousPyRevitPath = Environment.GetEnvironmentVariable(PyRevitLabsConsts.PyRevitPathOverrideEnvVar);
            Environment.SetEnvironmentVariable(PyRevitLabsConsts.PyRevitPathOverrideEnvVar, Path.Combine(_root, "pyRevit"));
            Directory.CreateDirectory(PyRevitLabsConsts.PyRevitPath);
        }

        /// <summary>Restores the user folder and deletes the temporary one.</summary>
        [TearDown]
        public void RestoreTheUserFolder() {
            Environment.SetEnvironmentVariable(PyRevitLabsConsts.PyRevitPathOverrideEnvVar, _previousPyRevitPath);
            CommonUtils.DeleteDirectory(_root);
        }

        /// <summary>
        /// A cache folder that was redirected to another drive with a link is emptied there, and the link is
        /// removed.
        /// </summary>
        [Test]
        public void ClearCache_OfALinkedFolder_EmptiesTheFolderTheLinkPointsTo() {
            var cachePath = PyRevitCaches.GetCacheDirectory(YearWithoutRevit);
            var target = Path.Combine(_root, "other-drive");
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(target, "pyRevit_1999_tools.dll"), "cached");
            CreateJunction(cachePath, target);

            PyRevitCaches.ClearCache(YearWithoutRevit);

            Assert.That(Directory.Exists(cachePath), Is.False);
            Assert.That(Directory.EnumerateFileSystemEntries(target), Is.Empty);
        }

        private static void CreateJunction(string link, string target) {
            var start = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") {
                CreateNoWindow = true,
                UseShellExecute = false,
            };
            using (var process = Process.Start(start))
                Assert.That(process.WaitForExit(30000) && process.ExitCode == 0, Is.True, "mklink /J failed.");
        }
    }
}
