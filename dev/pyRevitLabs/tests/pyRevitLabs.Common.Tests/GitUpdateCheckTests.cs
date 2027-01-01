using System.Net;
using System.Text;
using LibGit2Sharp;
using pyRevitLabs.Common;

namespace pyRevitLabs.Common.Tests {
    /// <summary>
    /// Covers <see cref="GitInstaller.CheckForUpdates"/>, which backs <c>pyrevit extensions update --check</c>,
    /// the <see cref="GitInstaller.ForcedUpdate"/> that follows it, and the <see cref="GitInstaller.CheckoutBranch"/>
    /// that decides which remote branch both of them use.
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

        private void CreateUpstreamBranch(string name) {
            using (var upstream = new Repository(upstreamPath))
                Commands.Checkout(upstream, upstream.CreateBranch(name));
        }

        private void FetchIntoClone() {
            using (var clone = new Repository(clonePath))
                Commands.Fetch(clone, "origin", Array.Empty<string>(), null, null);
        }

        private static void DeleteDirectory(string path) {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            DeleteDirectoryWithoutFinalizing(path);
        }

        private static void DeleteDirectoryWithoutFinalizing(string path) {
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

        /// <summary>An update leaves no file of the clone open, so the clone can be deleted right away (PB-262).</summary>
        [Test]
        [Category("Regression")]
        public void ForcedUpdate_ReleasesTheFilesOfTheClone() {
            CommitToUpstream("second");

            GitInstaller.ForcedUpdate(clonePath, null);

            Assert.That(() => DeleteDirectoryWithoutFinalizing(clonePath), Throws.Nothing);
        }

        /// <summary>A checkout leaves no file of the clone open, so the clone can be deleted right away (#4547).</summary>
        [Test]
        [Category("Regression")]
        public void CheckoutBranch_ReleasesTheFilesOfTheClone() {
            using (var upstream = new Repository(upstreamPath)) {
                Commands.Checkout(upstream, upstream.CreateBranch("feature"));
                CommitFile(upstream, "second");
            }
            using (var clone = new Repository(clonePath))
                Commands.Fetch(clone, "origin", Array.Empty<string>(), null, null);

            GitInstaller.CheckoutBranch(clonePath, "feature");

            Assert.That(() => DeleteDirectoryWithoutFinalizing(clonePath), Throws.Nothing);
        }

        /// <summary>
        /// A branch the clone did not have yet follows the remote branch it was made from, so the clone can still be
        /// updated after switching to it (#4595).
        /// </summary>
        [Test]
        [Category("Regression")]
        public void ForcedUpdate_AfterCheckingOutANewBranch_BringsInItsCommits() {
            CreateUpstreamBranch("release");
            FetchIntoClone();

            GitInstaller.CheckoutBranch(clonePath, "release");
            CommitToUpstream("released");
            GitInstaller.ForcedUpdate(clonePath, null);

            Assert.That(GitInstaller.CheckForUpdates(clonePath, null).TrackedBranch, Is.EqualTo("origin/release"));
            Assert.That(File.Exists(Path.Combine(clonePath, "released.txt")), Is.True);
        }

        /// <summary>
        /// A clone with a second remote, such as a fork, switches to a branch that both remotes have (#4595).
        /// It follows origin, although Git lists the remotes by name.
        /// </summary>
        [TestCase("fork")]
        [TestCase("second")]
        [Category("Regression")]
        public void CheckoutBranch_WhenTwoRemotesHaveTheBranch_FollowsOrigin(string otherRemote) {
            CreateUpstreamBranch("release");
            FetchIntoClone();
            using (var clone = new Repository(clonePath)) {
                clone.Network.Remotes.Add(otherRemote, upstreamPath);
                Commands.Fetch(clone, otherRemote, Array.Empty<string>(), null, null);
            }

            GitInstaller.CheckoutBranch(clonePath, "release");

            using (var clone = new Repository(clonePath)) {
                Assert.That(clone.Head.FriendlyName, Is.EqualTo("release"));
                Assert.That(clone.Head.TrackedBranch.FriendlyName, Is.EqualTo("origin/release"));
            }
        }

        /// <summary>A remote that can't be read doesn't matter while origin has the branch (#4595).</summary>
        [Test]
        [Category("Regression")]
        public void CheckoutBranch_WhenAnotherRemoteCanNotBeRead_FollowsOrigin() {
            CreateUpstreamBranch("release");
            FetchIntoClone();
            using (var clone = new Repository(clonePath)) {
                clone.Config.Set("remote.second.url", upstreamPath);
                clone.Config.Set("remote.second.fetch", "refs/heads/*:refs/remotes/second");
            }

            GitInstaller.CheckoutBranch(clonePath, "release");

            using (var clone = new Repository(clonePath))
                Assert.That(clone.Head.TrackedBranch.FriendlyName, Is.EqualTo("origin/release"));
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

        [Test]
        public void CheckForUpdates_WhenTheRemoteTrackingRefIsMissing_FetchesItAndReports() {
            using (var clone = new Repository(clonePath))
                clone.Refs.Remove("refs/remotes/origin/" + branchName);
            CommitToUpstream("second");

            var result = GitInstaller.CheckForUpdates(clonePath, null);

            Assert.That(result.BehindBy, Is.EqualTo(1));
        }

        [Test]
        public void HasConfiguredUpstream_WhenTheRemoteTrackingRefIsMissing_ReturnsTrue() {
            using (var clone = new Repository(clonePath))
                clone.Refs.Remove("refs/remotes/origin/" + branchName);

            Assert.That(GitInstaller.HasConfiguredUpstream(clonePath), Is.True);
        }

        [Test]
        public void HasConfiguredUpstream_OnADetachedHead_ReturnsFalse() {
            using (var clone = new Repository(clonePath))
                Commands.Checkout(clone, clone.Head.Tip);

            Assert.That(GitInstaller.HasConfiguredUpstream(clonePath), Is.False);
        }

        [Test]
        public void CheckForUpdates_WhenTheTrackedRemoteBranchWasDeleted_Throws() {
            using (var upstream = new Repository(upstreamPath))
                upstream.CreateBranch("feature");
            using (var clone = new Repository(clonePath)) {
                Commands.Fetch(clone, "origin", Array.Empty<string>(), null, null);
                var feature = clone.CreateBranch("feature", clone.Branches["origin/feature"].Tip);
                clone.Branches.Update(feature, branch => branch.Remote = "origin",
                                      branch => branch.UpstreamBranch = "refs/heads/feature");
                Commands.Checkout(clone, feature);
            }
            using (var upstream = new Repository(upstreamPath))
                upstream.Branches.Remove("feature");

            var error = Assert.Throws<PyRevitException>(() => GitInstaller.CheckForUpdates(clonePath, null));

            Assert.That(error!.Message, Does.Contain("no longer exists"));
        }

        [TestCase("https://example.com/org/tool.git", "https://example.com/org/tool.git/info/refs", true)]
        [TestCase("https://example.com/org/tool.git", "https://EXAMPLE.com/other/path", true)]
        [TestCase("https://user:token@example.com/org/tool.git", "https://example.com/org/tool.git", true)]
        [TestCase("http://example.com/org/tool.git", "https://example.com/org/tool.git", true)]
        [TestCase("http://example.com:3000/org/tool.git", "https://example.com:3000/org/tool.git", true)]
        [TestCase("http://example.com:8080/org/tool.git", "https://example.com:9443/org/tool.git", false)]
        [TestCase("http://example.com/org/tool.git", "https://example.com:9443/org/tool.git", false)]
        [TestCase("https://example.com/org/tool.git", "http://example.com/org/tool.git", false)]
        [TestCase("https://example.com/org/tool.git", "https://evil.example.net/org/tool.git", false)]
        [TestCase("https://example.com/org/tool.git", "https://example.com:8443/org/tool.git", false)]
        [TestCase("https://b\u00fccher.example/tool.git", "https://xn--bcher-kva.example/tool.git", true)]
        [TestCase("https://example.com/org/tool.git", "not a url", false)]
        [TestCase("git@example.com:org/tool.git", "https://other.example.net/x", true)]
        public void IsSameAuthority_ComparesHostAndPort(string remoteUrl, string requestUrl, bool expected) {
            Assert.That(GitInstaller.IsSameAuthority(remoteUrl, requestUrl), Is.EqualTo(expected));
        }

        [Test]
        public void CredentialsFor_ForTheHostOfTheRemote_ReturnsTheCredentials() {
            var handler = GitInstaller.CredentialsFor(
                new GitInstallerAccessTokenCredentials { AccessToken = "secret" }, "https://example.com/org/tool.git");

            var credentials = (UsernamePasswordCredentials)handler("https://example.com/org/tool.git", null, SupportedCredentialTypes.UsernamePassword);

            Assert.That(credentials.Password, Is.EqualTo("secret"));
        }

        [Test]
        public void CredentialsFor_ForAnotherHost_ThrowsWithoutSendingTheCredentials() {
            var handler = GitInstaller.CredentialsFor(
                new GitInstallerAccessTokenCredentials { AccessToken = "secret" }, "https://example.com/org/tool.git");

            var error = Assert.Throws<PyRevitException>(
                () => handler("https://evil.example.net/org/tool.git", null, SupportedCredentialTypes.UsernamePassword));

            Assert.That(error!.Message, Does.Contain("evil.example.net").And.Not.Contain("secret"));
        }

        /// <summary>A 401 in the repository name does not turn the redirect error into "access denied" (#4555).</summary>
        [Category("Regression")]
        [TestCase("tool")]
        [TestCase("tool401")]
        public void CheckForUpdates_WhenTheRemoteRedirectsToAnotherHost_FailsWithoutSendingTheCredentials(string repoName) {
            using var redirecting = new HttpListener();
            using var challenging = new HttpListener();
            var authorizationHeaders = new List<string?>();
            var redirectingPort = RedirectToAHostThatAsksForALogin(redirecting, challenging, authorizationHeaders);
            using (var clone = new Repository(clonePath))
                clone.Config.Set("remote.origin.url", $"http://127.0.0.1:{redirectingPort}/{repoName}.git");

            var error = Assert.Throws<PyRevitException>(() => GitInstaller.CheckForUpdates(
                clonePath, new GitInstallerAccessTokenCredentials { AccessToken = "secret" }));

            Assert.That(error!.Message, Does.Contain("localhost").And.Not.Contain("secret"));
            lock (authorizationHeaders)
                Assert.That(authorizationHeaders, Is.Not.Empty.And.All.Null);
        }

        /// <summary>A clone doesn't send the credentials to a host the server redirects to either.</summary>
        [Test]
        public void Clone_WhenTheRemoteRedirectsToAnotherHost_FailsWithoutSendingTheCredentials() {
            using var redirecting = new HttpListener();
            using var challenging = new HttpListener();
            var authorizationHeaders = new List<string?>();
            var redirectingPort = RedirectToAHostThatAsksForALogin(redirecting, challenging, authorizationHeaders);

            var error = Assert.Throws<PyRevitException>(() => GitInstaller.Clone(
                $"http://127.0.0.1:{redirectingPort}/tool.git", branchName, Path.Combine(rootPath, "new"),
                new GitInstallerAccessTokenCredentials { AccessToken = "secret" }));

            Assert.That(error!.Message, Does.Contain("localhost").And.Not.Contain("secret"));
            lock (authorizationHeaders)
                Assert.That(authorizationHeaders, Is.Not.Empty.And.All.Null);
        }

        /// <returns>The port of the redirecting server.</returns>
        private static int RedirectToAHostThatAsksForALogin(
            HttpListener redirecting, HttpListener challenging, List<string?> authorizationHeaders) {
            var redirectingPort = StartOnFreePort(redirecting, "127.0.0.1");
            var challengingPort = StartOnFreePort(challenging, "localhost");
            Serve(redirecting, context => {
                context.Response.StatusCode = 302;
                context.Response.RedirectLocation = $"http://localhost:{challengingPort}" + context.Request.Url!.PathAndQuery;
            });
            Serve(challenging, context => {
                lock (authorizationHeaders)
                    authorizationHeaders.Add(context.Request.Headers["Authorization"]);
                context.Response.StatusCode = 401;
                context.Response.AddHeader("WWW-Authenticate", "Basic realm=\"tool\"");
            });
            return redirectingPort;
        }

        /// <summary>
        /// Regression for #4580: with no remote branch to update from, as after installing a tag, the update is
        /// refused before it discards local edits.
        /// </summary>
        [TestCase("detached")]
        [TestCase("no upstream")]
        [TestCase("local upstream")]
        [TestCase("upstream left out of the fetch refspec")]
        [Category("Regression")]
        public void ForcedUpdate_WithoutATrackedBranch_RefusesAndKeepsLocalEdits(string head) {
            string editedFile;
            using (var clone = new Repository(clonePath)) {
                var cloned = clone.Head;
                if (head == "detached")
                    Commands.Checkout(clone, clone.Head.Tip);
                else if (head == "upstream left out of the fetch refspec")
                    clone.Network.Remotes.Update(
                        "origin", remote => remote.FetchRefSpecs = new[] { "+refs/heads/other:refs/remotes/origin/other" });
                else
                    Commands.Checkout(clone, clone.CreateBranch("local"));
                if (head == "local upstream")
                    clone.Branches.Update(clone.Head, branch => branch.TrackedBranch = cloned.CanonicalName);
                editedFile = Path.Combine(clonePath, clone.Index.First().Path);
            }
            File.WriteAllText(editedFile, "local edit");

            var error = Assert.Throws<PyRevitException>(() => GitInstaller.ForcedUpdate(clonePath, null));

            Assert.That(error!.Message, Does.Contain("not on a branch that tracks a remote branch"));
            Assert.That(File.ReadAllText(editedFile), Is.EqualTo("local edit"));
        }

        /// <summary>
        /// When the remote can't be reached, as without a network, the update fails before it discards local edits
        /// (found with #4639).
        /// </summary>
        [Test]
        [Category("Regression")]
        public void ForcedUpdate_WhenTheRemoteCannotBeReached_KeepsLocalEdits() {
            var editedFile = EditTrackedFileOfTheClone();
            var headBefore = GitInstaller.GetHeadCommit(clonePath);
            Directory.Move(upstreamPath, upstreamPath + "-moved");

            Assert.Throws<PyRevitException>(() => GitInstaller.ForcedUpdate(clonePath, null));

            Assert.That(File.ReadAllText(editedFile), Is.EqualTo("local edit"));
            Assert.That(GitInstaller.GetHeadCommit(clonePath), Is.EqualTo(headBefore));
        }

        /// <summary>
        /// When the remote no longer has the branch, as after merging and deleting it, the update fails before it
        /// discards local edits, and does not merge another branch instead (found with #4639).
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        [Category("Regression")]
        public void ForcedUpdate_WhenTheRemoteBranchWasDeleted_KeepsLocalEdits(bool fetchesListedBranches) {
            CreateUpstreamBranch("merged");
            FetchIntoClone();
            GitInstaller.CheckoutBranch(clonePath, "merged");
            if (fetchesListedBranches)
                using (var clone = new Repository(clonePath))
                    clone.Network.Remotes.Update("origin", remote => remote.FetchRefSpecs = new[] { branchName, "merged" }
                        .Select(name => $"+refs/heads/{name}:refs/remotes/origin/{name}").ToArray());
            using (var upstream = new Repository(upstreamPath)) {
                Commands.Checkout(upstream, upstream.Branches[branchName]);
                upstream.Branches.Remove("merged");
            }
            CommitToUpstream("second");
            var editedFile = EditTrackedFileOfTheClone();

            var error = Assert.Throws<PyRevitException>(() => GitInstaller.ForcedUpdate(clonePath, null));

            Assert.That(error!.Message, Does.Contain("no longer exists"));
            Assert.That(File.ReadAllText(editedFile), Is.EqualTo("local edit"));
            Assert.That(File.Exists(Path.Combine(clonePath, "second.txt")), Is.False);
        }

        /// <summary>
        /// An update keeps a tag that exists only in the clone, also when the clone fetches the tags of the remote.
        /// </summary>
        [Test]
        public void ForcedUpdate_KeepsALocalTag() {
            using (var clone = new Repository(clonePath)) {
                clone.Network.Remotes.Update("origin", remote => remote.FetchRefSpecs.Add("+refs/tags/*:refs/tags/*"));
                clone.ApplyTag("mine");
            }
            CommitToUpstream("second");

            GitInstaller.ForcedUpdate(clonePath, null);

            using (var clone = new Repository(clonePath))
                Assert.That(clone.Tags["mine"], Is.Not.Null);
        }

        /// <summary>
        /// When the commits of the clone conflict with those of its remote branch, the update fails before it changes
        /// the files, instead of leaving conflict markers in them (#4639).
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        [Category("Regression")]
        public void ForcedUpdate_WhenTheCommitsConflict_LeavesTheFilesAlone(bool remoteBranchWasRewritten) {
            if (remoteBranchWasRewritten) {
                CommitToUpstream("second");
                GitInstaller.ForcedUpdate(clonePath, null);
                DropLastCommitOfUpstream();
            }
            using (var clone = new Repository(clonePath))
                CommitFile(clone, "shared", "before");
            using (var upstream = new Repository(upstreamPath))
                CommitFile(upstream, "shared", "after");
            var editedFile = EditTrackedFileOfTheClone();

            Assert.That(GitInstaller.ForcedUpdate(clonePath, null), Is.EqualTo(UpdateStatus.Conflicts));

            Assert.That(File.ReadAllText(Path.Combine(clonePath, "shared.txt")), Is.EqualTo("before"));
            Assert.That(File.ReadAllText(editedFile), Is.EqualTo("local edit"));
            using (var clone = new Repository(clonePath))
                Assert.That(clone.Info.CurrentOperation, Is.EqualTo(CurrentOperation.None));
        }

        /// <summary>
        /// A clone without commits of its own moves to the rewritten branch, whether the replaced commits conflict
        /// with the new ones or not, and also when a check fetched the new ones before (#4639).
        /// </summary>
        [Test]
        [Category("Regression")]
        public void ForcedUpdate_WhenTheRemoteBranchWasRewritten_MovesTheClone(
            [Values("shared", "replacement", null)] string? newFile,
            [Values] bool checkedBefore,
            [Values] bool keepsRemoteTrackingBranch) {
            using (var upstream = new Repository(upstreamPath))
                CommitFile(upstream, "shared", "before");
            GitInstaller.ForcedUpdate(clonePath, null);
            DropLastCommitOfUpstream();
            if (newFile != null)
                using (var upstream = new Repository(upstreamPath))
                    CommitFile(upstream, newFile, "after");
            if (keepsRemoteTrackingBranch)
                using (var clone = new Repository(clonePath))
                    clone.Network.Remotes.Update(
                        "origin", remote => remote.FetchRefSpecs = new[] { "refs/heads/*:refs/remotes/origin/*" });
            if (checkedBefore)
                GitInstaller.CheckForUpdates(clonePath, null);
            var editedFile = EditTrackedFileOfTheClone();
            var ownFile = Path.Combine(clonePath, "own settings.json");
            File.WriteAllText(ownFile, "mine");

            Assert.That(GitInstaller.ForcedUpdate(clonePath, null), Is.EqualTo(UpdateStatus.NonFastForward));

            Assert.That(File.ReadAllText(editedFile), Is.EqualTo("first"));
            Assert.That(File.ReadAllText(ownFile), Is.EqualTo("mine"));
            Assert.That(ReadIfPresent("shared"), Is.EqualTo(newFile == "shared" ? "after" : null));
            Assert.That(ReadIfPresent("replacement"), Is.EqualTo(newFile == "replacement" ? "after" : null));
            using (var clone = new Repository(clonePath))
            using (var upstream = new Repository(upstreamPath)) {
                Assert.That(clone.Head.Tip.Sha, Is.EqualTo(upstream.Head.Tip.Sha));
                Assert.That(clone.Head.FriendlyName, Is.EqualTo(branchName));
                Assert.That(
                    clone.RetrieveStatus().Where(entry => entry.State != FileStatus.NewInWorkdir), Is.Empty);
            }
        }

        /// <summary>
        /// Own commits stay, also when they don't conflict with the rewritten branch.
        /// </summary>
        [Test]
        public void ForcedUpdate_WhenTheRemoteBranchWasRewritten_MergesIntoOwnCommits() {
            CommitToUpstream("second");
            GitInstaller.ForcedUpdate(clonePath, null);
            using (var clone = new Repository(clonePath))
                CommitFile(clone, "own");
            DropLastCommitOfUpstream();
            CommitToUpstream("replacement");

            Assert.That(GitInstaller.ForcedUpdate(clonePath, null), Is.EqualTo(UpdateStatus.NonFastForward));

            Assert.That(ReadIfPresent("own"), Is.EqualTo("own"));
            Assert.That(ReadIfPresent("replacement"), Is.EqualTo("replacement"));
        }

        /// <summary>
        /// A file the user added is not overwritten by one of the rewritten branch, staged or not, and the clone stays
        /// where it is.
        /// </summary>
        [Test]
        public void ForcedUpdate_WhenAnAddedFileIsInTheWayOfTheRewrittenBranch_KeepsIt([Values] bool isStaged) {
            CommitToUpstream("second");
            GitInstaller.ForcedUpdate(clonePath, null);
            DropLastCommitOfUpstream();
            CommitToUpstream("settings");
            AddFileToTheClone(isStaged);

            Assert.Throws<PyRevitFilesInTheWayException>(() => GitInstaller.ForcedUpdate(clonePath, null));

            Assert.That(ReadIfPresent("settings"), Is.EqualTo("mine"));
            Assert.That(ReadIfPresent("second"), Is.EqualTo("second"));
            using (var clone = new Repository(clonePath))
                Assert.That(clone.Head.Tip.MessageShort, Is.EqualTo("second"));
        }

        /// <summary>
        /// Discarding edits of tracked files would delete a staged new file, which is in no commit yet.
        /// </summary>
        [Test]
        public void ForcedUpdate_WhenTheRemoteBranchWasRewritten_KeepsAnAddedFile([Values] bool isStaged) {
            RewriteSharedFileOfUpstream();
            AddFileToTheClone(isStaged);

            Assert.That(GitInstaller.ForcedUpdate(clonePath, null), Is.EqualTo(UpdateStatus.NonFastForward));

            Assert.That(ReadIfPresent("settings"), Is.EqualTo("mine"));
            Assert.That(ReadIfPresent("shared"), Is.EqualTo("after"));
        }

        /// <summary>
        /// When a staged new file was changed or deleted on disk afterwards, only the index has the staged version, so
        /// the update stops before it changes anything.
        /// </summary>
        [TestCase("newer")]
        [TestCase(null)]
        public void ForcedUpdate_WhenTheRemoteBranchWasRewritten_KeepsAStagedVersionThatIsNotOnDisk(string? onDisk) {
            RewriteSharedFileOfUpstream();
            AddFileToTheClone(isStaged: true);
            if (onDisk is null)
                File.Delete(Path.Combine(clonePath, "settings.txt"));
            else
                File.WriteAllText(Path.Combine(clonePath, "settings.txt"), onDisk);
            var editedFile = EditTrackedFileOfTheClone();

            Assert.Throws<PyRevitFilesInTheWayException>(() => GitInstaller.ForcedUpdate(clonePath, null));

            Assert.That(ReadIfPresent("settings"), Is.EqualTo(onDisk));
            Assert.That(File.ReadAllText(editedFile), Is.EqualTo("local edit"));
            using (var clone = new Repository(clonePath)) {
                Assert.That(clone.Lookup<Blob>(clone.Index["settings.txt"].Id).GetContentText(), Is.EqualTo("mine"));
                Assert.That(clone.Head.Tip.MessageShort, Is.EqualTo("shared"));
            }
        }

        private void AddFileToTheClone(bool isStaged) {
            File.WriteAllText(Path.Combine(clonePath, "settings.txt"), "mine");
            if (isStaged)
                using (var clone = new Repository(clonePath))
                    Commands.Stage(clone, "settings.txt");
        }

        /// <summary>
        /// The update inside Revit keeps edits: one that the rewritten branch doesn't touch stays, and one that it
        /// does stops the move before any file is changed (#4639).
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        [Category("Regression")]
        public void FollowRewrittenBranch_KeepsEdits(bool editIsInTheWay) {
            RewriteSharedFileOfUpstream();
            CommitToUpstream("third");
            FetchIntoClone();
            var editedFile = EditTrackedFileOfTheClone();
            if (editIsInTheWay) {
                File.WriteAllText(Path.Combine(clonePath, "shared.txt"), "mine");

                Assert.That(
                    () => GitInstaller.FollowRewrittenBranch(clonePath),
                    Throws.TypeOf<PyRevitFilesInTheWayException>().With.Message.Contains("in the way"));
            }
            else
                Assert.That(GitInstaller.FollowRewrittenBranch(clonePath), Is.True);

            Assert.That(File.ReadAllText(editedFile), Is.EqualTo("local edit"));
            Assert.That(ReadIfPresent("shared"), Is.EqualTo(editIsInTheWay ? "mine" : "after"));
            Assert.That(ReadIfPresent("third"), Is.EqualTo(editIsInTheWay ? null : "third"));
        }

        /// <summary>
        /// A staged edit is the user's too, also when the file on disk is back at the committed version, and when the
        /// rewritten branch only has another mode of the file.
        /// </summary>
        [TestCase(SharedFile.Edited)]
        [TestCase(SharedFile.MadeExecutable)]
        public void FollowRewrittenBranch_KeepsAStagedEdit(SharedFile rewritten) {
            RewriteSharedFileOfUpstream(rewritten);
            using (var clone = new Repository(clonePath)) {
                File.WriteAllText(Path.Combine(clonePath, "shared.txt"), "mine");
                Commands.Stage(clone, "shared.txt");
                File.WriteAllText(Path.Combine(clonePath, "shared.txt"), "before");
            }

            Assert.Throws<PyRevitFilesInTheWayException>(() => GitInstaller.FollowRewrittenBranch(clonePath));

            using (var clone = new Repository(clonePath)) {
                Assert.That(clone.Head.Tip.MessageShort, Is.EqualTo("shared"));
                Assert.That(clone.Lookup<Blob>(clone.Index["shared.txt"].Id).GetContentText(), Is.EqualTo("mine"));
            }
        }

        /// <summary>
        /// A staged edit can be the same as the one in the rewritten branch. When the user took it back on disk only,
        /// the file on disk is still not touched.
        /// </summary>
        [Test]
        public void FollowRewrittenBranch_KeepsAnEditThatWasTakenBackOnDisk([Values] bool thereIsMoreToMove) {
            RewriteSharedFileOfUpstream();
            if (thereIsMoreToMove) {
                CommitToUpstream("third");
                FetchIntoClone();
            }
            using (var clone = new Repository(clonePath)) {
                File.WriteAllText(Path.Combine(clonePath, "shared.txt"), "after");
                Commands.Stage(clone, "shared.txt");
                File.WriteAllText(Path.Combine(clonePath, "shared.txt"), "before");
            }

            if (thereIsMoreToMove)
                Assert.Throws<PyRevitFilesInTheWayException>(() => GitInstaller.FollowRewrittenBranch(clonePath));
            else
                Assert.That(GitInstaller.FollowRewrittenBranch(clonePath), Is.True);

            Assert.That(ReadIfPresent("shared"), Is.EqualTo("before"));
        }

        /// <summary>
        /// A merge the user hasn't finished stops the update before it changes a file.
        /// </summary>
        [Test]
        public void AnUnfinishedMerge_StopsTheMoveToARewrittenBranch([Values] bool insideRevit) {
            RewriteSharedFileOfUpstream();
            using (var clone = new Repository(clonePath)) {
                var ownBranch = clone.CreateBranch("own", clone.Head.Tip.Parents.Single());
                Commands.Checkout(clone, ownBranch);
                CommitFile(clone, "own");
                Commands.Checkout(clone, clone.Branches[branchName]);
                clone.Merge(ownBranch.CanonicalName, clone.Head.Tip.Author, new MergeOptions { CommitOnSuccess = false });
                Assert.That(clone.Info.CurrentOperation, Is.EqualTo(CurrentOperation.Merge));
            }

            Assert.That(
                () => {
                    if (insideRevit)
                        GitInstaller.FollowRewrittenBranch(clonePath);
                    else
                        GitInstaller.ForcedUpdate(clonePath, null);
                },
                Throws.TypeOf<PyRevitException>().With.Message.Contains("not finished"));

            Assert.That(ReadIfPresent("shared"), Is.EqualTo("before"));
            Assert.That(ReadIfPresent("own"), Is.EqualTo("own"));
            using (var clone = new Repository(clonePath))
                Assert.That(clone.Info.CurrentOperation, Is.EqualTo(CurrentOperation.Merge));
        }

        /// <summary>
        /// When a move stopped after the checkout, because the branch was locked for example, the next one ends it.
        /// </summary>
        [Test]
        public void AnInterruptedMove_IsEnded([Values] SharedFile rewritten, [Values] bool insideRevit) {
            RewriteSharedFileOfUpstream(rewritten);
            CommitToUpstream("third");
            FetchIntoClone();
            using (var clone = new Repository(clonePath))
                clone.Checkout(clone.Head.TrackedBranch.Tip.Tree, null, new CheckoutOptions());

            if (insideRevit)
                Assert.That(GitInstaller.FollowRewrittenBranch(clonePath), Is.True);
            else
                Assert.That(GitInstaller.ForcedUpdate(clonePath, null), Is.EqualTo(UpdateStatus.NonFastForward));

            using (var clone = new Repository(clonePath)) {
                Assert.That(clone.Head.Tip.Sha, Is.EqualTo(clone.Head.TrackedBranch.Tip.Sha));
                Assert.That(clone.RetrieveStatus().IsDirty, Is.False);
            }
        }

        /// <summary>
        /// Everything that a merge handles is left to it: nothing new, new commits, and own commits.
        /// </summary>
        [Test]
        public void FollowRewrittenBranch_LeavesOtherClonesAlone([Values] bool newCommit, [Values] bool ownCommit) {
            if (newCommit)
                CommitToUpstream("second");
            if (ownCommit)
                using (var clone = new Repository(clonePath))
                    CommitFile(clone, "own");
            FetchIntoClone();

            Assert.That(GitInstaller.FollowRewrittenBranch(clonePath), Is.False);

            using (var clone = new Repository(clonePath))
                Assert.That(clone.Head.Tip.MessageShort, Is.EqualTo(ownCommit ? "own" : "first"));
        }

        /// <summary>
        /// Without a new commit the clone is not behind, but the update takes the removed commit away.
        /// </summary>
        [Test]
        [Category("Regression")]
        public void ACommitThatWasRemovedFromTheRemoteBranch_IsAnUpdate([Values] bool insideRevit) {
            CommitToUpstream("removed");
            GitInstaller.ForcedUpdate(clonePath, null);
            DropLastCommitOfUpstream();

            var result = GitInstaller.CheckForUpdates(clonePath, null);
            Assert.That((result.BehindBy, result.AheadBy), Is.EqualTo((0, 1)));
            Assert.That(result.UpdateAvailable, Is.True);
            Assert.That(GitInstaller.WasRemoteBranchRewritten(clonePath), Is.True);

            if (insideRevit)
                GitInstaller.FollowRewrittenBranch(clonePath);
            else
                GitInstaller.ForcedUpdate(clonePath, null);

            using (var clone = new Repository(clonePath))
                Assert.That(clone.Head.Tip.MessageShort, Is.EqualTo("first"));
            Assert.That(GitInstaller.CheckForUpdates(clonePath, null).UpdateAvailable, Is.False);
            Assert.That(GitInstaller.WasRemoteBranchRewritten(clonePath), Is.False);
        }

        /// <summary>A commit that was never on the remote branch is not an update.</summary>
        [Test]
        public void AnOwnCommit_IsNoUpdate() {
            using (var clone = new Repository(clonePath))
                CommitFile(clone, "own");

            Assert.That(GitInstaller.CheckForUpdates(clonePath, null).UpdateAvailable, Is.False);
            Assert.That(GitInstaller.WasRemoteBranchRewritten(clonePath), Is.False);
        }

        /// <summary>What became of the shared file in the rewritten branch.</summary>
        public enum SharedFile {
            /// <summary>It has other content.</summary>
            Edited,
            /// <summary>It has the same content and is executable.</summary>
            MadeExecutable,
            /// <summary>There is a folder of its name, with a file in it.</summary>
            TurnedIntoAFolder,
        }

        private void RewriteSharedFileOfUpstream(SharedFile rewritten = SharedFile.Edited) {
            using (var upstream = new Repository(upstreamPath))
                CommitFile(upstream, "shared", "before");
            GitInstaller.ForcedUpdate(clonePath, null);
            DropLastCommitOfUpstream();
            using (var upstream = new Repository(upstreamPath)) {
                if (rewritten == SharedFile.Edited)
                    CommitFile(upstream, "shared", "after");
                else {
                    var blob = upstream.ObjectDatabase.CreateBlob(new MemoryStream(Encoding.UTF8.GetBytes("before")));
                    if (rewritten == SharedFile.MadeExecutable)
                        upstream.Index.Add(blob, "shared.txt", Mode.ExecutableFile);
                    else
                        upstream.Index.Add(blob, "shared.txt/inner.txt", Mode.NonExecutableFile);
                    upstream.Index.Write();
                    var author = new Signature("tester", "tester@example.com", DateTimeOffset.Now);
                    upstream.Commit("rewritten", author, author);
                    upstream.Reset(ResetMode.Hard);
                }
            }
            FetchIntoClone();
        }

        private void DropLastCommitOfUpstream() {
            using (var upstream = new Repository(upstreamPath))
                upstream.Reset(ResetMode.Hard, upstream.Head.Tip.Parents.Single());
        }

        private string? ReadIfPresent(string name) {
            var file = Path.Combine(clonePath, name + ".txt");
            return File.Exists(file) ? File.ReadAllText(file) : null;
        }

        /// <summary>
        /// A conflict that shows only in the merge itself, because discarding the edits changes how files are merged,
        /// leaves no conflict markers either (#4639).
        /// </summary>
        [Test]
        [Category("Regression")]
        public void ForcedUpdate_WhenDiscardedEditsHidTheConflict_WritesNoConflictMarkers() {
            var attributes = Path.Combine(clonePath, ".gitattributes");
            using (var clone = new Repository(clonePath)) {
                File.WriteAllText(attributes, "*.txt merge=text");
                Commands.Stage(clone, ".gitattributes");
                CommitFile(clone, "shared", "before");
            }
            using (var upstream = new Repository(upstreamPath))
                CommitFile(upstream, "shared", "after");
            File.WriteAllText(attributes, "*.txt merge=union");

            Assert.That(GitInstaller.ForcedUpdate(clonePath, null), Is.EqualTo(UpdateStatus.Conflicts));

            Assert.That(File.ReadAllText(Path.Combine(clonePath, "shared.txt")), Is.EqualTo("before"));
        }

        /// <summary>
        /// A clone that fetches a list of branches gets the commits of the branch it is on, and only those. Git marks
        /// every branch of such a list for merging (found with #4639).
        /// </summary>
        [Test]
        [Category("Regression")]
        public void ForcedUpdate_WhenTheCloneFetchesListedBranches_MergesOnlyItsOwn() {
            CreateUpstreamBranch("other");
            CommitToUpstream("of the other branch");
            using (var upstream = new Repository(upstreamPath))
                Commands.Checkout(upstream, upstream.Branches[branchName]);
            CommitToUpstream("second");
            using (var clone = new Repository(clonePath))
                clone.Network.Remotes.Update("origin", remote => remote.FetchRefSpecs = new[] { "other", branchName }
                    .Select(name => $"+refs/heads/{name}:refs/remotes/origin/{name}").ToArray());

            var status = GitInstaller.ForcedUpdate(clonePath, null);

            Assert.That(status, Is.EqualTo(UpdateStatus.FastForward));
            Assert.That(File.Exists(Path.Combine(clonePath, "second.txt")), Is.True);
            Assert.That(File.Exists(Path.Combine(clonePath, "of the other branch.txt")), Is.False);
        }

        /// <summary>An update merges the remote branch into commits of the clone that don't conflict with it.</summary>
        [Test]
        public void ForcedUpdate_MergesIntoOwnCommits() {
            using (var clone = new Repository(clonePath))
                CommitFile(clone, "own");
            CommitToUpstream("second");

            var status = GitInstaller.ForcedUpdate(clonePath, null);

            Assert.That(status, Is.EqualTo(UpdateStatus.NonFastForward));
            Assert.That(File.Exists(Path.Combine(clonePath, "own.txt")), Is.True);
            Assert.That(File.Exists(Path.Combine(clonePath, "second.txt")), Is.True);
        }

        /// <summary>An update that reaches the remote discards local edits, also when there is nothing new.</summary>
        [TestCase(true)]
        [TestCase(false)]
        public void ForcedUpdate_DiscardsLocalEdits(bool newCommit) {
            var editedFile = EditTrackedFileOfTheClone();
            if (newCommit)
                CommitToUpstream("second");

            var status = GitInstaller.ForcedUpdate(clonePath, null);

            Assert.That(status, Is.EqualTo(newCommit ? UpdateStatus.FastForward : UpdateStatus.UpToDate));
            Assert.That(File.ReadAllText(editedFile), Is.EqualTo("first"));
            Assert.That(File.Exists(Path.Combine(clonePath, "second.txt")), Is.EqualTo(newCommit));
        }

        /// <summary>
        /// A fetch that downloads something deletes <c>.git/shallow</c>, and Git can't read the history without it (#4646).
        /// </summary>
        [Test]
        [Category("Regression")]
        public void AShallowClone_IsLeftAloneByAnUpdateAndACheck([Values] bool checkOnly, [Values] bool newCommit) {
            MakeCloneShallow();
            var editedFile = EditTrackedFileOfTheClone();
            if (newCommit)
                CommitToUpstream("third");

            Assert.That(
                () => {
                    if (checkOnly)
                        GitInstaller.CheckForUpdates(clonePath, null);
                    else
                        GitInstaller.ForcedUpdate(clonePath, null);
                },
                Throws.TypeOf<PyRevitException>().With.Message.Contains("git fetch --unshallow"));

            Assert.That(ReadHistoryOfTheClone(), Is.EqualTo(new[] { "second" }));
            Assert.That(File.ReadAllText(editedFile), Is.EqualTo("local edit"));
        }

        /// <summary>
        /// Leaves the clone as <c>git clone --depth 1</c> does: its commit has a parent that was never downloaded.
        /// </summary>
        private void MakeCloneShallow() {
            CommitToUpstream("second");
            GitInstaller.ForcedUpdate(clonePath, null);
            var gitFolder = Path.Combine(clonePath, ".git");
            string parent;
            using (var clone = new Repository(clonePath)) {
                parent = clone.Head.Tip.Parents.Single().Sha;
                File.WriteAllText(Path.Combine(gitFolder, "shallow"), clone.Head.Tip.Sha + "\n");
            }
            var parentFile = Path.Combine(gitFolder, "objects", parent.Substring(0, 2), parent.Substring(2));
            File.SetAttributes(parentFile, FileAttributes.Normal);
            File.Delete(parentFile);
        }

        private string[] ReadHistoryOfTheClone() {
            using (var clone = new Repository(clonePath))
                return clone.Commits.Select(commit => commit.MessageShort).ToArray();
        }

        private string EditTrackedFileOfTheClone() {
            using (var clone = new Repository(clonePath)) {
                var editedFile = Path.Combine(clonePath, clone.Index.First().Path);
                File.WriteAllText(editedFile, "local edit");
                return editedFile;
            }
        }

        /// <summary>The folder name does not turn the clone error into "access denied" (#4555).</summary>
        [TestCase("project401")]
        [TestCase("authentication required")]
        [Category("Regression")]
        public void Clone_IntoAnOccupiedFolderNamedLikeALoginError_ReportsTheFolderInsteadOfAccessDenied(string folderName) {
            var occupied = Path.Combine(rootPath, folderName);
            Directory.CreateDirectory(occupied);
            File.WriteAllText(Path.Combine(occupied, "existing.txt"), "existing");

            var error = Assert.Throws<PyRevitException>(() => GitInstaller.Clone(upstreamPath, branchName, occupied, null));

            Assert.That(error!.Message, Does.Contain(folderName).And.Not.Contain("Access denied"));
        }

        /// <summary>A server that answers 401 is reported as "access denied" by clone and update checks (#4555).</summary>
        [TestCase(true)]
        [TestCase(false)]
        [Category("Regression")]
        public void CloneAndCheckForUpdates_WhenTheServerAnswers401_ReportAccessDenied(bool withCredentials) {
            using var challenging = new HttpListener();
            var url = $"http://127.0.0.1:{StartOnFreePort(challenging, "127.0.0.1")}/tool.git";
            Serve(challenging, context => {
                context.Response.StatusCode = 401;
                context.Response.AddHeader("WWW-Authenticate", "Basic realm=\"tool\"");
            });
            using (var clone = new Repository(clonePath))
                clone.Config.Set("remote.origin.url", url);
            var credentials = withCredentials ? new GitInstallerAccessTokenCredentials { AccessToken = "secret" } : null;

            var cloneError = Assert.Throws<PyRevitException>(
                () => GitInstaller.Clone(url, branchName, Path.Combine(rootPath, "new"), credentials));
            var checkError = Assert.Throws<PyRevitException>(() => GitInstaller.CheckForUpdates(clonePath, credentials));

            Assert.That(cloneError!.Message, Does.StartWith("Access denied").And.Not.Contain("secret"));
            Assert.That(checkError!.Message, Does.StartWith("Access denied").And.Not.Contain("secret"));
        }

        /// <summary>A proxy that asks for a login is not reported as "access denied to the repository" (#4555).</summary>
        [Test]
        [Category("Regression")]
        public void CheckForUpdates_WhenTheProxyAsksForALogin_ReportsTheProxy() {
            using var proxy = new HttpListener();
            var proxyPort = StartOnFreePort(proxy, "127.0.0.1");
            Serve(proxy, context => {
                context.Response.StatusCode = 407;
                context.Response.AddHeader("Proxy-Authenticate", "Basic realm=\"proxy\"");
            });
            using (var clone = new Repository(clonePath)) {
                clone.Config.Set("http.proxy", $"http://127.0.0.1:{proxyPort}");
                clone.Config.Set("remote.origin.url", $"http://127.0.0.1:{proxyPort}/tool.git");
            }

            var error = Assert.Throws<PyRevitException>(() => GitInstaller.CheckForUpdates(clonePath, null));

            Assert.That(error!.Message, Does.Contain("proxy").And.Not.Contain("Access denied"));
        }

        private static int StartOnFreePort(HttpListener listener, string host) {
            var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            listener.Prefixes.Add($"http://{host}:{port}/");
            listener.Start();
            return port;
        }

        private static void Serve(HttpListener listener, Action<HttpListenerContext> respond) {
            Task.Run(() => {
                while (listener.IsListening) {
                    try {
                        var context = listener.GetContext();
                        respond(context);
                        context.Response.Close();
                    }
                    catch (Exception) {
                        return;
                    }
                }
            });
        }

        private void CommitToUpstream(params string[] names) {
            using var upstream = new Repository(upstreamPath);
            foreach (var name in names)
                CommitFile(upstream, name);
        }

        private static Commit CommitFile(Repository repo, string name, string? content = null) {
            File.WriteAllText(Path.Combine(repo.Info.WorkingDirectory, name + ".txt"), content ?? name);
            Commands.Stage(repo, name + ".txt");
            var author = new Signature("tester", "tester@example.com", DateTimeOffset.Now);
            return repo.Commit(name, author, author);
        }
    }
}
