"""Handle updating pyRevit repository and its extensions."""

import pyrevit.coreutils.git as libgit
from pyrevit.compat import safe_strtype
from pyrevit.coreutils import credentials
from pyrevit.coreutils import envvars
from pyrevit.coreutils.logger import get_logger
from pyrevit import versionmgr
from pyrevit.versionmgr import upgrade

from pyrevit.userconfig import user_config
from pyrevit.extensions import extensionmgr

import time

# pylint: disable=C0103,W0703
logger = get_logger(__name__)


COREUPDATE_TRIGGER = "COREUPDATE"

COREUPDATE_MESSAGE = (
    '<div class="coreupdatewarn">'
    "<strong>IMPORTANT</strong>\n"
    "pyRevit has a major core update. This update "
    "<u>can not</u> be applied when Revit is running. "
    "Please close all Revit instances, and update the clone "
    "using the pyRevit CLI. Start Revit "
    "again after the update and pyRevit will load with "
    "the new core changes."
    "</div>"
)


def _check_connection(host="8.8.8.8", port=53, timeout=3):
    """Check for internet access by opening a socket to the given host.

    Note:
        socket is imported here so that a session that never checks for
        updates does not pay to import it.
    """
    import socket

    try:
        socket.setdefaulttimeout(timeout)
        socket.socket(socket.AF_INET, socket.SOCK_STREAM).connect((host, port))
        logger.debug("Internet access detected.")
        return True
    except socket.error as ex:
        logger.debug("No internet access detected. %s", ex)
        return False


def _get_extension_credentials(repo_info, fetch_url):
    """Resolve the stored credential for a repository.

    The gate is whether a credential is actually stored, not the
    ``private_repo`` flag. pyRevit sets that flag for every shipped extension
    that has no credential at all, so treating it as "needs auth" sends public
    repos down an authenticated path and says nothing about a real credential
    that is present.

    Args:
        repo_info (RepoInfo): repository to authenticate against. For an
            installed extension its ``name`` is the extension folder name
            including the postfix, which is the config section name.
        fetch_url (str): url the repository is fetched from, or None

    Returns:
        tuple: ``(username, secret)``, or ``(None, None)`` when no credential is
        stored for the host of the repository.
    """
    if not fetch_url:
        return None, None
    try:
        stored = credentials.get_credential(repo_info.name, remote_url=fetch_url)
    except credentials.PyRevitCredentialUnavailable:
        # Stored but unreadable. Returning (None, None) here would make libgit2
        # attempt an anonymous fetch and report a missing authentication
        # callback, naming the wrong problem. Propagate so the caller can tell
        # the user to re-enter their token.
        raise
    except Exception as cred_err:
        logger.debug(
            "Could not read a stored credential for %s: %s", repo_info.name, cred_err
        )
        return None, None

    if stored is None:
        return None, None
    return stored.username, stored.secret


def _authenticate(repo_info):
    """Give a repository the credential for the host it is fetched from.

    Replaces what an earlier fetch left on the same object, so a token never
    stays there after the url has changed.

    Returns:
        str: url of the fetch, or None when the branch follows no remote
    """
    repo_info.username = repo_info.password = None
    repo_info.credentials_sent = False
    fetch_url = libgit.get_fetch_url(repo_info)
    repo_info.username, repo_info.password = _get_extension_credentials(
        repo_info, fetch_url
    )
    return fetch_url


def _remember_credential_host(repo_info, fetch_url):
    """Tie a credential stored without a host to the one that just accepted it."""
    if repo_info.credentials_sent:
        credentials.remember_host(repo_info.name, fetch_url, repo_info.password)


def _fetch_remote(remote, repo_info):
    logger.debug("Fetching remote: %s of %s", remote.Name, repo_info.directory)
    fetch_url = _authenticate(repo_info)
    libgit.git_fetch(repo_info)
    _remember_credential_host(repo_info, fetch_url)


def get_thirdparty_ext_repos():
    """Return a list of repos for installed third-party extensions."""
    processed_paths = set()
    valid_exts = []
    ext_repos = []
    logger.debug("Finding installed repos...")
    ext_info_list = extensionmgr.get_thirdparty_extension_data()

    for ext_info in ext_info_list:
        repo_path = libgit.libgit.Repository.Discover(ext_info.directory)
        if repo_path:
            repo_info = libgit.get_repo(repo_path)
            if repo_info:
                valid_exts.append(ext_info)
                if repo_info.directory not in processed_paths:
                    processed_paths.add(repo_info.directory)
                    ext_repos.append(repo_info)

    logger.debug("Valid third-party extensions for update: %s", valid_exts)

    return ext_repos


def get_all_extension_repos():
    """Return a list of repos for all installed extensions."""
    logger.debug("Finding all extension repos.")
    # pyrevit main repo
    repo_info_list = []
    pyrevit_repo = versionmgr.get_pyrevit_repo()
    if pyrevit_repo:
        repo_info_list.append(pyrevit_repo)
    # add all thirdparty extension repos
    repo_info_list.extend(get_thirdparty_ext_repos())
    logger.debug("Repos are: %s", repo_info_list)
    return repo_info_list


def update_repo(repo_info):
    """Update repository.

    Args:
        repo_info (pyrevit.coreutils.git.RepoInfo):
            repository info wrapper object

    Returns:
        (pyrevit.coreutils.git.RepoInfo): info of the updated repository

    Raises:
        PyRevitGitConflictError: its commits conflict with those of the remote
            branch, so no file was changed; also logged as a warning
        PyRevitGitShallowCloneError: it is a shallow clone, so nothing was
            fetched; also logged as a warning
        PyRevitCredentialUnavailable: a stored token can't be read; also logged
            as a warning
        PyRevitGitAuthenticationError: the server refused the login; also logged
            as a warning
    """
    repo = repo_info.repo
    logger.debug("Updating repo: %s", repo_info.directory)
    head_msg = safe_strtype(repo.Head.Tip.Message).replace("\n", "")
    logger.debug("Current head is: %s > %s", repo_info.head_name, head_msg)

    # Credential resolution is inside the try so an unreadable stored token is
    # reported as the credential problem it is. Left outside, it would escape as a
    # bare exception and the caller would collapse it into a generic
    # "can not update repo", losing the only message that says what to do.
    try:
        fetch_url = _authenticate(repo_info)
        updated_repo_info = libgit.git_pull(repo_info)
        _remember_credential_host(repo_info, fetch_url)
        logger.debug("Successfully updated repo: %s", updated_repo_info.directory)
        return updated_repo_info

    except credentials.PyRevitCredentialUnavailable as cred_err:
        logger.warning(
            "Can not authenticate with %s: %s Re-enter the token in the "
            "extension manager.",
            repo_info.name,
            cred_err,
        )
        raise

    except libgit.PyRevitGitAuthenticationError as auth_err:
        logger.warning(
            "Can not login to git repository to get updates: %s | %s",
            repo_info.directory,
            auth_err.msg,
        )
        raise auth_err

    except libgit.PyRevitGitConflictError as conflict_err:
        logger.warning("%s", conflict_err.msg)
        _remember_credential_host(repo_info, fetch_url)
        raise conflict_err

    except libgit.PyRevitGitShallowCloneError as shallow_err:
        logger.warning("%s", shallow_err.msg)
        raise shallow_err

    except Exception as update_err:
        logger.debug("Failed updating repo: %s | %s", repo_info, update_err)
        raise update_err


def get_updates(repo_info):
    """Fetch updates on repository.

    A refused login, an unreadable token and a shallow clone are logged as a
    warning, because only the user can fix them. Other failures are debug messages.

    Args:
        repo_info (pyrevit.coreutils.git.RepoInfo):
            repository info wrapper object

    Returns:
        bool: True if a fetch was successful. A refused login or a shallow clone
            ends the check at once, as every fetch goes to the tracked remote.
    """
    repo = repo_info.repo
    at_least_one_fetch_was_successful = False

    logger.debug("Fetching updates for: %s", repo_info.directory)
    for remote in repo.Network.Remotes:
        try:
            _fetch_remote(remote, repo_info)
            at_least_one_fetch_was_successful = True

        except libgit.PyRevitGitAuthenticationError as auth_err:
            logger.warning(
                "Can not login to git repository to check for updates: %s | %s",
                repo_info.directory,
                auth_err.msg,
            )
            return False

        except credentials.PyRevitCredentialUnavailable as cred_err:
            # Not a network problem and not a "no updates" answer: the token is
            # stored but unreadable, and only the user can fix it. Logged at
            # warning so an update check that silently never authenticates is
            # still diagnosable.
            logger.warning(
                "Can not authenticate with %s: %s Re-enter the token in the "
                "extension manager.",
                repo_info.name,
                cred_err,
            )
            continue

        except libgit.PyRevitGitShallowCloneError as shallow_err:
            logger.warning("%s", shallow_err.msg)
            return False

        except Exception:
            logger.debug("Failed fetching updates: %s", repo_info)
            continue

    if at_least_one_fetch_was_successful:
        return True

    return False


def has_pending_updates(repo_info):
    """Check for updates on repository.

    Args:
        repo_info (pyrevit.coreutils.git.RepoInfo):
            repository info wrapper object

    Returns:
        bool: True if the repo's remote is ahead of the local branch head.
    """
    if get_updates(repo_info):
        hist_div = libgit.compare_branch_heads(repo_info)
        if hist_div.BehindBy > 0:
            return True
    return False


CHECKUPDATES_TTL_SECONDS = 15 * 60


def check_for_updates():
    """Check whether any available repo has pending updates.

    Fetches every remote on every repo, which the Update smart button's
    __selfinit__ calls on every session load/reload. Cached in-process for
    CHECKUPDATES_TTL_SECONDS so rapid reloads (e.g. while developing) don't
    re-hit the network each time. A no-internet result is never cached, so
    a transient outage doesn't suppress update detection for the full TTL.
    """
    now = time.time()
    last_check = envvars.get_pyrevit_env_var(envvars.CHECKUPDATES_TIMESTAMP_ENVVAR)
    if last_check is not None and (now - last_check) < CHECKUPDATES_TTL_SECONDS:
        return envvars.get_pyrevit_env_var(envvars.CHECKUPDATES_RESULT_ENVVAR)

    if not _check_connection():
        logger.warning("No internet access detected. Skipping check for updates.")
        return False

    result = _check_for_updates_uncached()
    envvars.set_pyrevit_env_var(envvars.CHECKUPDATES_TIMESTAMP_ENVVAR, now)
    envvars.set_pyrevit_env_var(envvars.CHECKUPDATES_RESULT_ENVVAR, result)
    return result


def _check_for_updates_uncached():
    if _check_connection():
        logger.info("Checking for updates...")

        for repo in get_all_extension_repos():
            if has_pending_updates(repo):
                logger.info("Updates are available for %s...", repo.name)
                return True
            else:
                logger.info("%s is up-to-date...", repo.name)
        return False
    else:
        logger.warning("No internet access detected. Skipping check for updates.")
        return False


def has_core_updates():
    """Check whether pyRevit repo has core updates.

    This would require host application to be closed to release the file lock
    of core DLLs so they can be updated separately.
    """
    pyrevit_repo = versionmgr.get_pyrevit_repo()
    if pyrevit_repo and get_updates(pyrevit_repo):
        new_commits = libgit.get_all_new_commits(pyrevit_repo)

        logger.debug("Checking new commits on pyrevit repo.")
        for cmt_sha, cmt_msg in new_commits.items():
            logger.debug("%s: %s", cmt_sha, cmt_msg)
            if COREUPDATE_TRIGGER in cmt_msg:
                logger.debug("pyrevit repo has core update at %s: %s", cmt_sha, cmt_msg)
                return True

    return False


def _add_advice(advice, repo_info, update_err):
    """Add what only the user can do about a failed update, if anything.

    Covers the errors that :func:`update_repo` logs as a warning.
    """
    if isinstance(update_err, credentials.PyRevitCredentialUnavailable):
        advice.append("{}: {}".format(repo_info.name, update_err))
    elif isinstance(update_err, libgit.PyRevitGitAuthenticationError):
        advice.append(
            "{}: the login failed ({}). If it needs an access token, enter a "
            "new one in the extension manager.".format(
                repo_info.name, update_err.msg.rstrip(".")
            )
        )
    elif isinstance(
        update_err,
        (libgit.PyRevitGitConflictError, libgit.PyRevitGitShallowCloneError),
    ):
        advice.append(update_err.msg)


def update_pyrevit(advice=None):
    """Update pyrevit and its extension repositories.

    Args:
        advice (list[str]): receives a message for each repository that is not
            updated until the user does something about it, such as a shallow
            clone. A command has to show them itself, after this returns: the
            logger of this module opens no output window, and a reload closes
            the open ones.

    Returns:
        bool: True if a reload was triggered (updates were applied), so a
            caller running from inside a session load (e.g. postload
            autoupdate) knows the current session was just replaced.
    """
    advice = [] if advice is None else advice
    if _check_connection():
        third_party_updated = False
        pyrevit_updated = False
        pyrevit_has_coreupdates = has_core_updates()
        thirdparty_repos = get_thirdparty_ext_repos()

        logger.debug("List of thirdparty repos to be updated: %s", thirdparty_repos)

        # update third-party extensions first, one by one
        for repo_info in thirdparty_repos:
            logger.debug("Updating repo: %s", repo_info.directory)
            try:
                upped_repo_info = update_repo(repo_info)
                logger.info(
                    ":inbox_tray: Successfully updated: %s to %s",
                    upped_repo_info.name,
                    upped_repo_info.last_commit_hash[:7],
                )
                third_party_updated = True
            except Exception as err:
                logger.info(
                    "Can not update repo: %s (Run in debug to see why)", repo_info.name
                )
                _add_advice(advice, repo_info, err)

        # now update pyrevit repo and reload
        pyrevit_repo = versionmgr.get_pyrevit_repo()
        if pyrevit_repo:
            if not pyrevit_has_coreupdates:
                logger.debug("Updating pyrevit repo: %s", pyrevit_repo.directory)
                try:
                    upped_pyrevit_repo_info = update_repo(pyrevit_repo)
                    logger.info(
                        ":inbox_tray: Successfully updated: %s to %s",
                        upped_pyrevit_repo_info.name,
                        upped_pyrevit_repo_info.last_commit_hash[:7],
                    )
                    pyrevit_updated = True
                except Exception as err:
                    logger.info(
                        "Can not update pyrevit repo (Run in debug to see why) | %s",
                        err,
                    )
                    _add_advice(advice, pyrevit_repo, err)
                # perform upgrade tasks
                logger.info("Upgrading settings...")
                upgrade.upgrade_existing_pyrevit()
        if not pyrevit_has_coreupdates:
            if third_party_updated or pyrevit_updated:
                # now reload pyrevit
                from pyrevit.loader import sessionmgr

                sessionmgr.reload_pyrevit()
                return True
            else:
                logger.info("pyRevit and extensions seem to be up-to-date.")
                return False
        else:
            from pyrevit import script

            output = script.get_output()
            output.print_html(COREUPDATE_MESSAGE)
            logger.debug("Core updates. Skippin update and reload.")
            return False
    else:
        logger.warning("No internet access detected. Skipping update.")
        return False
