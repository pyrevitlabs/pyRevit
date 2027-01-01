"""The updater inside Revit never fetches into a shallow clone.

Regression for #4646: LibGit2Sharp deletes ``.git/shallow`` after a fetch that
downloads something, and git can't read the history of the clone without it.
"""

import ast
import logging
import os
from pathlib import Path
import types
import unittest
from unittest import mock

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

PYREVIT_ROOT = Path(__file__).resolve().parents[4] / "pyrevitlib/pyrevit"
CLONE = os.path.join("extensions", "Tool.extension")


class PyRevitException(Exception):
    """Stand-in for the base class, which has the message alone in ``msg``."""

    @property
    def msg(self):
        """The message alone."""
        return self.args[0]


def _load(path, names, namespace):
    """Execute the named functions and classes of a module that needs Revit to import."""
    tree = ast.parse(path.read_text(encoding="utf-8"))
    tree.body = [node for node in tree.body if getattr(node, "name", None) in names]
    exec(compile(tree, str(path), "exec"), namespace)
    return types.SimpleNamespace(**namespace)


def _repo_info(shallow, tracking=True):
    repo = mock.MagicMock()
    repo.Info.IsShallow = shallow
    repo.Head.IsTracking = tracking
    repo.Head.Tip.Message = "tip"
    repo.Network.Remotes = [mock.MagicMock(), mock.MagicMock()]
    return types.SimpleNamespace(
        repo=repo, name="Tool.extension", directory=CLONE + os.sep, head_name="main"
    )


class ShallowCloneTests(unittest.TestCase):
    """The git module and the updater, with a stand-in for LibGit2Sharp."""

    def setUp(self):
        """Load both modules and connect them."""
        self.libgit = mock.MagicMock()
        self.labs = mock.MagicMock()
        self.labs.Common.PyRevitFilesInTheWayException = FileExistsError
        self.labs.Common.GitInstaller.FollowRewrittenBranch.return_value = False
        self.git = _load(
            PYREVIT_ROOT / "coreutils" / "git.py",
            (
                "git_pull",
                "_follow_rewritten_branch",
                "git_fetch",
                "_raise_if_shallow",
                "PyRevitGitAuthenticationError",
                "PyRevitGitConflictError",
                "PyRevitGitShallowCloneError",
            ),
            {
                "PyRevitException": PyRevitException,
                "RepoInfo": lambda repo: types.SimpleNamespace(directory=CLONE),
                "labs": self.labs,
                "libgit": self.libgit,
                "mlogger": logging.getLogger("git"),
                "op": os.path,
                "safe_strtype": str,
                "_make_pull_options": mock.MagicMock(),
                "_make_fetch_options": mock.MagicMock(),
                "_make_pull_signature": mock.MagicMock(),
                "_process_git_error": mock.MagicMock(side_effect=PyRevitException),
            },
        )
        self.logger = mock.MagicMock()
        self.updater = _load(
            PYREVIT_ROOT / "versionmgr" / "updater.py",
            ("update_repo", "get_updates", "_fetch_remote"),
            {
                "credentials": types.SimpleNamespace(
                    PyRevitCredentialUnavailable=OSError
                ),
                "libgit": self.git,
                "logger": self.logger,
                "safe_strtype": str,
                "_authenticate": lambda repo_info: None,
                "_remember_credential_host": lambda *_: None,
            },
        )

    def assert_one_helpful_warning(self):
        """The warning names the folder and the command that repairs it."""
        self.logger.warning.assert_called_once()
        message = self.logger.warning.call_args.args[1]
        self.assertIn('"{}"'.format(CLONE), message)
        self.assertIn("git fetch --unshallow", message)

    @pytest.mark.regression
    def test_an_update_stops_before_the_fetch(self):
        """The caller logs other failures as information only, so this is a warning."""
        with self.assertRaises(PyRevitException):
            self.updater.update_repo(_repo_info(shallow=True))

        self.libgit.Commands.Fetch.assert_not_called()
        self.assert_one_helpful_warning()

    @pytest.mark.regression
    def test_a_check_stops_before_the_fetch(self):
        """Revit runs this at startup; two remotes don't make it two warnings."""
        self.assertFalse(self.updater.get_updates(_repo_info(shallow=True)))

        self.libgit.Commands.Fetch.assert_not_called()
        self.assert_one_helpful_warning()

    def test_a_complete_clone_is_fetched(self):
        """Every other clone is updated and checked as before."""
        self.updater.update_repo(_repo_info(shallow=False))
        self.assertTrue(self.updater.get_updates(_repo_info(shallow=False)))

        self.assertEqual(3, self.libgit.Commands.Fetch.call_count)
        self.logger.warning.assert_not_called()

    def test_a_shallow_clone_of_a_tag_gives_no_warning(self):
        """It follows no branch, so it is never fetched and has nothing to repair."""
        repo_info = _repo_info(shallow=True, tracking=False)
        repo_info.repo.Head.TrackedBranch = None

        self.assertFalse(self.updater.get_updates(repo_info))

        self.libgit.Commands.Fetch.assert_not_called()
        self.logger.warning.assert_not_called()


if __name__ == "__main__":
    unittest.main()
