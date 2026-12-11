"""Host-free regression tests for #4359: Settings must not re-attach other clones."""

import ast
import os
from pathlib import Path
from types import SimpleNamespace
import unittest

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

SCRIPT = (
    Path(__file__).resolve().parents[4]
    / "extensions/pyRevitCore.extension/pyRevit.tab/pyRevit.panel"
    / "Settings.smartbutton/script.py"
)

NAMES = ("RevitVersionCB", "addinfile_checkbox_state", "plan_addinfile_calls")

RUNNING = "C:/clones/running"
OTHER = "C:/clones/other"


def _load():
    tree = ast.parse(SCRIPT.read_text(encoding="utf-8-sig"))
    nodes = [
        node
        for node in tree.body
        if isinstance(node, (ast.FunctionDef, ast.ClassDef)) and node.name in NAMES
    ]
    namespace = {"op": os.path}
    exec(
        compile(ast.Module(body=nodes, type_ignores=[]), str(SCRIPT), "exec"), namespace
    )
    return SimpleNamespace(
        **{name: namespace[name] for name in NAMES if name in namespace}
    )


def _load_setup_addinfiles(namespace):
    tree = ast.parse(SCRIPT.read_text(encoding="utf-8-sig"))
    window = next(
        node
        for node in tree.body
        if isinstance(node, ast.ClassDef) and node.name == "SettingsWindow"
    )
    method = next(
        node
        for node in window.body
        if isinstance(node, ast.FunctionDef) and node.name == "_setup_addinfiles"
    )
    module = ast.Module(body=[method], type_ignores=[])
    exec(compile(module, str(SCRIPT), "exec"), namespace)
    return namespace["_setup_addinfiles"]


def _box(settings, year, checked, enabled):
    return settings.RevitVersionCB(year, is_checked=checked, is_enabled=enabled)


@pytest.mark.regression
class AddinfileCheckboxStateTests(unittest.TestCase):
    """Which years the window ticks and enables."""

    def setUp(self):
        """Load the script helpers."""
        self.settings = _load()

    def test_running_clone_year_is_ticked_and_enabled(self):
        """Running clone year is ticked and enabled."""
        state = self.settings.addinfile_checkbox_state(False, RUNNING, RUNNING)
        self.assertEqual(state, (True, True))

    def test_other_clone_year_is_unticked_and_disabled(self):
        """Other clone year is unticked and disabled."""
        state = self.settings.addinfile_checkbox_state(False, OTHER, RUNNING)
        self.assertEqual(state, (False, False))

    def test_path_comparison_ignores_case_and_separators(self):
        """Path comparison ignores case and separators."""
        state = self.settings.addinfile_checkbox_state(
            False, "C:\\Clones\\Running\\", RUNNING
        )
        self.assertEqual(state, (True, True))

    def test_all_users_year_is_ticked_and_disabled(self):
        """All users year is ticked and disabled."""
        state = self.settings.addinfile_checkbox_state(True, OTHER, RUNNING)
        self.assertEqual(state, (True, False))

    def test_unresolvable_running_clone_disables_every_year(self):
        """An empty running clone path matches no attached clone."""
        state = self.settings.addinfile_checkbox_state(False, None, "")
        self.assertEqual(state, (False, False))

    def test_setup_survives_running_attachment_without_clone(self):
        """The window still opens when the running attachment has no clone."""
        settings = self.settings
        all_users = object()
        attachment = SimpleNamespace(
            Product=SimpleNamespace(ProductYear=2026),
            Clone=None,
            AttachmentType=object(),
        )
        product = SimpleNamespace(
            ProductYear=2026, Name="Revit", BuildNumber="1", BuildTarget="x64"
        )
        namespace = {
            "addinfile_checkbox_state": settings.addinfile_checkbox_state,
            "op": os.path,
            "HOST_APP": SimpleNamespace(version="2026"),
            "user_config": SimpleNamespace(
                get_current_attachment=lambda: SimpleNamespace(Clone=None)
            ),
            "TargetApps": SimpleNamespace(
                Revit=SimpleNamespace(
                    RevitProduct=SimpleNamespace(
                        ListInstalledProducts=lambda: [product]
                    )
                )
            ),
            "PyRevit": SimpleNamespace(
                PyRevitAttachments=SimpleNamespace(GetAttachments=lambda: [attachment]),
                PyRevitAttachmentType=SimpleNamespace(AllUsers=all_users),
            ),
        }
        box = settings.RevitVersionCB("2026")
        window = SimpleNamespace(
            supported_revit_versions_CB=[box],
            get_locale_string=lambda key: " <{}>".format(key),
        )
        _load_setup_addinfiles(namespace)(window)
        self.assertEqual((box.IsChecked, box.IsEnabled), (False, False))


@pytest.mark.regression
class PlanAddinfileCallsTests(unittest.TestCase):
    """Which Attach and Detach calls saving makes."""

    def setUp(self):
        """Load the script helpers."""
        self.settings = _load()

    def _plan(self, boxes):
        return self.settings.plan_addinfile_calls(2026, boxes)

    def test_save_without_changes_attaches_running_and_running_clone_years(self):
        """Save without changes attaches running and running clone years."""
        s = self.settings
        boxes = [
            _box(s, "2026", True, True),
            _box(s, "2025", False, False),
            _box(s, "2024", True, True),
            _box(s, "2023", True, False),
        ]
        self.assertEqual(
            self._plan(boxes),
            [("attach", 2026), ("attach", 2024)],
        )

    def test_other_clone_and_all_users_years_are_never_touched(self):
        """Other clone and all users years are never touched."""
        s = self.settings
        boxes = [
            _box(s, "2025", False, False),
            _box(s, "2023", True, False),
        ]
        self.assertEqual(self._plan(boxes), [("attach", 2026)])

    def test_unticked_enabled_year_is_detached(self):
        """Unticked enabled year is detached."""
        s = self.settings
        self.assertEqual(
            self._plan([_box(s, "2024", False, True)]),
            [("attach", 2026), ("detach", 2024)],
        )

    def test_ticked_year_without_attachment_is_attached(self):
        """Ticked year without attachment is attached."""
        s = self.settings
        self.assertEqual(
            self._plan([_box(s, "2022", True, True)]),
            [("attach", 2026), ("attach", 2022)],
        )


if __name__ == "__main__":
    unittest.main()
