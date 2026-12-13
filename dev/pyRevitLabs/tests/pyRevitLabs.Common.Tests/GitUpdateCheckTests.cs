using LibGit2Sharp;
using pyRevitLabs.Common;

namespace pyRevitLabs.Common.Tests {
    /// <summary>
    /// Covers <see cref="GitInstaller.CheckForUpdates"/>, which backs <c>pyrevit extensions update --check</c>.
    /// </summary>
    /// <remarks>
    /// Each test clones a local "upstream" repository, so the fetch runs against a real remote without a network.
    /// </remarks>
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    [Category("HostFree")]
    [Category("Integration")]
    public class GitUpdateCheckTests {
        private readonly string rootPath = Path.Combine(Path.GetTempPath(), "gitUpdateCheck_" + Guid.NewGuid().ToString("N"));
        private string upstreamPath = null!;
        private string clonePath = null!;
        private string branchName = null!;

        [SetUp]
        public void CreateUpstreamAndClone() {
            upstreamPath = Path.Combine(rootPath, "upstream");
            clonePath = Path.Combine(rootPath, "clone");
            Repository.Init(upstreamPath);
            using (var upstream = new Repository(upstreamPath)) {
                CommitFile(upstream, "first");
                branchName = upstream.Head.FriendlyName;
            }
            Repository.Clone(upstreamPath, clonePath);
        }

        [TearDown]
        public void DeleteRepositories() => DeleteDirectory(rootPath);

        private static void DeleteDirectory(string path) {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(path, true);
        }

        [Test]
        public void CheckForUpdates_WhenTheRemoteHasNothingNew_ReportsUpToDate() {
            var result = GitInstaller.CheckForUpdates(clonePath, null);

            Assert.That(result.BehindBy, Is.EqualTo(0));
            Assert.That(result.AheadBy, Is.EqualTo(0));
            Assert.That(result.UpdateAvailable, Is.False);
            Assert.That(result.TrackedBranch, Is.EqualTo("origin/" + branchName));
        }

        [Test]
        public void CheckForUpdates_WhenTheRemoteHasNewCommits_CountsThem() {
            CommitToUpstream("second", "third", "fourth");

            var result = GitInstaller.CheckForUpdates(clonePath, null);

            Assert.That(result.BehindBy, Is.EqualTo(3));
            Assert.That(result.AheadBy, Is.EqualTo(0));
            Assert.That(result.UpdateAvailable, Is.True);
            Assert.That(result.Branch, Is.EqualTo(branchName));
        }

        [Test]
        public void CheckForUpdates_DoesNotChangeTheCheckedOutFiles() {
            string headBefore = GitInstaller.GetHeadCommit(clonePath)!;
            CommitToUpstream("second");

            GitInstaller.CheckForUpdates(clonePath, null);

            Assert.That(GitInstaller.GetHeadCommit(clonePath), Is.EqualTo(headBefore));
            Assert.That(File.Exists(Path.Combine(clonePath, "second.txt")), Is.False);
        }

        [Test]
        public void CheckForUpdates_AfterAnUpdate_ReportsUpToDate() {
            CommitToUpstream("second");
            GitInstaller.CheckForUpdates(clonePath, null);

            GitInstaller.ForcedUpdate(clonePath, null);

            Assert.That(GitInstaller.CheckForUpdates(clonePath, null).BehindBy, Is.EqualTo(0));
        }

        [Test]
        public void CheckForUpdates_WithLocalCommits_CountsThemAsAhead() {
            using (var clone = new Repository(clonePath))
                CommitFile(clone, "local");
            CommitToUpstream("second");

            var result = GitInstaller.CheckForUpdates(clonePath, null);

            Assert.That(result.BehindBy, Is.EqualTo(1));
            Assert.That(result.AheadBy, Is.EqualTo(1));
        }

        [Test]
        public void CheckForUpdates_OnADetachedHead_Throws() {
            using (var clone = new Repository(clonePath))
                Commands.Checkout(clone, clone.Head.Tip);

            var error = Assert.Throws<PyRevitException>(() => GitInstaller.CheckForUpdates(clonePath, null));

            Assert.That(error!.Message, Does.Contain("tracks a remote branch"));
        }

        [Test]
        public void CheckForUpdates_WhenTheRemoteIsGone_Throws() {
            DeleteDirectory(upstreamPath);

            Assert.Throws<PyRevitException>(() => GitInstaller.CheckForUpdates(clonePath, null));
        }

        [Test]
        public void CheckForUpdates_WhenTheRemoteHistoryWasReplaced_ReportsItAsBehind() {
            using (var upstream = new Repository(upstreamPath)) {
                var author = new Signature("tester", "tester@example.com", DateTimeOffset.Now);
                var unrelated = upstream.ObjectDatabase.CreateCommit(
                    author, author, "unrelated", upstream.Head.Tip.Tree, Array.Empty<Commit>(), false);
                upstream.Refs.UpdateTarget(upstream.Refs["refs/heads/" + branchName], unrelated.Id);
            }

            var result = GitInstaller.CheckForUpdates(clonePath, null);

            Assert.That(result.UpdateAvailable, Is.True);
            Assert.That((result.BehindBy, result.AheadBy), Is.EqualTo((1, 1)));
        }

        private void CommitToUpstream(params string[] names) {
            using var upstream = new Repository(upstreamPath);
            foreach (var name in names)
                CommitFile(upstream, name);
        }

        private static Commit CommitFile(Repository repo, string name) {
            File.WriteAllText(Path.Combine(repo.Info.WorkingDirectory, name + ".txt"), name);
            Commands.Stage(repo, name + ".txt");
            var author = new Signature("tester", "tester@example.com", DateTimeOffset.Now);
            return repo.Commit(name, author, author);
        }
    }
}
