"""An update inside Revit never leaves conflict markers in the files of an extension."""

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
    """Stand-in for the base class of the errors in ``coreutils.git``."""


def _load(path, names, namespace):
    """Execute the named functions and classes of a module that needs Revit to import."""
    tree = ast.parse(path.read_text(encoding="utf-8"))
    tree.body = [node for node in tree.body if getattr(node, "name", None) in names]
    exec(compile(tree, str(path), "exec"), namespace)
    return types.SimpleNamespace(**namespace)


def _git(calls, mergeable, merge_error=None):
    git = _load(
        PYREVIT_ROOT / "coreutils" / "git.py",
        ("git_pull", "PyRevitGitConflictError"),
        {
            "PyRevitException": PyRevitException,
            "RepoInfo": lambda repo: types.SimpleNamespace(repo=repo),
            "git_fetch": lambda repo_info: calls.append("fetch"),
            "libgit": mock.MagicMock(),
            "mlogger": logging.getLogger("git"),
            "safe_strtype": str,
            "_make_pull_signature": lambda: "signature",
            "_process_git_error": mock.MagicMock(side_effect=PyRevitException),
        },
    )
    repo = mock.MagicMock()
    repo.Head.TrackedBranch.FriendlyName = "origin/main"
    repo.Head.Tip.Message = "tip"
    repo.ObjectDatabase.CanMergeWithoutConflict.side_effect = lambda *_: (
        calls.append("try the merge") or mergeable
    )
    repo.MergeFetchedRefs.side_effect = lambda *_: calls.append("merge")
    if merge_error:
        repo.MergeFetchedRefs.side_effect = merge_error
    return git, types.SimpleNamespace(repo=repo, name="Tool.extension", directory="")


@pytest.mark.regression
class GitPullTests(unittest.TestCase):
    """The merge is tried in memory before it changes a file."""

    def test_the_remote_branch_is_merged_when_nothing_conflicts(self):
        calls = []
        git, repo_info = _git(calls, mergeable=True)

        self.assertIs(repo_info.repo, git.git_pull(repo_info).repo)

        self.assertEqual(["fetch", "try the merge", "merge"], calls)

    def test_a_conflict_stops_before_the_merge(self):
        calls = []
        git, repo_info = _git(calls, mergeable=False)

        with self.assertRaises(git.PyRevitGitConflictError) as raised:
            git.git_pull(repo_info)

        self.assertEqual(["fetch", "try the merge"], calls)
        self.assertIn("Tool.extension", str(raised.exception))
        self.assertIn("origin/main", str(raised.exception))

    def test_another_error_is_reported_as_before(self):
        git, repo_info = _git([], mergeable=True, merge_error=ValueError("locked"))

        with self.assertRaises(PyRevitException) as raised:
            git.git_pull(repo_info)

        self.assertNotIsInstance(raised.exception, git.PyRevitGitConflictError)


@pytest.mark.regression
class UpdateRepoTests(unittest.TestCase):
    """Only the user can resolve a conflict, so it is not just a debug message."""

    def test_a_conflict_is_a_warning(self):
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

        logger.warning.assert_called_once()


if __name__ == "__main__":
    unittest.main()
