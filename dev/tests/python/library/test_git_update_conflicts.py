"""An update inside Revit never leaves conflict markers in the files of an extension.

Regression for #4639.
"""

import ast
import logging
from pathlib import Path
import types
import unittest
from unittest import mock

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

PYREVIT_ROOT = Path(__file__).resolve().parents[4] / "pyrevitlib/pyrevit"


class PyRevitException(Exception):
    """Stand-in for the base class, whose text ends with a traceback in pyRevit too."""

    @property
    def msg(self):
        """The message alone."""
        return self.args[0]

    def __str__(self):
        """The message and the traceback."""
        return self.msg + " Traceback: ..."


def _load(path, names, namespace):
    """Execute the named functions and classes of a module that needs Revit to import."""
    tree = ast.parse(path.read_text(encoding="utf-8"))
    tree.body = [node for node in tree.body if getattr(node, "name", None) in names]
    exec(compile(tree, str(path), "exec"), namespace)
    return types.SimpleNamespace(**namespace)


@pytest.mark.regression
class GitPullTests(unittest.TestCase):
    """LibGit2Sharp reports a conflict in the result of the merge, not as an error."""

    def pull(self, status=None, error=None, moves=False, tracks=True):
        """Pull once with a stand-in for LibGit2Sharp that ends the merge like this.

        Args:
            status (str): result of the merge
            error (Exception): raised by the merge
            moves (bool or str): what following a rewritten branch returns,
                "in the way" for a file that stops it, or "old DLL" for a
                pyRevitLabs that can't follow one
            tracks (bool): whether the branch follows a remote branch
        """
        self.libgit = mock.MagicMock()
        self.libgit.MergeOptions.return_value = types.SimpleNamespace(
            FailOnConflict=False
        )
        self.repo = repo = mock.MagicMock()
        repo.MergeFetchedRefs.side_effect = error
        repo.MergeFetchedRefs.return_value.Status = getattr(
            self.libgit.MergeStatus, status or "FastForward"
        )
        in_the_way = type("PyRevitFilesInTheWayException", (Exception,), {})
        follow = mock.MagicMock(
            side_effect=in_the_way("in the way") if moves == "in the way" else None,
            return_value=moves,
        )
        self.git = _load(
            PYREVIT_ROOT / "coreutils" / "git.py",
            (
                "git_pull",
                "_follow_rewritten_branch",
                "_make_pull_options",
                "_raise_if_shallow",
                "PyRevitGitConflictError",
            ),
            {
                "PyRevitException": PyRevitException,
                "RepoInfo": lambda repo: types.SimpleNamespace(repo=repo),
                "get_repo": lambda directory: "reopened " + directory,
                "labs": types.SimpleNamespace(
                    Common=types.SimpleNamespace(GitInstaller=types.SimpleNamespace())
                    if moves == "old DLL"
                    else types.SimpleNamespace(
                        GitInstaller=types.SimpleNamespace(
                            FollowRewrittenBranch=follow
                        ),
                        PyRevitFilesInTheWayException=in_the_way,
                    )
                ),
                "libgit": self.libgit,
                "mlogger": logging.getLogger("git"),
                "safe_strtype": str,
                "_make_pull_signature": lambda: "signature",
                "_process_git_error": mock.MagicMock(side_effect=PyRevitException),
            },
        )
        repo.Head.Tip.Message = "tip"
        repo.Head.IsTracking = tracks
        repo.Info.IsShallow = False
        repo_info = types.SimpleNamespace(
            repo=repo,
            name="Tool.extension",
            directory="Tool.extension",
            username=None,
            password=None,
        )
        return repo, self.git.git_pull(repo_info)

    def test_a_merge_without_conflicts_returns_the_repo(self):
        """Every other result of the merge is a successful update."""
        for status in ("UpToDate", "FastForward", "NonFastForward"):
            with self.subTest(status=status):
                repo, updated = self.pull(status)

                self.assertIs(repo, updated.repo)

    def test_a_conflict_is_an_error(self):
        """The message names the extension, since an update covers all of them."""
        with self.assertRaises(PyRevitException) as raised:
            self.pull("Conflicts")

        self.assertIsInstance(raised.exception, self.git.PyRevitGitConflictError)
        self.assertIn("Tool.extension", str(raised.exception))

    def test_a_conflict_writes_no_files(self):
        """LibGit2Sharp writes conflict markers unless it is told to stop."""
        self.pull()

        options = self.repo.MergeFetchedRefs.call_args.args[1]
        self.assertIs(True, options.FailOnConflict)

    def test_a_branch_that_follows_no_remote_branch_is_not_fetched(self):
        """A fetch would merge another branch, or break a shallow clone."""
        with self.assertRaises(PyRevitException) as raised:
            self.pull(tracks=False)

        self.assertIn("Tool.extension", raised.exception.msg)
        self.assertEqual(0, self.libgit.Commands.Fetch.call_count)

    def test_a_clone_that_moved_to_the_rewritten_branch_is_not_merged(self):
        """The repo is opened again, because its head was moved from outside."""
        _, updated = self.pull(moves=True)

        self.assertEqual("reopened Tool.extension", updated)
        self.assertEqual(1, self.libgit.Commands.Fetch.call_count)
        self.assertEqual(0, self.repo.MergeFetchedRefs.call_count)

    def test_an_older_dll_merges_as_before(self):
        """An update inside Revit replaces pyrevitlib, but not the DLLs in bin."""
        self.pull(moves="old DLL")
        self.assertEqual(1, self.repo.MergeFetchedRefs.call_count)

        with self.assertRaises(PyRevitException):
            self.pull(moves="old DLL", error=RuntimeError("no network"))

    def test_a_file_in_the_way_of_the_rewritten_branch_is_a_conflict(self):
        """Only the user can move the file, so it is reported like a conflict."""
        with self.assertRaises(PyRevitException) as raised:
            self.pull(moves="in the way")

        self.assertIsInstance(raised.exception, self.git.PyRevitGitConflictError)
        self.assertIn('"Tool.extension" was not updated', raised.exception.msg)
        self.assertIn("in the way", raised.exception.msg)
        self.assertEqual(0, self.repo.MergeFetchedRefs.call_count)

    def test_another_error_is_reported_as_before(self):
        """A file that is in use, for example, is not a conflict."""
        with self.assertRaises(PyRevitException) as raised:
            self.pull(error=ValueError("in use"))

        self.assertNotIsInstance(raised.exception, self.git.PyRevitGitConflictError)


@pytest.mark.regression
class UpdateRepoTests(unittest.TestCase):
    """Only the user can resolve a conflict, so it is not just a debug message."""

    def test_a_conflict_is_a_warning(self):
        """The caller logs every other failure as information only."""
        conflict = type("PyRevitGitConflictError", (PyRevitException,), {})
        logger = mock.MagicMock()
        updater = _load(
            PYREVIT_ROOT / "versionmgr" / "updater.py",
            ("update_repo",),
            {
                "credentials": types.SimpleNamespace(
                    PyRevitCredentialUnavailable=OSError
                ),
                "libgit": types.SimpleNamespace(
                    git_pull=mock.MagicMock(side_effect=conflict("not updated")),
                    PyRevitGitAuthenticationError=PermissionError,
                    PyRevitGitConflictError=conflict,
                ),
                "logger": logger,
                "safe_strtype": str,
                "_authenticate": lambda repo_info: None,
                "_remember_credential_host": lambda *_: None,
            },
        )

        with self.assertRaises(conflict):
            updater.update_repo(mock.MagicMock())

        logger.warning.assert_called_once_with("%s", "not updated")


class RewrittenBranchCheckTests(unittest.TestCase):
    """The check asks pyRevitLabs, if that one is recent enough."""

    def check(self, installer):
        """Ask whether the remote branch was rewritten."""
        git = _load(
            PYREVIT_ROOT / "coreutils" / "git.py",
            ("was_remote_branch_rewritten",),
            {
                "labs": types.SimpleNamespace(
                    Common=types.SimpleNamespace(GitInstaller=installer)
                )
            },
        )
        return git.was_remote_branch_rewritten(types.SimpleNamespace(directory="Tool"))

    def test_the_answer_is_for_the_folder_of_the_repo(self):
        """It is the same rule that the update follows."""
        installer = types.SimpleNamespace(
            WasRemoteBranchRewritten=lambda folder: folder == "Tool"
        )
        self.assertTrue(self.check(installer))

    def test_an_older_dll_knows_no_rewritten_branch(self):
        """Revit runs this at startup, where an error would hide other updates."""
        self.assertFalse(self.check(types.SimpleNamespace()))


class PendingUpdatesTests(unittest.TestCase):
    """The Update icon shows when the update button has something to do."""

    def has_pending_updates(self, behind, rewritten, fetched=True):
        """Check a clone that is this many commits behind its remote branch."""
        updater = _load(
            PYREVIT_ROOT / "versionmgr" / "updater.py",
            ("has_pending_updates",),
            {
                "get_updates": lambda repo_info: fetched,
                "libgit": types.SimpleNamespace(
                    compare_branch_heads=lambda repo_info: types.SimpleNamespace(
                        BehindBy=behind
                    ),
                    was_remote_branch_rewritten=lambda repo_info: rewritten,
                ),
            },
        )
        return updater.has_pending_updates(types.SimpleNamespace())

    def test_new_commits_are_an_update(self):
        """This is the usual case."""
        self.assertTrue(self.has_pending_updates(behind=2, rewritten=False))

    @pytest.mark.regression
    def test_a_commit_removed_from_the_remote_branch_is_an_update(self):
        """The clone is not behind then, but the update takes the commit away."""
        self.assertTrue(self.has_pending_updates(behind=0, rewritten=True))

    def test_own_commits_are_no_update(self):
        """The clone is ahead of a remote branch that was not rewritten."""
        self.assertFalse(self.has_pending_updates(behind=0, rewritten=False))

    def test_a_failed_fetch_is_no_update(self):
        """What the last successful fetch left is not news."""
        self.assertFalse(
            self.has_pending_updates(behind=2, rewritten=True, fetched=False)
        )


if __name__ == "__main__":
    unittest.main()
