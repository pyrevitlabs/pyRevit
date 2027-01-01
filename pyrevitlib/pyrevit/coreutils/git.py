"""LibGit2Sharp wrapper module for pyRevit.

Documentation:
    https://github.com/libgit2/libgit2sharp/wiki
"""

import os.path as op
from collections import OrderedDict

from pyrevit import HOST_APP, PyRevitException
from pyrevit import labs
from pyrevit.compat import safe_strtype
from pyrevit.coreutils import get_exception_message
from pyrevit import framework
from pyrevit.framework import DateTime, DateTimeOffset
from pyrevit.coreutils import credentials
from pyrevit.coreutils.logger import get_logger

# pylint: disable=W0703,C0302
mlogger = get_logger(__name__)  # pylint: disable=C0103


GIT_LIB = "LibGit2Sharp"

LIBGIT_DLL = framework.get_dll_file(GIT_LIB)
mlogger.debug("Loading dll: %s", LIBGIT_DLL)

try:
    framework.add_reference_to_file(LIBGIT_DLL)

    import LibGit2Sharp as libgit  # pylint: disable=import-error

except Exception as load_err:
    mlogger.error(
        "Can not load %s module. "
        "This module is necessary for getting pyRevit version "
        "and staying updated. | %s",
        GIT_LIB,
        load_err,
    )


class PyRevitGitAuthenticationError(PyRevitException):
    """Git authentication error."""

    pass


class PyRevitGitConflictError(PyRevitException):
    """An update would overwrite something of the user's, so it changed no file.

    Either the commits of a repo and of its remote branch conflict, or an edited or
    added file is in the way of a rewritten branch.
    """

    pass


class PyRevitGitShallowCloneError(PyRevitException):
    """A repo has only the latest part of its history, so it can't be fetched."""

    pass


class RepoInfo(object):
    """Repo wrapper for passing around repository information.

    Attributes:
        directory (str): repo directory
        name (str): repo name
        head_name (str): head branch name
        last_commit_hash (str): hash of head commit
        repo (str): ``LibGit2Sharp.Repository`` object
        branch (str): current branch name
        username (str): credentials - username
        password (str): credentials - password
        credentials_sent (bool): whether the server asked for the credentials
    """

    def __init__(self, repo):
        self.directory = repo.Info.WorkingDirectory
        self.name = op.basename(op.normpath(self.directory))
        self.head_name = repo.Head.FriendlyName
        self.last_commit_hash = repo.Head.Tip.Id.Sha
        self.repo = repo
        self.branch = repo.Head.FriendlyName
        self.username = self.password = None
        self.credentials_sent = False

    def __repr__(self):
        return "<type 'RepoInfo' head '{}' @ {}>".format(
            self.last_commit_hash, self.directory
        )


def _credentials_hndlr(username, password):
    userpass = libgit.UsernamePasswordCredentials()
    userpass.Username = username
    userpass.Password = password
    return userpass


def _get_credentials_hndlr(username, password, remote_url, on_sent):
    """Answer a login request, but only from the host of the remote.

    A server can redirect a fetch to another host, which then asks for the login.
    A remote that is not an http or https url is not compared.
    """

    def send_credentials(url, uname, types):
        is_web_url = str(remote_url).lower().startswith(("http://", "https://"))
        if is_web_url and not credentials.is_same_host(remote_url, url):
            raise PyRevitGitAuthenticationError(
                "The server asked for a login for {}, which is not the host of the "
                "remote {}. The credentials were not sent.".format(
                    credentials.host_of(url) or "another host",
                    credentials.host_of(remote_url),
                )
            )
        on_sent()
        return _credentials_hndlr(username, password)

    return libgit.Handlers.CredentialsHandler(send_credentials)


def _get_repo_credentials_hndlr(repo_info):
    def mark_sent():
        repo_info.credentials_sent = True

    return _get_credentials_hndlr(
        repo_info.username, repo_info.password, get_fetch_url(repo_info), mark_sent
    )


def _make_pull_options(repo_info):
    mlogger.debug("Making pull options: %s", repo_info)
    pull_ops = libgit.PullOptions()
    pull_ops.FetchOptions = libgit.FetchOptions()
    pull_ops.MergeOptions = libgit.MergeOptions()
    pull_ops.MergeOptions.FailOnConflict = True
    if repo_info.username and repo_info.password:
        mlogger.debug(
            "Making Credentials handler. "
            "(Username and password are available but"
            "will not be logged for privacy purposes.)"
        )

        pull_ops.FetchOptions.CredentialsProvider = _get_repo_credentials_hndlr(
            repo_info
        )

    return pull_ops


def _make_fetch_options(repo_info):
    mlogger.debug("Making fetch options: %s", repo_info)
    fetch_ops = libgit.FetchOptions()
    if repo_info.username and repo_info.password:
        mlogger.debug(
            "Making Credentials handler. "
            "(Username and password are available but"
            "will not be logged for privacy purposes.)"
        )

        fetch_ops.CredentialsProvider = _get_repo_credentials_hndlr(repo_info)

    return fetch_ops


def _make_clone_options(repo_url, username, password, on_sent):
    mlogger.debug("Making clone options.")
    clone_ops = libgit.CloneOptions()

    if username and password:
        mlogger.debug("Making Credentials handler.")
        creds_handler = _get_credentials_hndlr(username, password, repo_url, on_sent)

        # Only set the CredentialsProvider if it's a valid property
        if hasattr(clone_ops, "CredentialsProvider"):
            clone_ops.CredentialsProvider = creds_handler
        elif hasattr(clone_ops, "FetchOptions") and hasattr(
            clone_ops.FetchOptions, "CredentialsProvider"
        ):
            clone_ops.FetchOptions.CredentialsProvider = creds_handler
        else:
            mlogger.warning(
                "CloneOptions does not support CredentialsProvider. "
                "Skipping credentials."
            )

    return clone_ops


def _make_pull_signature():
    mlogger.debug("Creating pull signature for username: %s", HOST_APP.username)
    return libgit.Signature(
        HOST_APP.username, HOST_APP.username, DateTimeOffset(DateTime.Now)
    )


def _process_git_error(exception_err):
    exception_msg = safe_strtype(exception_err)
    # libgit2 reports a missing or rejected authentication callback with its own
    # wording rather than a 401. Left untranslated it reads like a libgit2
    # internal, sends the user looking at the wrong thing, and hides the real
    # cause: a token that is absent, expired, or stored under a different
    # Windows profile. Map every authentication-shaped message onto the one
    # exception the callers already know how to report.
    auth_markers = (
        "401",
        "remote authentication required but no callback set",
        "too many redirects or authentication replays",
        "credentials could not be read",
        "credentials were not sent",
    )
    if any(marker in exception_msg for marker in auth_markers):
        raise PyRevitGitAuthenticationError(get_exception_message(exception_err))
    else:
        raise PyRevitException(get_exception_message(exception_err))


def get_repo(repo_dir):
    """Return repo object for given git repo directory.

    Args:
        repo_dir (str): full path of git repo directory

    Returns:
        (RepoInfo): repo object
    """
    repo = libgit.Repository(repo_dir)
    return RepoInfo(repo)


def get_fetch_url(repo_info):
    """Return the url that :func:`git_fetch` and :func:`git_pull` contact.

    Args:
        repo_info (RepoInfo): target repo object

    Returns:
        (str): url of the remote the checked-out branch follows, or None when it
            follows none
    """
    remote_name = repo_info.repo.Head.RemoteName
    remote = repo_info.repo.Network.Remotes[remote_name] if remote_name else None
    return remote.Url if remote else None


def _raise_if_shallow(repo_info):
    """Stop before a fetch into a shallow clone.

    LibGit2Sharp deletes ``.git/shallow`` after a fetch that downloads something,
    and without that file git can't read the history any more. A clone whose head
    follows no remote branch is never fetched, so it passes.
    """
    repo = repo_info.repo
    if repo.Head.IsTracking and repo.Info.IsShallow:
        raise PyRevitGitShallowCloneError(
            '"{}" is a shallow clone, which pyRevit can\'t update. Run '
            '"git fetch --unshallow" in that folder first, which downloads the rest '
            "of its history.".format(op.normpath(repo_info.directory))
        )


def _follow_rewritten_branch(repo_info):
    """Move a fetched repo to its remote branch, if that one was rewritten.

    Note:
        An update inside Revit replaces pyrevitlib, but not the DLLs in ``bin``, so
        the loaded pyRevitLabs can be older than this file. The repo is merged then,
        as it was before pyRevitLabs could do this.

    Returns:
        (bool): whether the repo was moved, so that there is nothing to merge
    """
    if not hasattr(labs.Common.GitInstaller, "FollowRewrittenBranch"):
        return False
    try:
        return labs.Common.GitInstaller.FollowRewrittenBranch(repo_info.directory)
    except labs.Common.PyRevitFilesInTheWayException:
        raise PyRevitGitConflictError(
            '"{}" was not updated: its remote branch was rewritten, and a file you '
            "edited or added is in the way. Save a copy of your files, then install "
            "it again.".format(repo_info.name)
        )


def git_pull(repo_info):
    """Pull the current head of given repo.

    A repo whose commits were all on the remote branch before is not merged with
    that branch after it was rewritten, as by a force push, but moved to it.

    Important:
        An update that conflicts changes no file, so conflict markers never get
        into them, and edits and added files are kept. Files that git ignores are
        replaced.

    Args:
        repo_info (RepoInfo): target repo object

    Returns:
        (RepoInfo): repo object with updated head

    Raises:
        PyRevitGitConflictError: the commits conflict, or an edited or added file
            is in the way of the rewritten branch, so nothing was changed
        PyRevitGitShallowCloneError: the repo is a shallow clone, so nothing was
            fetched
        PyRevitException: the branch follows no remote branch, or the update failed
    """
    _raise_if_shallow(repo_info)
    repo = repo_info.repo
    if not repo.Head.IsTracking or not repo.Head.RemoteName:
        raise PyRevitException(
            '"{}" is not on a branch that follows a remote branch.'.format(
                repo_info.name
            )
        )
    try:
        pull_options = _make_pull_options(repo_info)
        libgit.Commands.Fetch(
            repo, repo.Head.RemoteName, [], pull_options.FetchOptions, None
        )
        if _follow_rewritten_branch(repo_info):
            mlogger.debug("Moved to the rewritten branch: %s", repo_info.directory)
            return get_repo(repo_info.directory)

        merge_result = repo.MergeFetchedRefs(
            _make_pull_signature(), pull_options.MergeOptions
        )
        if merge_result.Status == libgit.MergeStatus.Conflicts:
            raise PyRevitGitConflictError(
                '"{}" was not updated: its commits and those of its remote branch '
                "conflict. Merge them with git, or install it again.".format(
                    repo_info.name
                )
            )

        mlogger.debug("Successfully pulled repo: %s", repo_info.directory)
        head_msg = safe_strtype(repo.Head.Tip.Message).replace("\n", "")

        mlogger.debug("New head is: %s > %s", repo.Head.Tip.Id.Sha, head_msg)
        return RepoInfo(repo)

    except PyRevitGitConflictError:
        raise

    except Exception as pull_err:
        mlogger.debug("Failed git pull: %s | %s", repo_info.directory, pull_err)
        _process_git_error(pull_err)


def was_remote_branch_rewritten(repo_info):
    """Tell whether :func:`git_pull` would move the repo to a rewritten branch.

    The repo is not behind its remote branch when commits were only removed from
    there, so :func:`compare_branch_heads` doesn't show it.

    Args:
        repo_info (RepoInfo): target repo object, already fetched

    Returns:
        (bool): whether the remote branch was rewritten and the repo has no commits
            of its own; False when the loaded pyRevitLabs is too old to tell
    """
    installer = labs.Common.GitInstaller
    return hasattr(
        installer, "WasRemoteBranchRewritten"
    ) and installer.WasRemoteBranchRewritten(repo_info.directory)


def git_fetch(repo_info):
    """Fetch current branch of given repo.

    Args:
        repo_info (RepoInfo): target repo object

    Returns:
        (RepoInfo): repo object with updated head

    Raises:
        PyRevitGitShallowCloneError: the repo is a shallow clone, so nothing was
            fetched
    """
    _raise_if_shallow(repo_info)
    repo = repo_info.repo
    try:
        libgit.Commands.Fetch(
            repo,
            repo.Head.TrackedBranch.RemoteName,
            [],
            _make_fetch_options(repo_info),
            "fetching pyrevit updates",
        )

        mlogger.debug("Successfully pulled repo: %s", repo_info.directory)
        head_msg = safe_strtype(repo.Head.Tip.Message).replace("\n", "")

        mlogger.debug("New head is: %s > %s", repo.Head.Tip.Id.Sha, head_msg)
        return RepoInfo(repo)

    except Exception as fetch_err:
        mlogger.debug("Failed git fetch: %s | %s", repo_info.directory, fetch_err)
        _process_git_error(fetch_err)


def git_clone(repo_url, clone_dir, username=None, password=None):
    """Clone git repository to given location.

    Args:
        repo_url (str): repo .git url
        clone_dir (str): destination path
        username (str): credentials - username
        password (str): credentials - password

    Returns:
        (bool): whether the server asked for the credentials
    """
    requests = []
    try:
        libgit.Repository.Clone(
            repo_url,
            clone_dir,
            _make_clone_options(
                repo_url, username, password, lambda: requests.append(repo_url)
            ),
        )

        mlogger.debug("Completed git clone: %s @ %s", repo_url, clone_dir)
        return bool(requests)

    except Exception as clone_err:
        mlogger.debug(
            "Error cloning repo: %s to %s | %s", repo_url, clone_dir, clone_err
        )
        _process_git_error(clone_err)


def compare_branch_heads(repo_info):
    """Compare local and remote branch heads and return ???

    Args:
        repo_info (RepoInfo): target repo object
    """
    # FIXME: need return type. possibly simplify
    repo = repo_info.repo
    repo_branches = repo.Branches

    mlogger.debug("Repo branches: %s", [b.FriendlyName for b in repo_branches])

    for branch in repo_branches:
        if branch.FriendlyName == repo_info.branch and not branch.IsRemote:
            try:
                if branch.TrackedBranch:
                    mlogger.debug(
                        "Comparing heads: %s of %s",
                        branch.CanonicalName,
                        branch.TrackedBranch.CanonicalName,
                    )

                    hist_div = repo.ObjectDatabase.CalculateHistoryDivergence(
                        branch.Tip, branch.TrackedBranch.Tip
                    )
                    return hist_div
            except Exception as compare_err:
                mlogger.error(
                    "Can not compare branch %s in repo: %s | %s",
                    branch,
                    repo,
                    safe_strtype(compare_err).replace("\n", ""),
                )
        else:
            mlogger.debug("Skipping remote branch: %s", branch.CanonicalName)


def get_all_new_commits(repo_info):
    """Fetch and return new commits ahead of current head.

    Args:
        repo_info (RepoInfo): target repo object

    Returns:
        (OrderedDict[str, str]): ordered dict of commit hash:message
    """
    repo = repo_info.repo
    current_commit = repo_info.last_commit_hash

    ref_commit = repo.Lookup(libgit.ObjectId(current_commit), libgit.ObjectType.Commit)

    # Let's only consider the refs that lead to this commit...
    refs = repo.Refs.ReachableFrom([ref_commit])

    # ...and create a filter that will retrieve all the commits...
    commit_filter = libgit.CommitFilter()
    commit_filter.IncludeReachableFrom = refs
    commit_filter.ExcludeReachableFrom = ref_commit
    commit_filter.SortBy = libgit.CommitSortStrategies.Time

    commits = repo.Commits.QueryBy(commit_filter)
    commitsdict = OrderedDict()
    for commit in commits:
        if commit in repo.Head.Commits or commit in repo.Head.TrackedBranch.Commits:
            commitsdict[commit.Id.ToString()] = commit.MessageShort

    return commitsdict
