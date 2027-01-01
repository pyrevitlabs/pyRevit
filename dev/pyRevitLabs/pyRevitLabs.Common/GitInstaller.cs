using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LibGit2Sharp;
using LibGit2Sharp.Handlers;
using pyRevitLabs.Common.Extensions;
using pyRevitLabs.NLog;

namespace pyRevitLabs.Common {
    // git exceptions
    public class pyRevitInvalidGitCloneException : PyRevitException {
        public pyRevitInvalidGitCloneException() { }

        public pyRevitInvalidGitCloneException(string invalidClonePath) { Path = invalidClonePath; }

        public string Path { get; set; }

        public override string Message {
            get {
                return String.Format("Path \"{0}\" is not a valid git clone.", Path);
            }
        }
    }

    public enum UpdateStatus {
        Error,
        Conflicts,
        NonFastForward,
        FastForward,
        UpToDate,
    }

    /// <summary>
    /// How far a clone is from the remote branch it tracks, as measured by <see cref="GitInstaller.CheckForUpdates"/>.
    /// </summary>
    public sealed class UpdateCheckResult {
        public UpdateCheckResult(string branch, string trackedBranch, int behindBy, int aheadBy, bool wasRewritten = false) {
            Branch = branch;
            TrackedBranch = trackedBranch;
            BehindBy = behindBy;
            AheadBy = aheadBy;
            WasRewritten = wasRewritten;
        }

        /// <summary>The checked-out local branch.</summary>
        public string Branch { get; }

        /// <summary>The remote branch it tracks, such as <c>origin/main</c>.</summary>
        public string TrackedBranch { get; }

        /// <summary>Commits on the remote branch that the local branch does not have.</summary>
        public int BehindBy { get; }

        /// <summary>Commits on the local branch that the remote branch does not have.</summary>
        public int AheadBy { get; }

        /// <summary>
        /// Whether the remote branch had all the commits counted in <see cref="AheadBy"/> before, so that an update
        /// takes them away. They are the user's own otherwise.
        /// </summary>
        public bool WasRewritten { get; }

        public bool UpdateAvailable => BehindBy > 0 || WasRewritten;
    }

    public abstract class GitInstallerCredentials {
        public abstract bool IsValid();
        public abstract Credentials GetCredentials();
    }

    public class GitInstallerUsernamePasswordCredentials : GitInstallerCredentials {
        public string Username { get; set; }
        public string Password { get; set; }

        public override Credentials GetCredentials() {
            return new UsernamePasswordCredentials { Username = Username, Password = Password };
        }

        public override bool IsValid() {
            return Username != null && Password != null;
        }
    }
    public class GitInstallerAccessTokenCredentials : GitInstallerCredentials {
        public string Username { get; set; } = "pyrevit-cli";
        public string AccessToken { get; set; }

        public override Credentials GetCredentials() {
            return new UsernamePasswordCredentials { Username = Username, Password = AccessToken };
        }

        public override bool IsValid() {
            return Username != null && AccessToken != null;
        }
    }

    public static class GitInstaller {
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();

        // git identity defaults
        private const string commiterName = "eirannejad";
        private const string commiterEmail = "eirannejad@gmail.com";
        private static Identity commiterId = new Identity(commiterName, commiterEmail);
        private const string RebaseTempBranchPrefix = "pyrevit-rebasetemp-";


        // public methods
        /// <summary>
        /// Clones a repository and checks out a branch or a tag.
        /// </summary>
        /// <param name="branchName">
        /// The branch or tag to check out, or null for the default branch. A branch wins over a tag of the
        /// same name.
        /// </param>
        /// <remarks>
        /// The name is looked up on the remote first, so an unknown one fails before anything is downloaded.
        /// A tag leaves HEAD detached at its commit, as <c>git clone --branch</c> does: the clone is on no
        /// branch, so <see cref="ForcedUpdate"/> refuses it.
        /// </remarks>
        /// <exception cref="PyRevitException">
        /// No branch or tag has that name, access was denied, or the clone failed.
        /// </exception>
        public static Repository Clone(string repoPath, string branchName, string destPath, GitInstallerCredentials creds, bool checkout = true) {
            // build options and clone
            var cloneOps = new CloneOptions() { Checkout = checkout, BranchName = branchName };

            // add username and password to clone options, if provided by user
            if (creds is GitInstallerCredentials && creds.IsValid())
                cloneOps.FetchOptions.CredentialsProvider = CredentialsFor(creds, repoPath);
            try {
                if (branchName != null && IsRemoteTag(repoPath, branchName, cloneOps.FetchOptions.CredentialsProvider))
                    return CloneTag(repoPath, branchName, destPath, cloneOps);

                // attempt at cloning the repo
                logger.Debug("Cloning \"{0}\" branch \"{1}\" to \"{2}\"", repoPath.RedactUrlCredentials(), branchName, destPath);
                Repository.Clone(repoPath, destPath, cloneOps);

                // make repository object and return
                return new Repository(destPath);
            }
            catch (PyRevitException) {
                throw;
            }
            catch (Exception ex) {
                // .Clone method does not return any specific exceptions for authentication failures
                // so let's translate the cryptic exception messages to something meaninful for the user
                if (ex.Message.Contains("remote authentication required") || ex.Message.Contains("too many redirects or authentication replays"))
                    throw new PyRevitException("Access denied to the repository. Try providing --username and --password");
                // otherwise, wrap and return the original message
                else
                    throw new PyRevitException(ex.Message, ex);
            }
        }

        private static bool IsRemoteTag(string repoPath, string name, CredentialsHandler credentialsProvider) {
            var remoteRefs = Repository.ListRemoteReferences(repoPath, credentialsProvider)
                .Select(reference => reference.CanonicalName)
                .ToList();
            if (remoteRefs.Contains("refs/heads/" + name))
                return false;
            if (remoteRefs.Contains("refs/tags/" + name))
                return true;
            throw new PyRevitException(
                String.Format("No branch or tag named \"{0}\" in \"{1}\"", name, repoPath.RedactUrlCredentials()));
        }

        /// <remarks>
        /// The clone option for a branch name only finds branches, so the repository is cloned without a
        /// checkout first. When a later step fails, what was cloned is deleted again, as LibGit2Sharp does for
        /// a failed branch clone. A folder that existed before was empty, or the clone would have failed, so it
        /// is emptied and kept.
        /// </remarks>
        private static Repository CloneTag(string repoPath, string tagName, string destPath, CloneOptions cloneOps) {
            var checkout = cloneOps.Checkout;
            var isNewFolder = !Directory.Exists(destPath);
            cloneOps.BranchName = null;
            cloneOps.Checkout = false;
            logger.Debug("Cloning \"{0}\" tag \"{1}\" to \"{2}\"", repoPath.RedactUrlCredentials(), tagName, destPath);
            Repository.Clone(repoPath, destPath, cloneOps);

            Repository repo = null;
            try {
                repo = new Repository(destPath);
                var taggedCommit = repo.Tags[tagName]?.PeeledTarget as Commit
                    ?? throw new PyRevitException(String.Format("Tag \"{0}\" does not point to a commit.", tagName));
                if (checkout)
                    Commands.Checkout(repo, taggedCommit);
                else
                    repo.Refs.UpdateTarget("HEAD", taggedCommit.Sha);
                return repo;
            }
            catch {
                repo?.Dispose();
                DeleteFailedClone(destPath, keepFolder: !isNewFolder);
                throw;
            }
        }

        private static void DeleteFailedClone(string clonePath, bool keepFolder) {
            try {
                if (keepFolder)
                    CommonUtils.DeleteDirectoryContents(clonePath);
                else
                    CommonUtils.DeleteDirectory(clonePath);
            }
            catch (Exception ex) {
                logger.Warn("Could not delete the incomplete clone \"{0}\" | {1}", clonePath, ex.Message);
            }
        }

        // checkout a repo branch. Looks up remotes for that branch if the local doesn't exist
        // @handled @logs
        public static void CheckoutBranch(string repoPath, string branchName) {
            try {
                using (var repo = new Repository(repoPath)) {
                    // get local branch, or make one (and fetch from remote) if doesn't exist
                    Branch targetBranch = repo.Branches[branchName];
                    if (targetBranch is null) {
                        logger.Debug(string.Format("Branch \"{0}\" does not exist in local clone. " +
                                                   "Attemping to checkout from remotes...", branchName));
                        // lookup remotes for the branch otherwise
                        foreach (Remote remote in OriginFirst(repo.Network.Remotes)) {
                            string remoteBranchPath = remote.Name + "/" + branchName;
                            Branch remoteBranch = repo.Branches[remoteBranchPath];
                            if (remoteBranch != null) {
                                // create a local branch, with remote branch as tracking; update; and checkout
                                Branch localBranch = repo.CreateBranch(branchName, remoteBranch.Tip);
                                repo.Branches.Update(localBranch, b => b.TrackedBranch = remoteBranch.CanonicalName);
                                break;
                            }
                        }
                    }

                    // now checkout the branch
                    logger.Debug("Checkign out branch \"{0}\"...", branchName);
                    Commands.Checkout(repo, branchName);
                }
            }
            catch (Exception ex) {
                throw new PyRevitException(ex.Message, ex);
            }
        }

        private static IEnumerable<Remote> OriginFirst(RemoteCollection remotes) {
            var origin = remotes[PyRevitLabsConsts.DefaultRemoteName];
            if (origin != null)
                yield return origin;
            foreach (var remote in remotes)
                if (remote.Name != PyRevitLabsConsts.DefaultRemoteName)
                    yield return remote;
        }

        /// <summary>
        /// Brings the checked-out branch up to date with its remote and discards uncommitted edits to tracked files.
        /// </summary>
        /// <remarks>
        /// Important: the fetch comes before anything is discarded, so the edits are kept when it fails or the
        /// remote no longer has the branch. Commits that conflict are not merged, so conflict markers never get into
        /// the files. The edits are kept then too, unless one of them is to a .gitattributes file and hides the
        /// conflict from the check before the merge. A clone without commits of its own is not merged with a
        /// rewritten branch but moved to it, see <see cref="FollowRewrittenBranch"/>.
        /// </remarks>
        /// <returns><see cref="UpdateStatus.Conflicts"/> when the commits conflict, so nothing was merged.</returns>
        /// <exception cref="PyRevitException">
        /// HEAD is detached, its branch tracks no remote branch, the repository is a shallow clone, the fetch failed
        /// or the remote no longer has the branch, in which case the checked-out files are not changed, or the update
        /// failed after that.
        /// </exception>
        public static UpdateStatus ForcedUpdate(string repoPath, GitInstallerCredentials creds) {
            logger.Debug("Force updating repo \"{0}\"...", repoPath);
            try {
                using (var repo = new Repository(repoPath)) {
                    if (!TryGetUpstreamRemote(repo, out var remote))
                        throw new PyRevitException(string.Format(
                            "\"{0}\" is not on a branch that tracks a remote branch, so there is nothing to update from.",
                            repoPath));
                    ThrowIfShallow(repo, repoPath);

                    var fetchOpts = new FetchOptions();

                    // add username and password to clone options, if provided by user
                    if (creds is GitInstallerCredentials && creds.IsValid())
                        fetchOpts.CredentialsProvider = CredentialsFor(creds, remote.Url);

                    Commands.Fetch(repo, remote.Name, Array.Empty<string>(), fetchOpts, null);
                    var upstreamTip = FindFetchedUpstream(repo) ?? throw MissingRemoteBranch(repo.Head, repoPath);
                    var isReplaced = IsReplacedBy(repo, upstreamTip);
                    if (isReplaced) {
                        ThrowIfOperationIsUnfinished(repo, repoPath);
                        if (!IsStaged(repo, upstreamTip))
                            UnstageAddedFiles(repo, repoPath);
                    }
                    else if (!repo.ObjectDatabase.CanMergeWithoutConflict(repo.Head.Tip, upstreamTip))
                        return UpdateStatus.Conflicts;

                    // before updating, let's first
                    // forced checkout to overwrite possible local changes
                    // Re: https://github.com/pyrevitlabs/pyRevit/issues/229
                    var checkoutOptions = new CheckoutOptions();
                    checkoutOptions.CheckoutModifiers = CheckoutModifiers.Force;
                    Commands.Checkout(repo, repo.Head, checkoutOptions);

                    if (isReplaced) {
                        MoveBranchTo(repo, upstreamTip, repoPath);
                        return UpdateStatus.NonFastForward;
                    }

                    var res = repo.Merge(upstreamTip,
                                         new Signature("GitInstaller",
                                                       commiterEmail,
                                                       new DateTimeOffset(DateTime.Now)),
                                         new MergeOptions { FailOnConflict = true });

                    // process the results and let user know
                    if (res.Status == MergeStatus.FastForward) {
                        logger.Debug("Fast-Forwarded repo \"{0}\"", repoPath);
                        return UpdateStatus.FastForward;
                    }
                    else if (res.Status == MergeStatus.NonFastForward) {
                        logger.Debug("Non-Fast-Forwarded repo \"{0}\"", repoPath);
                        return UpdateStatus.NonFastForward;
                    }
                    else if (res.Status == MergeStatus.Conflicts) {
                        logger.Debug("Conflicts on updating clone \"{0}\"", repoPath);
                        return UpdateStatus.Conflicts;
                    }

                    logger.Debug("Repo \"{0}\" is already up to date.", repoPath);
                    return UpdateStatus.UpToDate;
                }
            }
            catch (PyRevitException) {
                throw;
            }
            catch (Exception ex) {
                throw new PyRevitException(ex.Message, ex);
            }
        }

        /// <summary>
        /// Moves the checked-out branch to its remote branch, as the last fetch found it, when that one was rewritten,
        /// as by a force push, and the clone has no commits of its own.
        /// </summary>
        /// <remarks>
        /// Merging a rewritten branch conflicts with the commits it replaced, or brings them back. A commit is not the
        /// clone's own once the remote branch had it, so one the user pushed is replaced too.
        /// <para>
        /// Important: edits, staged or not, and added files are kept. When the rewritten branch has another version of
        /// one of them, nothing is changed. Files that git ignores are replaced, as by a merge.
        /// </para>
        /// </remarks>
        /// <returns>False when there is nothing to move, so that a merge is the way to update.</returns>
        /// <exception cref="PyRevitFilesInTheWayException">An edited or added file would be overwritten.</exception>
        /// <exception cref="PyRevitException">The move failed for another reason.</exception>
        public static bool FollowRewrittenBranch(string repoPath) {
            try {
                using (var repo = new Repository(repoPath)) {
                    var upstreamTip = FindRewrittenUpstream(repo);
                    if (upstreamTip is null)
                        return false;
                    ThrowIfOperationIsUnfinished(repo, repoPath);
                    if (!IsStaged(repo, upstreamTip) && HasStagedEditsInTheWay(repo, upstreamTip))
                        throw new PyRevitFilesInTheWayException(repoPath, null);
                    MoveBranchTo(repo, upstreamTip, repoPath);
                    return true;
                }
            }
            catch (PyRevitException) {
                throw;
            }
            catch (Exception ex) {
                throw new PyRevitException(ex.Message, ex);
            }
        }

        /// <summary>
        /// Tells whether <see cref="FollowRewrittenBranch"/> would move the checked-out branch. Changes nothing and
        /// doesn't fetch.
        /// </summary>
        public static bool WasRemoteBranchRewritten(string repoPath) {
            try {
                using (var repo = new Repository(repoPath))
                    return FindRewrittenUpstream(repo) != null;
            }
            catch (Exception ex) {
                throw new PyRevitException(ex.Message, ex);
            }
        }

        private static Commit FindRewrittenUpstream(Repository repo) {
            if (!TryGetUpstreamRemote(repo, out _))
                return null;
            var upstreamTip = FindFetchedUpstream(repo);
            return upstreamTip != null && IsReplacedBy(repo, upstreamTip) ? upstreamTip : null;
        }

        /// <summary>
        /// Tells whether HEAD has commits that <paramref name="upstreamTip"/> lacks, all of which the remote branch
        /// had before.
        /// </summary>
        /// <remarks>
        /// The former tips of the remote branch are in the reflog of the remote-tracking branch. Without that log the
        /// commits count as the user's own.
        /// </remarks>
        private static bool IsReplacedBy(Repository repo, Commit upstreamTip) {
            bool HasAllOfHead(Commit tip) =>
                repo.ObjectDatabase.CalculateHistoryDivergence(repo.Head.Tip, tip).AheadBy == 0;

            var tracked = repo.Head.TrackedBranch;
            if (tracked?.Tip is null || repo.Head.Tip is null || HasAllOfHead(upstreamTip))
                return false;
            return repo.Refs.Log(tracked.CanonicalName)
                .SelectMany(entry => new[] { entry.To, entry.From })
                .Concat(new[] { tracked.Tip.Id })
                .Distinct()
                .Select(id => repo.Lookup<Commit>(id))
                .Any(formerTip => formerTip != null && HasAllOfHead(formerTip));
        }

        private static void ThrowIfOperationIsUnfinished(Repository repo, string repoPath) {
            if (repo.Info.CurrentOperation != CurrentOperation.None)
                throw new PyRevitException(string.Format(
                    "\"{0}\" was not updated: a git {1} in it is not finished. Finish or abort it with git, or install it again.",
                    repoPath, repo.Info.CurrentOperation.ToString().ToLowerInvariant()));
        }

        /// <summary>
        /// Takes new files that are not committed yet out of the index. A forced checkout deletes staged ones and keeps
        /// untracked ones.
        /// </summary>
        /// <exception cref="PyRevitFilesInTheWayException">
        /// The file on disk is not the staged version, which would be lost. Nothing is changed.
        /// </exception>
        private static void UnstageAddedFiles(Repository repo, string repoPath) {
            var exactPaths = new CompareOptions { Similarity = SimilarityOptions.None };
            var added = repo.Diff.Compare<TreeChanges>(repo.Head.Tip.Tree, DiffTargets.Index, null, null, exactPaths)
                .Added.Select(change => change.Path).ToList();
            if (added.Any(path => repo.RetrieveStatus(path) != FileStatus.NewInIndex))
                throw new PyRevitFilesInTheWayException(repoPath, null);
            added.ForEach(repo.Index.Remove);
            repo.Index.Write();
        }

        /// <summary>
        /// Tells whether the index has exactly the files of a commit. Before a move to that commit, this is what an
        /// interrupted move left: its checkout was complete, but the branch was not moved yet.
        /// </summary>
        private static bool IsStaged(Repository repo, Commit commit) =>
            !repo.Diff.Compare<TreeChanges>(commit.Tree, DiffTargets.Index).Any();

        /// <summary>
        /// Tells whether the index has an edit of a file that differs in <paramref name="target"/>. The checkout only
        /// notices one that is in the file on disk too.
        /// </summary>
        private static bool HasStagedEditsInTheWay(Repository repo, Commit target) {
            var head = repo.Head.Tip;
            return repo.Diff.Compare<TreeChanges>(head.Tree, DiffTargets.Index)
                .SelectMany(change => new[] { change.Path, change.OldPath })
                .Distinct()
                .Any(path => FileVersion(target, path) != FileVersion(head, path));
        }

        /// <summary>The mode and content id of a file in a commit, or null when it has none at that path.</summary>
        private static string FileVersion(Commit commit, string path) {
            var entry = commit[path];
            return entry is null || entry.TargetType == TreeEntryTargetType.Tree
                ? null
                : $"{entry.Mode} {entry.Target.Id}";
        }

        /// <summary>
        /// Checks out a commit and moves the current branch to it. The checkout comes first and changes nothing when a
        /// file is in the way.
        /// </summary>
        private static void MoveBranchTo(Repository repo, Commit commit, string repoPath) {
            logger.Debug("Moving \"{0}\" from {1} to the rewritten branch at {2}", repoPath, repo.Head.Tip.Sha, commit.Sha);
            try {
                if (!IsStaged(repo, commit))
                    repo.Checkout(commit.Tree, null, new CheckoutOptions());
            }
            catch (CheckoutConflictException ex) {
                throw new PyRevitFilesInTheWayException(repoPath, ex);
            }
            repo.Reset(ResetMode.Soft, commit);
        }

        /// <summary>
        /// Fetches from the remote of the checked-out branch and reports how many commits the branch is behind or
        /// ahead of its tracking branch, and whether that one was rewritten.
        /// </summary>
        /// <remarks>
        /// The fetch downloads new commits into the repository and moves the remote-tracking refs, but leaves the
        /// checked-out branch, the index and the working tree as they are, so a following
        /// <see cref="ForcedUpdate"/> finds them already downloaded. It prunes remote-tracking refs the remote no
        /// longer has, so a deleted remote branch is reported instead of read from its stale ref.
        /// <para>
        /// Credentials are only handed to the host of the remote. A redirect to another host that asks for
        /// credentials fails the fetch without sending them.
        /// </para>
        /// </remarks>
        /// <exception cref="PyRevitException">
        /// HEAD is detached or the branch has no remote tracking branch, so there is nothing to compare against;
        /// the repository is a shallow clone; the remote could not be reached; or the credentials were refused.
        /// </exception>
        public static UpdateCheckResult CheckForUpdates(string repoPath, GitInstallerCredentials creds) {
            logger.Debug("Checking repo \"{0}\" for updates...", repoPath);
            try {
                using (var repo = new Repository(repoPath)) {
                    var head = repo.Head;
                    if (!TryGetUpstreamRemote(repo, out var remote))
                        throw new PyRevitException(string.Format(
                            "\"{0}\" is not on a branch that tracks a remote branch, so there is nothing to compare against.",
                            repoPath));
                    ThrowIfShallow(repo, repoPath);

                    var fetchOpts = new FetchOptions { Prune = true };
                    if (creds is GitInstallerCredentials && creds.IsValid())
                        fetchOpts.CredentialsProvider = CredentialsFor(creds, remote.Url);

                    Commands.Fetch(repo, remote.Name, remote.FetchRefSpecs.Select(spec => spec.Specification), fetchOpts, null);

                    var branch = repo.Branches[head.FriendlyName];
                    var trackedTip = branch.TrackedBranch?.Tip ?? throw MissingRemoteBranch(head, repoPath);
                    var divergence = repo.ObjectDatabase.CalculateHistoryDivergence(branch.Tip, trackedTip);
                    return new UpdateCheckResult(
                        branch.FriendlyName,
                        branch.TrackedBranch.FriendlyName,
                        divergence.BehindBy ?? 0,
                        divergence.AheadBy ?? 0,
                        IsReplacedBy(repo, trackedTip));
                }
            }
            catch (PyRevitException) {
                throw;
            }
            catch (Exception ex) {
                if (ex.Message.Contains("remote authentication required") || ex.Message.Contains("too many redirects or authentication replays"))
                    throw new PyRevitException("Access denied to the repository. Try providing --token, or --username and --password", ex);
                throw new PyRevitException(ex.Message, ex);
            }
        }

        /// <summary>
        /// Moves the checked-out branch of a clone to a commit, found by its full or abbreviated hash.
        /// </summary>
        /// <remarks>
        /// The commit can be anywhere in the clone's object database, such as on another branch, on a
        /// remote-tracking branch or ahead of the checked-out head, not only in the history of HEAD.
        /// The value is resolved as a git revision, so a branch name such as <c>origin/master</c> or an
        /// annotated or lightweight tag name works too.
        /// </remarks>
        /// <exception cref="PyRevitException">
        /// The commit is not in the clone, the abbreviated hash matches more than one object, or the
        /// rebase failed.
        /// </exception>
        public static void RebaseToCommit(string repoPath, string commitHash) {
            try {
                using (var repo = new Repository(repoPath)) {
                    logger.Debug("Searching for commit \"{0}\"...", commitHash);
                    var commit = PeelToCommit(repo.Lookup(commitHash));
                    if (commit != null) {
                        logger.Debug("Commit found.");
                        RebaseToCommit(repo, commit);
                        return;
                    }
                }
            }
            catch (AmbiguousSpecificationException ex) {
                throw new PyRevitException(
                    String.Format("Commit hash \"{0}\" matches more than one object. Use more characters of the hash.", commitHash),
                    ex);
            }
            catch (Exception ex) {
                throw new PyRevitException(ex.Message, ex);
            }

            // if it gets here with no errors, it means commit could not be found
            // I'm avoiding throwing an exception inside my own try:catch
            throw new PyRevitException(String.Format("Can not find commit with hash \"{0}\"", commitHash));
        }

        /// <summary>
        /// Moves the checked-out branch of a clone to the commit a tag points to.
        /// </summary>
        /// <remarks>
        /// Tag names match ignoring case. Annotated and lightweight tags both work, and the tagged
        /// commit does not need to be in the history of HEAD.
        /// </remarks>
        /// <exception cref="PyRevitException">
        /// No tag has that name, the tag does not point to a commit, or the rebase failed.
        /// </exception>
        public static void RebaseToTag(string repoPath, string tagName) {
            var tagFound = false;
            try {
                using (var repo = new Repository(repoPath)) {
                    logger.Debug("Searching for tag \"{0}\" target commit...", tagName);
                    foreach (Tag tag in repo.Tags) {
                        if (tag.FriendlyName.ToLower() == tagName.ToLower()) {
                            tagFound = true;
                            if (tag.PeeledTarget is Commit taggedCommit) {
                                logger.Debug("Tag target commit found.");
                                RebaseToCommit(repo, taggedCommit);
                                return;
                            }
                            break;
                        }
                    }
                }
            }
            catch (Exception ex) {
                throw new PyRevitException(ex.Message, ex);
            }

            // if it gets here with no errors, it means commit could not be found
            // I'm avoiding throwing an exception inside my own try:catch
            if (tagFound)
                throw new PyRevitException(String.Format("Tag \"{0}\" does not point to a commit.", tagName));
            throw new PyRevitException(String.Format("Can not find tag \"{0}\"", tagName));
        }

        // change origin url to the provided url
        // @handled @logs
        public static void SetRemoteUrl(string repoPath, string remoteName, string remoteUrl) {
            try {
                using (var repo = new Repository(repoPath)) {
                    logger.Debug("Setting origin to \"{0}\"...", remoteUrl);
                    repo.Network.Remotes.Update(remoteName, r => r.Url = remoteUrl);
                }
            }
            catch (Exception ex) {
                throw new PyRevitException(ex.Message, ex);
            }
        }

        // check to see if a directory is a git repo
        // @handled @logs
        public static bool IsValidRepo(string repoPath) {
            logger.Debug("Verifying repo validity \"{0}\"", repoPath);
            return Repository.IsValid(repoPath);
        }

        // get the checkedout branch from repopath
        // @handled @logs
        public static string GetCheckedoutBranch(string repoPath) {
            if (IsValidRepo(repoPath)) {
                using (var repo = new Repository(repoPath))
                    return repo.Head.FriendlyName;
            }
            logger.Debug("Can not determine head branch for \"{0}\"", repoPath);
            return null;
        }

        // get the checkedout branch from repopath
        // @handled @logs
        public static string GetHeadCommit(string repoPath) {
            string head = null;
            if (IsValidRepo(repoPath)) {
                using (var repo = new Repository(repoPath))
                    head = repo.Head?.Tip?.Id.ToString();
            }
            if (head is null)
                logger.Debug("Can not determine head commit hash for \"{0}\"", repoPath);
            return head;
        }

        /// <summary>
        /// Tells whether the checked-out branch has commits that are not on its tracking branch.
        /// </summary>
        /// <returns>
        /// False when the folder is not a repository or the branch has no usable tracking branch, including
        /// one whose remote ref no longer exists.
        /// </returns>
        public static bool IsLocalAheadOfTrackingBranch(string repoPath) {
            if (!IsValidRepo(repoPath))
                return false;

            using (var repo = new Repository(repoPath)) {
                if (!TryGetTrackedTip(repo, out var trackedTip))
                    return false;

                return repo.ObjectDatabase.CalculateHistoryDivergence(repo.Head.Tip, trackedTip).AheadBy > 0;
            }
        }

        /// <summary>
        /// Tells whether the checked-out branch tracks a remote branch whose ref still exists; a branch tracking
        /// another local branch does not count.
        /// </summary>
        public static bool HasTrackingBranch(string repoPath) {
            if (!IsValidRepo(repoPath))
                return false;

            using (var repo = new Repository(repoPath))
                return TryGetTrackedTip(repo, out _);
        }

        /// <summary>
        /// Tells whether the checked-out branch and its tracking branch point at the same history.
        /// </summary>
        /// <returns>
        /// True when the folder is not a repository or the branch has no usable tracking branch.
        /// </returns>
        public static bool IsSyncedWithTrackingBranch(string repoPath) {
            if (!IsValidRepo(repoPath))
                return true;

            using (var repo = new Repository(repoPath)) {
                if (!TryGetTrackedTip(repo, out var trackedTip))
                    return true;

                var divergence = repo.ObjectDatabase.CalculateHistoryDivergence(repo.Head.Tip, trackedTip);
                return divergence.AheadBy == 0 && divergence.BehindBy == 0;
            }
        }

        /// <summary>
        /// Tells whether HEAD points at a commit instead of a branch, as after a tag or commit checkout.
        /// </summary>
        public static bool IsHeadDetached(string repoPath) {
            if (!IsValidRepo(repoPath))
                return false;

            using (var repo = new Repository(repoPath))
                return repo.Info.IsHeadDetached;
        }

        /// <summary>
        /// Tells whether the checkout of a repository finished: the index exists and no tracked file is missing
        /// from the working tree.
        /// </summary>
        /// <remarks>
        /// Modified, staged, untracked and ignored files do not count as incomplete; only tracked files
        /// absent from disk do. A clone interrupted before its checkout completed has no index.
        /// </remarks>
        public static bool HasCompleteWorkingTree(string repoPath) {
            if (!IsValidRepo(repoPath))
                return false;

            using (var repo = new Repository(repoPath)) {
                if (!File.Exists(Path.Combine(repo.Info.Path, "index")))
                    return false;

                var options = new StatusOptions { IncludeUntracked = false, IncludeIgnored = false };
                return !repo.RetrieveStatus(options).Any(entry => entry.State.HasFlag(FileStatus.DeletedFromWorkdir));
            }
        }

        private static bool TryGetTrackedTip(Repository repo, out Commit trackedTip) {
            var tracked = repo.Head?.TrackedBranch;
            trackedTip = tracked != null && tracked.IsRemote ? tracked.Tip : null;
            return trackedTip != null && repo.Head.Tip != null;
        }

        /// <summary>
        /// Reads the url of a named remote of a git repository.
        /// </summary>
        /// <param name="repoPath">The repository folder.</param>
        /// <param name="remoteName">The remote name, such as <c>origin</c>.</param>
        /// <returns>
        /// The remote url, or null when the folder is not a valid repository or the remote does not exist.
        /// </returns>
        /// <exception cref="PyRevitException">The repository could not be read.</exception>
        public static string GetRemoteUrl(string repoPath, string remoteName) {
            if (IsValidRepo(repoPath)) {
                try {
                    using (var repo = new Repository(repoPath))
                        return repo.Network.Remotes[remoteName]?.Url;
                }
                catch (Exception ex) {
                    logger.Debug("Can not determine remote \"{0}\" url for \"{1}\"", remoteName, repoPath);
                    throw new PyRevitException(ex.Message, ex);
                }
            }
            return null;
        }

        /// <summary>
        /// Tells whether the checked-out branch has an upstream branch configured on a remote, whether or not its
        /// remote-tracking ref has been fetched yet.
        /// </summary>
        /// <returns>
        /// False when the folder is not a repository, HEAD is detached, the branch tracks nothing on a remote, or
        /// the remote's fetch refspecs leave the upstream branch out.
        /// </returns>
        public static bool HasConfiguredUpstream(string repoPath) {
            if (!IsValidRepo(repoPath))
                return false;

            using (var repo = new Repository(repoPath))
                return TryGetUpstreamRemote(repo, out _);
        }

        /// <summary>
        /// Tells whether a repository has only the latest part of its history, as after <c>git clone --depth</c>.
        /// Neither <see cref="ForcedUpdate"/> nor <see cref="CheckForUpdates"/> accepts it.
        /// </summary>
        /// <returns>False when the folder is not a repository.</returns>
        public static bool IsShallowClone(string repoPath) {
            if (!IsValidRepo(repoPath))
                return false;

            using (var repo = new Repository(repoPath))
                return repo.Info.IsShallow;
        }

        /// <summary>
        /// Stops before a fetch into a shallow clone. LibGit2Sharp deletes <c>.git/shallow</c> after a fetch that
        /// downloads something, and without that file Git can't read the history any more.
        /// </summary>
        private static void ThrowIfShallow(Repository repo, string repoPath) {
            if (repo.Info.IsShallow)
                throw new PyRevitException(string.Format(
                    "\"{0}\" is a shallow clone, which pyRevit can't update. "
                    + "Run \"git fetch --unshallow\" in that folder first, which downloads the rest of its history.",
                    repoPath));
        }

        private static bool TryGetUpstreamRemote(Repository repo, out Remote remote) {
            remote = null;
            var head = repo.Head;
            if (!head.IsTracking
                || string.IsNullOrEmpty(head.RemoteName)
                || string.IsNullOrEmpty(head.UpstreamBranchCanonicalName))
                return false;

            remote = repo.Network.Remotes[head.RemoteName];
            return remote != null;
        }

        /// <summary>
        /// The commit of the remote branch that HEAD tracks, or null when the last fetch did not find the branch or
        /// did not mark it for merging. Reads FETCH_HEAD, since the remote-tracking branch can be older when the
        /// remote was rewritten.
        /// </summary>
        /// <remarks>
        /// The entry has to name the branch: when the remote is configured to fetch listed branches, all of them are
        /// marked for merging.
        /// </remarks>
        private static Commit FindFetchedUpstream(Repository repo) {
            const string branchPrefix = "refs/heads/";
            var upstream = repo.Head.UpstreamBranchCanonicalName;
            var description = upstream.StartsWith(branchPrefix, StringComparison.Ordinal)
                ? $"branch '{upstream.Substring(branchPrefix.Length)}' of "
                : $"'{upstream}' of ";
            var fetchHead = Path.Combine(repo.Info.Path, "FETCH_HEAD");
            if (!File.Exists(fetchHead))
                return null;
            var entry = File.ReadLines(fetchHead).FirstOrDefault(line => line.Contains("\t\t" + description));
            return entry is null ? null : repo.Lookup<Commit>(entry.Substring(0, entry.IndexOf('\t')));
        }

        /// <summary>
        /// The error for a repository that <see cref="ForcedUpdate"/> left alone because of
        /// <see cref="UpdateStatus.Conflicts"/>. Says what the user can do.
        /// </summary>
        public static PyRevitException ConflictingCommits(string repoPath) =>
            new PyRevitException(string.Format(
                "\"{0}\" was not updated: its commits and those of its remote branch conflict. "
                + "Merge them with git, or install it again.",
                repoPath));

        private static PyRevitException MissingRemoteBranch(Branch branch, string repoPath) =>
            new PyRevitException(string.Format(
                "The remote branch \"{0}\" of \"{1}\" no longer exists.",
                branch.UpstreamBranchCanonicalName, repoPath));

        /// <summary>
        /// Builds the credentials callback of a fetch, which answers only for the host of the remote.
        /// </summary>
        /// <exception cref="PyRevitException">
        /// Thrown from the callback when the server asks for credentials for another host, as after a redirect.
        /// </exception>
        internal static CredentialsHandler CredentialsFor(GitInstallerCredentials creds, string remoteUrl) {
            return (requestUrl, _usernameFromUrl, _credTypes) => {
                if (!IsSameAuthority(remoteUrl, requestUrl))
                    throw new PyRevitException(string.Format(
                        "The server asked for credentials for \"{0}\", which is not the host of the remote \"{1}\". "
                        + "The credentials were not sent.",
                        requestUrl.RedactUrlCredentials(), remoteUrl.RedactUrlCredentials()));
                return creds.GetCredentials();
            };
        }

        /// <summary>
        /// Tells whether credentials meant for <paramref name="remoteUrl"/> may be sent to <paramref name="requestUrl"/>:
        /// the same host and port, or the same host upgraded from http to https on the same port or between the
        /// default ports.
        /// </summary>
        /// <remarks>A remote that is not an absolute url, such as an scp-style address, is not compared.</remarks>
        internal static bool IsSameAuthority(string remoteUrl, string requestUrl) {
            if (!Uri.TryCreate(remoteUrl, UriKind.Absolute, out var remote))
                return true;

            if (!Uri.TryCreate(requestUrl, UriKind.Absolute, out var request)
                || !string.Equals(remote.IdnHost, request.IdnHost, StringComparison.OrdinalIgnoreCase))
                return false;
            if (remote.Port != request.Port && !(remote.IsDefaultPort && request.IsDefaultPort))
                return false;
            return remote.Scheme == request.Scheme
                || (remote.Scheme == Uri.UriSchemeHttp && request.Scheme == Uri.UriSchemeHttps);
        }

        /// <summary>
        /// Reads the url of the remote that the checked-out branch fetches from, which is the one an update talks to.
        /// </summary>
        /// <returns>
        /// The remote url, or null when the folder is not a valid repository or the branch has no remote of its own.
        /// </returns>
        public static string GetTrackingRemoteUrl(string repoPath) {
            if (!IsValidRepo(repoPath))
                return null;

            using (var repo = new Repository(repoPath)) {
                string remoteName = repo.Head?.RemoteName;
                return string.IsNullOrEmpty(remoteName) ? null : repo.Network.Remotes[remoteName]?.Url;
            }
        }

        /// <summary>
        /// Tells whether two clone sources point at the same repository.
        /// </summary>
        /// <param name="first">A remote URL, scp-style address or local path, such as a stored remote.</param>
        /// <param name="second">The source to compare with.</param>
        /// <returns>True when both resolve to the same repository; false when either is empty.</returns>
        /// <remarks>
        /// Credentials, scheme, a trailing <c>.git</c>, trailing slashes, backslash use and host case are
        /// ignored. The path case is significant for remote URLs, and a different port counts as a
        /// different remote. Local sources compare as full paths, ignoring case; relative local paths resolve
        /// against the process working directory and <c>file://</c> URLs compare as their local path. Two
        /// scp-style addresses differ when only one path starts with a slash, since that path starts at the
        /// server root instead of the remote user's home. A home-relative scp-style path also differs from an
        /// <c>ssh://</c> URL, whose path is always absolute.
        /// </remarks>
        public static bool AreSameRemote(string first, string second) {
            return RemoteAddressComparer.AreSame(first, second);
        }

        // private methods
        private static Commit PeelToCommit(GitObject gitObject) {
            while (gitObject is TagAnnotation annotation)
                gitObject = annotation.Target;
            return gitObject as Commit;
        }

        // rebase current branch to a specific commit
        // @handled @logs
        private static void RebaseToCommit(Repository repo, Commit commit) {
            logger.Debug("Rebasing to commit \"{0}\"", commit.Id);
            var tempBranch = repo.CreateBranch(RebaseTempBranchPrefix + Guid.NewGuid().ToString("N"), commit);
            try {
                repo.Rebase.Start(repo.Head, repo.Head, tempBranch, commiterId, new RebaseOptions());
            }
            finally {
                repo.Branches.Remove(tempBranch);
            }
        }

    }
}
