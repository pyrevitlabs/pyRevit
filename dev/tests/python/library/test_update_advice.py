"""The Update button says which repositories only the user can fix.

Regression for #4646: the updater logged this as a warning, but its logger opens
no output window, so nobody who pressed the button saw it.
"""

import ast
from pathlib import Path
import runpy
import sys
import types
import unittest
from unittest import mock

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

REPO_ROOT = Path(__file__).resolve().parents[4]
UPDATER = REPO_ROOT / "pyrevitlib/pyrevit/versionmgr/updater.py"
BUTTON = (
    REPO_ROOT / "extensions/pyRevitCore.extension/pyRevit.tab/pyRevit.panel"
    "/Update.smartbutton/script.py"
)


class GitError(Exception):
    """Stand-in for the git errors, which have the message alone in ``msg``."""

    @property
    def msg(self):
        """The message alone."""
        return self.args[0]


class ConflictError(GitError):
    """Stand-in for a conflict."""


class ShallowCloneError(GitError):
    """Stand-in for a shallow clone."""


class AuthenticationError(GitError):
    """Stand-in for a login that the server refused."""


class CredentialUnavailable(Exception):
    """Stand-in for a stored token that can't be read."""


def _repo(name):
    return types.SimpleNamespace(name=name, directory=name, last_commit_hash="0" * 40)


class UpdateAdviceTests(unittest.TestCase):
    """The updater collects the advice, and the button shows it."""

    def update(self, outcomes, pyrevit_outcome=None, **arguments):
        """Run the updater with these results of the single updates."""
        results = dict(outcomes, pyRevit=pyrevit_outcome)

        def update_repo(repo_info):
            if results[repo_info.name]:
                raise results[repo_info.name]
            return repo_info

        tree = ast.parse(UPDATER.read_text(encoding="utf-8"))
        names = ("update_pyrevit", "_add_advice")
        tree.body = [node for node in tree.body if getattr(node, "name", "") in names]
        self.sessionmgr = mock.MagicMock()
        namespace = {
            "_check_connection": lambda: True,
            "has_core_updates": lambda: False,
            "get_thirdparty_ext_repos": lambda: [_repo(name) for name in outcomes],
            "update_repo": update_repo,
            "logger": mock.MagicMock(),
            "upgrade": mock.MagicMock(),
            "versionmgr": types.SimpleNamespace(
                get_pyrevit_repo=lambda: _repo("pyRevit")
            ),
            "credentials": types.SimpleNamespace(
                PyRevitCredentialUnavailable=CredentialUnavailable
            ),
            "libgit": types.SimpleNamespace(
                PyRevitGitAuthenticationError=AuthenticationError,
                PyRevitGitConflictError=ConflictError,
                PyRevitGitShallowCloneError=ShallowCloneError,
            ),
        }
        exec(compile(tree, str(UPDATER), "exec"), namespace)
        modules = {
            "pyrevit": types.ModuleType("pyrevit"),
            "pyrevit.loader": types.SimpleNamespace(sessionmgr=self.sessionmgr),
        }
        with mock.patch.dict(sys.modules, modules):
            return namespace["update_pyrevit"](**arguments)

    def press_button(self, advice):
        """Run the script of the button with an updater that has this advice."""
        calls = mock.MagicMock()
        calls.updater.update_pyrevit.side_effect = lambda found: found.extend(advice)
        pyrevit = types.ModuleType("pyrevit")
        pyrevit.forms = calls.forms
        pyrevit.script = mock.MagicMock()
        modules = {
            "pyrevit": pyrevit,
            "pyrevit.coreutils": mock.MagicMock(),
            "pyrevit.versionmgr": types.SimpleNamespace(updater=calls.updater),
            "pyrevit.userconfig": mock.MagicMock(),
        }
        with mock.patch.dict(sys.modules, modules):
            runpy.run_path(str(BUTTON), run_name="__main__")
        return calls

    @pytest.mark.regression
    def test_the_updater_hands_over_what_only_the_user_can_do(self):
        """Other failures, such as no network, are not for the user to fix."""
        advice = []

        self.update(
            {
                "Shallow": ShallowCloneError("Shallow is a shallow clone"),
                "Unreachable": GitError("no network"),
                "Updated": None,
                "Private": CredentialUnavailable("the token can't be read"),
            },
            pyrevit_outcome=ConflictError("pyRevit conflicts"),
            advice=advice,
        )

        self.assertEqual(
            [
                "Shallow is a shallow clone",
                "Private: the token can't be read",
                "pyRevit conflicts",
            ],
            advice,
        )

    @pytest.mark.regression
    def test_a_refused_login_says_where_to_enter_a_new_token(self):
        """An expired token stays refused until the user replaces it.

        Found in the review of #4648.
        """
        advice = []

        self.update({"Private": AuthenticationError("status 401")}, advice=advice)

        self.assertEqual(
            [
                "Private: the login failed (status 401). If it needs an access "
                "token, enter a new one in the extension manager."
            ],
            advice,
        )

    def test_the_update_at_startup_works_without_a_list(self):
        """It only needs to know whether pyRevit was reloaded."""
        shallow = ShallowCloneError("Shallow is a shallow clone")

        self.assertTrue(self.update({"Shallow": shallow, "Updated": None}))
        self.sessionmgr.reload_pyrevit.assert_called_once_with()

        self.assertFalse(self.update({"Shallow": shallow}, pyrevit_outcome=shallow))
        self.sessionmgr.reload_pyrevit.assert_not_called()

    @pytest.mark.regression
    def test_the_button_shows_one_message_after_the_update(self):
        """The reload is over by then, so it can't close the message."""
        calls = self.press_button(["first", "second"])

        self.assertEqual(
            ["updater.update_pyrevit", "forms.alert"],
            [call[0] for call in calls.mock_calls],
        )
        self.assertEqual(
            "first\n\nsecond", calls.forms.alert.call_args.kwargs["sub_msg"]
        )

    def test_the_button_shows_nothing_when_all_is_well(self):
        """An update that worked needs no message."""
        self.press_button([]).forms.alert.assert_not_called()


if __name__ == "__main__":
    unittest.main()
