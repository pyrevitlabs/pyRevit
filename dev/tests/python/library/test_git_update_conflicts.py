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
    """LibGit2Sharp reports a conflict in the result of the pull, not as an error."""

    def pull(self, status=None, error=None):
        """Pull once with a stand-in for LibGit2Sharp that ends the merge like this."""
        self.libgit = mock.MagicMock()
        self.libgit.MergeOptions.return_value = types.SimpleNamespace(
            FailOnConflict=False
        )
        self.libgit.Commands.Pull.side_effect = error
        self.libgit.Commands.Pull.return_value.Status = getattr(
            self.libgit.MergeStatus, status or "FastForward"
        )
        self.git = _load(
            PYREVIT_ROOT / "coreutils" / "git.py",
            (
                "git_pull",
                "_make_pull_options",
                "_raise_if_shallow",
                "PyRevitGitConflictError",
            ),
            {
                "PyRevitException": PyRevitException,
                "RepoInfo": lambda repo: types.SimpleNamespace(repo=repo),
                "libgit": self.libgit,
                "mlogger": logging.getLogger("git"),
                "safe_strtype": str,
                "_make_pull_signature": lambda: "signature",
                "_process_git_error": mock.MagicMock(side_effect=PyRevitException),
            },
        )
        repo = mock.MagicMock()
        repo.Head.Tip.Message = "tip"
        repo.Info.IsShallow = False
        repo_info = types.SimpleNamespace(
            repo=repo, name="Tool.extension", directory="", username=None, password=None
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

        options = self.libgit.Commands.Pull.call_args.args[2]
        self.assertIs(True, options.MergeOptions.FailOnConflict)

    def test_another_error_is_reported_as_before(self):
        """A file that is in use, for example, is not a conflict."""
        with self.assertRaises(PyRevitException) as raised:
            self.pull(error=ValueError("in use"))

        self.assertNotIsInstance(raised.exception, self.git.PyRevitGitConflictError)


class AuthenticationError(PyRevitException):
    """Stand-in for a login that the server refused."""


class ConflictError(PyRevitException):
    """Stand-in for a conflict."""


@pytest.mark.regression
class UpdateRepoTests(unittest.TestCase):
    """What only the user can fix is not just a debug message.

    The refused login was found in the review of #4648.
    """

    def update(self, error):
        """Update a repository whose pull fails, and return the warning."""
        logger = mock.MagicMock()
        updater = _load(
            PYREVIT_ROOT / "versionmgr" / "updater.py",
            ("update_repo",),
            {
                "credentials": types.SimpleNamespace(
                    PyRevitCredentialUnavailable=OSError
                ),
                "libgit": types.SimpleNamespace(
                    git_pull=mock.MagicMock(side_effect=error("not updated")),
                    PyRevitGitAuthenticationError=AuthenticationError,
                    PyRevitGitConflictError=ConflictError,
                ),
                "logger": logger,
                "safe_strtype": str,
                "_authenticate": lambda repo_info: None,
                "_remember_credential_host": lambda *_: None,
            },
        )

        with self.assertRaises(error):
            updater.update_repo(mock.MagicMock(directory="Tool"))

        logger.warning.assert_called_once()
        text, *values = logger.warning.call_args.args
        return text % tuple(values)

    def test_a_conflict_is_a_warning(self):
        """The caller logs every other failure as information only."""
        self.assertEqual("not updated", self.update(ConflictError))

    def test_a_refused_login_is_a_warning(self):
        """An expired token stays refused until the user replaces it."""
        self.assertEqual(
            "Can not login to git repository to get updates: Tool | not updated",
            self.update(AuthenticationError),
        )

    def check_for_updates(self, *fetches):
        """Check a repository with two remotes; return the result and the logger."""
        logger = mock.MagicMock()
        updater = _load(
            PYREVIT_ROOT / "versionmgr" / "updater.py",
            ("get_updates",),
            {
                "libgit": types.SimpleNamespace(
                    PyRevitGitAuthenticationError=AuthenticationError
                ),
                "logger": logger,
                "_fetch_remote": mock.MagicMock(side_effect=fetches),
            },
        )
        repo_info = mock.MagicMock(directory="Tool")
        repo_info.repo.Network.Remotes = [
            types.SimpleNamespace(Name="origin"),
            types.SimpleNamespace(Name="upstream"),
        ]

        return updater.get_updates(repo_info), logger

    def test_a_refused_login_is_a_warning_in_the_check_for_updates_too(self):
        """Every fetch goes to the tracked remote, so a second remote adds nothing."""
        refused = AuthenticationError("status 401")

        fetched, logger = self.check_for_updates(refused, refused)

        self.assertFalse(fetched)
        logger.warning.assert_called_once()
        text, *values = logger.warning.call_args.args
        self.assertEqual(
            "Can not login to git repository to check for updates: Tool | status 401",
            text % tuple(values),
        )

    def test_a_refused_login_after_a_fetch_keeps_what_was_fetched(self):
        """The new commits are there, so they still count as an update."""
        fetched, _ = self.check_for_updates(None, AuthenticationError("status 401"))

        self.assertTrue(fetched)


if __name__ == "__main__":
    unittest.main()
