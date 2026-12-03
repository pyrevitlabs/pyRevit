using System;
using System.IO;

using LibGit2Sharp;
using NUnit.Framework;

using pyRevitLabs.PyRevit;

namespace pyRevitLabs.PyRevit.Tests {
    /// <summary>
    /// Covers what <c>pyrevit clones version</c> reads and sets on a git clone (PB-178): the clone's version, and the
    /// release tag it is moved to.
    /// </summary>
    /// <remarks>
    /// The release tag is lightweight and on a branch outside the history of the checked-out one, as pyRevit's
    /// release tags on <c>master</c> are for a <c>develop</c> clone.
    /// </remarks>
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    [Category("HostFree")]
    [Category("Integration")]
    public class GitCloneVersionTests {
        private const string ReleaseVersion = "7.1.0.26319+1907";
        private const string DevelopVersion = "7.2.0";

        private readonly string _clonePath = Path.Combine(
            Path.GetTempPath(), "pyRevitGitCloneVersion_" + Guid.NewGuid().ToString("N"));

        [SetUp]
        public void CreateGitClone() {
            Repository.Init(_clonePath);
            using var repo = new Repository(_clonePath);
            var first = CommitVersion(repo, "7.0.0");
            var checkedOutBranch = repo.Head.FriendlyName;
            Commands.Checkout(repo, repo.CreateBranch("release", first));
            repo.ApplyTag("v" + ReleaseVersion, CommitVersion(repo, ReleaseVersion).Sha);
            Commands.Checkout(repo, repo.Branches[checkedOutBranch]);
            CommitVersion(repo, DevelopVersion);
        }

        [TearDown]
        public void RemoveGitClone() {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            foreach (var file in Directory.EnumerateFiles(_clonePath, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(_clonePath, recursive: true);
        }

        private static Commit CommitVersion(Repository repo, string version) {
            var versionFile = Path.Combine("pyrevitlib", "pyrevit", PyRevitConsts.VersionFilename);
            Directory.CreateDirectory(Path.Combine(repo.Info.WorkingDirectory, "pyrevitlib", "pyrevit"));
            File.WriteAllText(Path.Combine(repo.Info.WorkingDirectory, versionFile), version);
            Commands.Stage(repo, versionFile);
            var author = new Signature("tester", "tester@example.com", DateTimeOffset.Now);
            return repo.Commit(version, author, author);
        }

        [Test]
        public void AnUnbuiltGitClone_ReportsTheVersionFileOfItsCheckout() {
            Assert.That(PyRevitClone.IsDeployedWithRepo(_clonePath), Is.True);
            Assert.That(PyRevitClone.GetDeployedVersion(_clonePath), Is.EqualTo(DevelopVersion));
        }

        /// <summary>A release tag outside the history of the checked-out branch moves the clone to that release (PB-178).</summary>
        [Test]
        [Category("Regression")]
        public void SetTag_ToAReleaseTagOnAnotherBranch_ChecksOutThatRelease() {
            PyRevitClone.SetTag(_clonePath, "v" + ReleaseVersion);

            Assert.That(PyRevitClone.GetDeployedVersion(_clonePath), Is.EqualTo(ReleaseVersion));
        }
    }
}
