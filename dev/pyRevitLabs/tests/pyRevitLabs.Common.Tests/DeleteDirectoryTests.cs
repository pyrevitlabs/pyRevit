using System.Diagnostics;

using pyRevitLabs.Common;

namespace pyRevitLabs.Common.Tests {
    /// <summary>
    /// Covers what <see cref="CommonUtils.DeleteDirectory"/> deletes, which <c>pyrevit clones delete</c> and
    /// extension removal rely on.
    /// </summary>
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    [Platform("Win")]
    [Category("HostFree")]
    [Category("Integration")]
    public class DeleteDirectoryTests {
        private readonly string rootPath = Path.Combine(Path.GetTempPath(), "deleteDirectory_" + Guid.NewGuid().ToString("N"));
        private string clonePath = null!;
        private string linkPath = null!;
        private string workFile = null!;

        /// <summary>Creates a clone folder, and a work folder with a file outside of it.</summary>
        [SetUp]
        public void CreateFolders() {
            clonePath = Path.Combine(rootPath, "clone");
            linkPath = Path.Combine(clonePath, "extensions", "Mine.extension");
            var workPath = Path.Combine(rootPath, "work");
            workFile = Path.Combine(workPath, "lib", "tools.py");
            Directory.CreateDirectory(Path.GetDirectoryName(linkPath)!);
            Directory.CreateDirectory(Path.GetDirectoryName(workFile)!);
            File.WriteAllText(workFile, "my work");
        }

        /// <summary>Deletes the folders, links first.</summary>
        [TearDown]
        public void DeleteFolders() {
            if (Directory.Exists(linkPath))
                Directory.Delete(linkPath);
            Directory.Delete(rootPath, true);
        }

        /// <summary>Regression for #4596: a folder linked into the deleted one is unlinked, and what it points to is kept.</summary>
        [Test]
        [Category("Regression")]
        public void DeleteDirectory_WithALinkedFolderInside_KeepsTheFilesTheLinkPointsTo() {
            CreateJunction(linkPath, Path.Combine(rootPath, "work"));

            CommonUtils.DeleteDirectory(clonePath);

            Assert.That(Directory.Exists(clonePath), Is.False);
            Assert.That(File.Exists(workFile), Is.True);
        }

        /// <summary>Regression for #4596: deleting a folder that is itself a link, such as a linked extension, removes only the link.</summary>
        [TestCase("")]
        [TestCase("\\")]
        [Category("Regression")]
        public void DeleteDirectory_OfALink_KeepsTheFilesTheLinkPointsTo(string trailingSeparator) {
            CreateJunction(linkPath, Path.Combine(rootPath, "work"));

            CommonUtils.DeleteDirectory(linkPath + trailingSeparator);

            Assert.That(Directory.Exists(linkPath), Is.False);
            Assert.That(File.Exists(workFile), Is.True);
        }

        /// <summary>
        /// Clearing a folder that was redirected with a link, as a cache can be, empties the target, keeps the
        /// link, and does not go through links inside.
        /// </summary>
        [Test]
        public void DeleteDirectoryContents_OfALink_EmptiesTheTargetAndKeepsTheLink() {
            var cachePath = Path.Combine(rootPath, "cache");
            Directory.CreateDirectory(Path.Combine(cachePath, "model"));
            File.WriteAllText(Path.Combine(cachePath, "model", "data.bin"), "cached");
            CreateJunction(linkPath, cachePath);
            var linkInside = Path.Combine(cachePath, "elsewhere");
            CreateJunction(linkInside, Path.Combine(rootPath, "work"));

            CommonUtils.DeleteDirectoryContents(linkPath);

            Assert.That(Directory.EnumerateFileSystemEntries(cachePath), Is.Empty);
            Assert.That(File.GetAttributes(linkPath).HasFlag(FileAttributes.ReparsePoint), Is.True);
            Assert.That(File.Exists(workFile), Is.True);
        }

        /// <summary>A link whose target is gone does not stop the deletion.</summary>
        [Test]
        public void DeleteDirectory_WithABrokenLinkInside_DeletesTheFolder() {
            var target = Path.Combine(rootPath, "gone");
            Directory.CreateDirectory(target);
            CreateJunction(linkPath, target);
            Directory.Delete(target);

            CommonUtils.DeleteDirectory(clonePath);

            Assert.That(Directory.Exists(clonePath), Is.False);
        }

        /// <summary>Real subfolders and read-only files, as git writes its objects, are deleted.</summary>
        [Test]
        public void DeleteDirectory_WithReadOnlyFilesInSubfolders_DeletesEverything() {
            var objectPath = Path.Combine(clonePath, ".git", "objects", "pack.idx");
            Directory.CreateDirectory(Path.GetDirectoryName(objectPath)!);
            File.WriteAllText(objectPath, "object");
            File.SetAttributes(objectPath, FileAttributes.ReadOnly);

            CommonUtils.DeleteDirectory(clonePath);

            Assert.That(Directory.Exists(clonePath), Is.False);
        }

        private static void CreateJunction(string link, string target) {
            var start = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var process = Process.Start(start)!;
            if (!process.WaitForExit(30000)) {
                process.Kill();
                Assert.Fail("mklink /J did not finish in 30 seconds.");
            }
            Assert.That(process.ExitCode, Is.EqualTo(0), "mklink /J failed: " + process.StandardError.ReadToEnd());
        }
    }
}
