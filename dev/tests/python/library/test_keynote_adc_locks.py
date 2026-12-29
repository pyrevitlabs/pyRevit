"""Exercise Keynote Manager's Desktop Connector lock release without Revit."""

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Integration"


import ast
import ntpath
from pathlib import Path
from types import SimpleNamespace
import unittest
from unittest.mock import Mock

import pytest


REPO_ROOT = Path(__file__).resolve().parents[4]
SCRIPT_PATH = (
    REPO_ROOT
    / "extensions/pyRevitTools.extension/pyRevit.tab"
    / "Drawing Set.panel/Keynotes.pushbutton/script.py"
)
METHODS = (
    "__init__",
    "_bind_silent",
    "_check_adc_lock",
    "_release_adc_locks",
    "_release_unused_adc_locks",
    "_resolve_adc_keynote",
)


class _KeynoteSetupError(Exception):
    """Stand in for the script's setup error."""


def _load_window_class():
    """Execute the real lock handling methods without the WPF window."""
    tree = ast.parse(SCRIPT_PATH.read_text(encoding="utf-8"))
    window = next(
        node
        for node in tree.body
        if getattr(node, "name", None) == "KeynoteManagerWindow"
    )
    window.bases = []
    window.body = [x for x in window.body if getattr(x, "name", None) in METHODS]
    tree.body = [window]
    namespace = {
        "KeynoteSetupError": _KeynoteSetupError,
        "RevitActionHandler": Mock(),
        "adc": Mock(),
        "adc_lock_message": "locked by {}".format,
        "forms": Mock(),
        "revit": Mock(),
        "logger": Mock(),
        "op": ntpath,
    }
    exec(compile(tree, str(SCRIPT_PATH), "exec"), namespace)
    return namespace


@pytest.mark.regression
class KeynoteAdcLockTests(unittest.TestCase):
    """A lock is not left behind for a file that never connected (issue #4586)."""

    def setUp(self):
        """Create a window that already holds one connected project's lock."""
        self.namespace = _load_window_class()
        self.adc = self.namespace["adc"]
        window_class = self.namespace["KeynoteManagerWindow"]
        self.window = window_class.__new__(window_class)
        self.window._files = {"open.txt": {"conn": Mock(), "ext": "cloud://open"}}
        self.window._adc_locks = {"cloud://open": "open.txt"}

    def _bind_failing_project(self):
        def resolve(_):
            self.window._adc_locks["cloud://broken"] = "broken.txt"
            return "broken.txt", "cloud://broken", "adc"

        self.window._resolve_kfile_for = resolve
        self.window._open_kfile = Mock(side_effect=_KeynoteSetupError("broken"))
        return self.window._bind_silent(SimpleNamespace(doc=None))

    def test_failed_connection_releases_only_its_own_lock(self):
        """The connected project keeps its lock."""
        self.assertFalse(self._bind_failing_project())
        self.adc.unlock_file.assert_called_once_with("cloud://broken")
        self.assertEqual({"cloud://open": "open.txt"}, self.window._adc_locks)

    def test_failed_unlock_is_retried_later(self):
        """Closing the window gets another chance at a failed release."""
        self.adc.unlock_file.side_effect = RuntimeError("offline")
        self._bind_failing_project()
        self.assertIn("cloud://broken", self.window._adc_locks)
        self.adc.unlock_file.side_effect = None
        self.window._release_adc_locks()
        self.assertEqual({}, self.window._adc_locks)

    def test_connection_opened_locally_keeps_its_cloud_lock(self):
        """A shared connection without "ext" still protects the file's lock."""
        self.window._files = {"open.txt": {"conn": Mock(), "ext": None}}
        self._bind_failing_project()
        self.adc.unlock_file.assert_called_once_with("cloud://broken")
        self.assertIn("cloud://open", self.window._adc_locks)

    def test_another_spelling_of_a_connected_file_keeps_its_lock(self):
        """Windows paths differing in case or separators are one file."""
        self.window._files = {"C:\\DC\\Open.txt": {"conn": Mock(), "ext": None}}
        self.window._adc_locks = {"cloud://open": "c:/dc/open.txt"}
        self.window._release_unused_adc_locks()
        self.adc.unlock_file.assert_not_called()

    def _fail_while_loading(self, error):
        window_class = self.namespace["KeynoteManagerWindow"]
        window_class.Title = "Keynotes"
        window_class._apply_theme_brushes = Mock()
        window_class._determine_kfile = lambda window: window._adc_locks.update(
            {"cloud://new": "new.txt"}
        )
        window_class._load_window = Mock(side_effect=error)
        with self.assertRaises(type(error)):
            window_class("window.xaml")

    def test_window_that_fails_to_load_releases_its_lock(self):
        """No window means nothing would release the lock later."""
        for error in (RuntimeError("boom"), SystemExit(1)):
            self.adc.unlock_file.reset_mock()
            self._fail_while_loading(error)
            self.adc.unlock_file.assert_called_once_with("cloud://new")

    def test_lock_taken_by_another_user_meanwhile_stops_the_open(self):
        """The status is read again after locking."""
        self.adc.is_locked.side_effect = [(False, None), (True, "colleague")]
        with self.assertRaisesRegex(_KeynoteSetupError, "colleague"):
            self.window._resolve_adc_keynote("cloud://new")

    def test_failed_sync_still_locks(self):
        """Syncing and locking fail independently."""
        self.adc.is_locked.return_value = (False, None)
        self.adc.sync_file.side_effect = RuntimeError("offline")
        self.window._resolve_adc_keynote("cloud://new")
        self.adc.lock_file.assert_called_once_with("cloud://new")


if __name__ == "__main__":
    unittest.main()
