using LibGit2Sharp;
using pyRevitLabs.Common;

namespace pyRevitLabs.Common.Tests {
    /// <summary>
    /// Covers what <see cref="GitInstaller.Clone"/> checks out for a branch, a tag and an unknown name, as
    /// <c>pyrevit clone --branch</c> passes them.
    /// </summary>
    /// <remarks>
    /// Each test clones a local "upstream" repository. Its release tags point at a commit that no branch
    /// contains, so a clone only has that commit when it fetched the tags too.
    /// </remarks>
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    [Category("HostFree")]
    [Category("Integration")]
    public class GitCloneTests {
        private const string AnnotatedTag = "v1.0.0.26001+1200";
        private const string LightweightTag = "v1.0.1";
        private const string NameOfABranchAndATag = "both";
        private const string TagOfAFile = "file-tag";
        private const string UnchangedFile = "unchanged.txt";

        private readonly string rootPath = Path.Combine(Path.GetTempPath(), "gitClone_" + Guid.NewGuid().ToString("N"));
        private string upstreamPath = null!;
        private string clonePath = null!;
        private string defaultBranch = null!;
        private ObjectId releaseCommit = null!;
        private ObjectId defaultCommit = null!;

        /// <summary>
        /// Creates the upstream repository: a default branch, a branch and a tag of the same name, release tags
        /// on a commit outside every branch, and a tag that points to a file instead of a commit.
        /// </summary>
        [SetUp]
        public void CreateUpstream() {
            upstreamPath = Path.Combine(rootPath, "upstream");
            clonePath = Path.Combine(rootPath, "clone");
            Repository.Init(upstreamPath);
            using var upstream = new Repository(upstreamPath);
            File.WriteAllText(Path.Combine(upstreamPath, UnchangedFile), "unchanged");
            Commands.Stage(upstream, UnchangedFile);
            var firstCommit = CommitFile(upstream, "first");
            defaultBranch = upstream.Head.FriendlyName;
            upstream.ApplyTag(TagOfAFile, firstCommit[UnchangedFile].Target.Sha);

            var release = upstream.CreateBranch("release");
            Commands.Checkout(upstream, release);
            releaseCommit = CommitFile(upstream, "release").Id;
            var tagger = new Signature("tester", "tester@example.com", DateTimeOffset.Now);
            upstream.ApplyTag(AnnotatedTag, releaseCommit.Sha, tagger, "annotated release tag");
            upstream.ApplyTag(LightweightTag, releaseCommit.Sha);
            upstream.ApplyTag(NameOfABranchAndATag, releaseCommit.Sha);

            Commands.Checkout(upstream, upstream.Branches[defaultBranch]);
            upstream.Branches.Remove("release");
            defaultCommit = CommitFile(upstream, "second").Id;
            upstream.CreateBranch(NameOfABranchAndATag);
        }

        /// <summary>Deletes the upstream and the clone, including git's read-only files.</summary>
        [TearDown]
        public void DeleteRepositories() {
            foreach (var file in Directory.EnumerateFiles(rootPath, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(rootPath, true);
        }

        /// <summary>
        /// Regression for #4580: a release tag is cloned with its files checked out and HEAD detached at
        /// the tagged commit.
        /// </summary>
        [TestCase(AnnotatedTag)]
        [TestCase(LightweightTag)]
        [Category("Regression")]
        public void Clone_WithATag_ChecksOutTheTaggedCommit(string tagName) {
            using var clone = GitInstaller.Clone(upstreamPath, tagName, clonePath, null);

            Assert.That(clone.Info.IsHeadDetached, Is.True);
            Assert.That(clone.Head.Tip.Id, Is.EqualTo(releaseCommit));
            Assert.That(File.ReadAllText(Path.Combine(clonePath, "file.txt")), Is.EqualTo("release"));
            Assert.That(File.ReadAllText(Path.Combine(clonePath, UnchangedFile)), Is.EqualTo("unchanged"));
            Assert.That(clone.RetrieveStatus().IsDirty, Is.False);
        }

        /// <summary>Without a checkout, HEAD still points at the tagged commit and no file is written.</summary>
        [Test]
        public void Clone_WithATagAndNoCheckout_PointsHeadAtTheTaggedCommit() {
            using var clone = GitInstaller.Clone(upstreamPath, AnnotatedTag, clonePath, null, checkout: false);

            Assert.That(clone.Info.IsHeadDetached, Is.True);
            Assert.That(clone.Head.Tip.Id, Is.EqualTo(releaseCommit));
            Assert.That(File.Exists(Path.Combine(clonePath, "file.txt")), Is.False);
        }

        /// <summary>
        /// Regression for #4580: when a tag can't be checked out after the download, the folder is deleted,
        /// so a retry does not run into it.
        /// </summary>
        [Test]
        [Category("Regression")]
        public void Clone_WhenTheTagCanNotBeCheckedOut_LeavesNoFolder() {
            var error = Assert.Throws<PyRevitException>(() => GitInstaller.Clone(upstreamPath, TagOfAFile, clonePath, null));

            Assert.That(error!.Message, Does.Contain("does not point to a commit"));
            Assert.That(Directory.Exists(clonePath), Is.False);
        }

        /// <summary>
        /// Regression for #4580: a folder that existed before the clone is kept and emptied when the clone fails,
        /// so a retry into it works.
        /// </summary>
        [Test]
        [Category("Regression")]
        public void Clone_WhenTheTagCanNotBeCheckedOut_EmptiesAFolderThatWasThereBefore() {
            Directory.CreateDirectory(clonePath);

            Assert.Throws<PyRevitException>(() => GitInstaller.Clone(upstreamPath, TagOfAFile, clonePath, null));

            Assert.That(Directory.Exists(clonePath), Is.True);
            Assert.That(Directory.EnumerateFileSystemEntries(clonePath), Is.Empty);
            using var clone = GitInstaller.Clone(upstreamPath, AnnotatedTag, clonePath, null);
            Assert.That(clone.Head.Tip.Id, Is.EqualTo(releaseCommit));
        }

        /// <summary>
        /// Regression for #4580: a name that is neither a branch nor a tag is refused before anything is
        /// downloaded.
        /// </summary>
        [Test]
        [Category("Regression")]
        public void Clone_WithAnUnknownName_NamesItAndCreatesNoFolder() {
            var error = Assert.Throws<PyRevitException>(() => GitInstaller.Clone(upstreamPath, "v9.9.9", clonePath, null));

            Assert.That(error!.Message, Does.Contain("No branch or tag named \"v9.9.9\""));
            Assert.That(Directory.Exists(clonePath), Is.False);
        }

        /// <summary>A branch wins over a tag of the same name, and is checked out with its tracking branch.</summary>
        [Test]
        public void Clone_WithANameOfABranchAndATag_ChecksOutTheBranch() {
            using var clone = GitInstaller.Clone(upstreamPath, NameOfABranchAndATag, clonePath, null);

            Assert.That(clone.Head.FriendlyName, Is.EqualTo(NameOfABranchAndATag));
            Assert.That(clone.Head.Tip.Id, Is.EqualTo(defaultCommit));
            Assert.That(clone.Head.IsTracking, Is.True);
        }

        /// <summary>Without a name, the default branch of the repository is checked out.</summary>
        [Test]
        public void Clone_WithoutAName_ChecksOutTheDefaultBranch() {
            using var clone = GitInstaller.Clone(upstreamPath, null, clonePath, null);

            Assert.That(clone.Head.FriendlyName, Is.EqualTo(defaultBranch));
            Assert.That(clone.Head.Tip.Id, Is.EqualTo(defaultCommit));
        }

        private static Commit CommitFile(Repository repo, string content) {
            File.WriteAllText(Path.Combine(repo.Info.WorkingDirectory, "file.txt"), content);
            Commands.Stage(repo, "file.txt");
            var author = new Signature("tester", "tester@example.com", DateTimeOffset.Now);
            return repo.Commit(content, author, author);
        }
    }
}
