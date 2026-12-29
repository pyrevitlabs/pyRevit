using LibGit2Sharp;
using pyRevitLabs.Common;

namespace pyRevitLabs.Common.Tests {
    /// <summary>
    /// Covers moving a clone to a commit or a tag, as <c>pyrevit clones commit</c> and <c>pyrevit clones version</c> do.
    /// </summary>
    /// <remarks>
    /// Each test builds a local repository with a <c>release</c> branch whose commit is not in the history of
    /// the checked-out branch, the way a release tag on <c>master</c> sits outside a <c>develop</c> clone.
    /// </remarks>
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    [Category("HostFree")]
    [Category("Integration")]
    public class GitRebaseTests {
        private const string AnnotatedTag = "v1.0.0";
        private const string LightweightTag = "v1.0.1";

        private readonly string repoPath = Path.Combine(Path.GetTempPath(), "gitRebase_" + Guid.NewGuid().ToString("N"));
        private ObjectId firstCommit = null!;
        private ObjectId headCommit = null!;
        private ObjectId releaseCommit = null!;
        private string headBranch = null!;

        [SetUp]
        public void CreateRepository() {
            Repository.Init(repoPath);
            using var repo = new Repository(repoPath);
            firstCommit = CommitFile(repo, "first").Id;
            headBranch = repo.Head.FriendlyName;

            var release = repo.CreateBranch("release");
            Commands.Checkout(repo, release);
            var releaseTip = CommitFile(repo, "release");
            releaseCommit = releaseTip.Id;
            var tagger = new Signature("tester", "tester@example.com", DateTimeOffset.Now);
            repo.ApplyTag(AnnotatedTag, releaseTip.Sha, tagger, "annotated release tag");
            repo.ApplyTag(LightweightTag, releaseTip.Sha);

            Commands.Checkout(repo, repo.Branches[headBranch]);
            headCommit = CommitFile(repo, "second").Id;
        }

        [TearDown]
        public void DeleteRepository() {
            foreach (var file in Directory.EnumerateFiles(repoPath, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(repoPath, true);
        }

        /// <summary>A commit on another branch is found by its short hash (PB-179).</summary>
        [Test]
        [Category("Regression")]
        public void RebaseToCommit_OutsideTheHistoryOfHead_MovesTheBranchToIt() {
            GitInstaller.RebaseToCommit(repoPath, releaseCommit.Sha.Substring(0, 7));

            AssertBranchIsAt(releaseCommit);
        }

        /// <summary>After moving back, the commit the clone was on is still found (PB-179).</summary>
        [Test]
        [Category("Regression")]
        public void RebaseToCommit_BackToThePreviousHead_MovesTheBranchForward() {
            GitInstaller.RebaseToCommit(repoPath, firstCommit.Sha);

            GitInstaller.RebaseToCommit(repoPath, headCommit.Sha);

            AssertBranchIsAt(headCommit);
        }

        /// <summary>An annotated tag resolves to its commit, not to the tag object (PB-178).</summary>
        [Test]
        [Category("Regression")]
        public void RebaseToTag_WithAnAnnotatedTag_MovesTheBranchToTheTaggedCommit() {
            GitInstaller.RebaseToTag(repoPath, AnnotatedTag);

            AssertBranchIsAt(releaseCommit);
        }

        /// <summary>A lightweight tag on another branch, as pyRevit's release tags are, works (PB-178).</summary>
        [Test]
        [Category("Regression")]
        public void RebaseToTag_WithALightweightTagOnAnotherBranch_MovesTheBranchToTheTaggedCommit() {
            GitInstaller.RebaseToTag(repoPath, LightweightTag.ToUpperInvariant());

            AssertBranchIsAt(releaseCommit);
        }

        [Test]
        public void RebaseToCommit_WithAnAnnotatedTagName_MovesTheBranchToTheTaggedCommit() {
            GitInstaller.RebaseToCommit(repoPath, AnnotatedTag);

            AssertBranchIsAt(releaseCommit);
        }

        [Test]
        public void RebaseToCommit_WithABlobHash_Throws() {
            string blobSha;
            using (var repo = new Repository(repoPath)) {
                using var content = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("not a commit"));
                blobSha = repo.ObjectDatabase.CreateBlob(content).Sha;
            }

            var ex = Assert.Throws<PyRevitException>(() => GitInstaller.RebaseToCommit(repoPath, blobSha));

            Assert.That(ex!.Message, Does.Contain("Can not find commit"));
            AssertBranchIsAt(headCommit);
        }

        [Test]
        public void RebaseToTag_WithAnUnknownTag_Throws() {
            var ex = Assert.Throws<PyRevitException>(() => GitInstaller.RebaseToTag(repoPath, "v9.9.9"));

            Assert.That(ex!.Message, Does.Contain("v9.9.9"));
            AssertBranchIsAt(headCommit);
        }

        [Test]
        public void RebaseToTag_WithATagOnABlob_SaysTheTagDoesNotPointToACommit() {
            using (var repo = new Repository(repoPath)) {
                using var content = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("not a commit"));
                repo.Tags.Add("blob-tag", repo.ObjectDatabase.CreateBlob(content));
            }

            var ex = Assert.Throws<PyRevitException>(() => GitInstaller.RebaseToTag(repoPath, "blob-tag"));

            Assert.That(ex!.Message, Does.Contain("does not point to a commit"));
            AssertBranchIsAt(headCommit);
        }

        [Test]
        public void RebaseToCommit_WithAnUnknownHash_Throws() {
            var ex = Assert.Throws<PyRevitException>(() => GitInstaller.RebaseToCommit(repoPath, "0123456789abcdef"));

            Assert.That(ex!.Message, Does.Contain("Can not find commit"));
            AssertBranchIsAt(headCommit);
        }

        /// <summary>A short hash that matches two objects is reported, not resolved to the first match (PB-179).</summary>
        [Test]
        [Category("Regression")]
        public void RebaseToCommit_WithAnAmbiguousShortHash_ThrowsAndKeepsTheBranch() {
            var ambiguousPrefix = CreateObjectsSharingAPrefix();

            var ex = Assert.Throws<PyRevitException>(() => GitInstaller.RebaseToCommit(repoPath, ambiguousPrefix));

            Assert.That(ex!.Message, Does.Contain("more than one object"));
            AssertBranchIsAt(headCommit);
        }

        /// <summary>A rebase that fails leaves no temporary branch, so the next move still works.</summary>
        [Test]
        [Category("Regression")]
        public void RebaseToTag_WhenTheRebaseFails_RemovesTheTemporaryBranch() {
            var trackedFile = Path.Combine(repoPath, "file.txt");
            File.WriteAllText(trackedFile, "uncommitted change");

            Assert.Throws<PyRevitException>(() => GitInstaller.RebaseToTag(repoPath, LightweightTag));
            AssertBranchIsAt(headCommit);

            File.WriteAllText(trackedFile, "second");
            GitInstaller.RebaseToTag(repoPath, LightweightTag);

            AssertBranchIsAt(releaseCommit);
        }

        /// <summary>
        /// A <c>rebasetemp</c> branch, left by an older pyRevit or made by the user, neither blocks the move
        /// nor is deleted by it.
        /// </summary>
        [Test]
        [Category("Regression")]
        public void RebaseToCommit_WithAnExistingRebasetempBranch_MovesTheBranchAndKeepsIt() {
            using (var repo = new Repository(repoPath))
                repo.CreateBranch("rebasetemp", repo.Lookup<Commit>(firstCommit));

            GitInstaller.RebaseToCommit(repoPath, releaseCommit.Sha);

            AssertBranchIsAt(releaseCommit);
            using var repoAfter = new Repository(repoPath);
            Assert.That(repoAfter.Branches["rebasetemp"]?.Tip.Id, Is.EqualTo(firstCommit));
        }

        private static Commit CommitFile(Repository repo, string content) {
            File.WriteAllText(Path.Combine(repo.Info.WorkingDirectory, "file.txt"), content);
            Commands.Stage(repo, "file.txt");
            var author = new Signature("tester", "tester@example.com", DateTimeOffset.Now);
            return repo.Commit(content, author, author);
        }

        private string CreateObjectsSharingAPrefix() {
            using var repo = new Repository(repoPath);
            var seen = new HashSet<string>();
            for (var index = 0; ; index++) {
                using var content = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("blob " + index));
                var prefix = repo.ObjectDatabase.CreateBlob(content).Sha.Substring(0, 4);
                if (!seen.Add(prefix))
                    return prefix;
            }
        }

        private void AssertBranchIsAt(ObjectId expected) {
            using var repo = new Repository(repoPath);
            Assert.That(repo.Head.FriendlyName, Is.EqualTo(headBranch));
            Assert.That(repo.Head.Tip.Id, Is.EqualTo(expected));
            Assert.That(
                repo.Branches.Select(branch => branch.FriendlyName),
                Has.None.StartsWith("pyrevit-rebasetemp-"));
        }
    }
}
