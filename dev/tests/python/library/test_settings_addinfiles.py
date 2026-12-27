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
    / "Settings.smartbutton/settings_ui.py"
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

    def _run_setup(self, installed, attachments, running_clone):
        settings = self.settings
        all_users = object()
        per_user = object()
        products = [
            SimpleNamespace(
                ProductYear=year, Name="Revit", BuildNumber="1", BuildTarget="x64"
            )
            for year in installed
        ]
        attached = [
            SimpleNamespace(
                Product=SimpleNamespace(ProductYear=year),
                Clone=clone,
                AttachmentType=all_users if is_all_users else per_user,
            )
            for year, clone, is_all_users in attachments
        ]
        namespace = {
            "addinfile_checkbox_state": settings.addinfile_checkbox_state,
            "op": os.path,
            "HOST_APP": SimpleNamespace(version="2026"),
            "user_config": SimpleNamespace(
                get_current_attachment=lambda: SimpleNamespace(Clone=running_clone)
            ),
            "TargetApps": SimpleNamespace(
                Revit=SimpleNamespace(
                    RevitProduct=SimpleNamespace(ListInstalledProducts=lambda: products)
                )
            ),
            "PyRevit": SimpleNamespace(
                PyRevitAttachments=SimpleNamespace(GetAttachments=lambda: attached),
                PyRevitAttachmentType=SimpleNamespace(AllUsers=all_users),
            ),
        }
        boxes = [
            settings.RevitVersionCB(year)
            for year in ("2027", "2026", "2025", "2024", "2023")
        ]
        window = SimpleNamespace(
            supported_revit_versions_CB=boxes,
            get_locale_string=lambda key: " <{}>".format(key),
        )
        _load_setup_addinfiles(namespace)(window)
        return {box.Version: box for box in boxes}

    def test_setup_survives_running_attachment_without_clone(self):
        """The window still opens when the running attachment has no clone."""
        boxes = self._run_setup([2026], [(2026, None, False)], None)
        box = boxes["2026"]
        self.assertEqual((box.IsChecked, box.IsEnabled), (False, False))

    def test_setup_decides_each_year_from_its_attachment(self):
        """Each year is ticked and enabled by what it is attached to."""
        running = SimpleNamespace(ClonePath=RUNNING, Name="running")
        other = SimpleNamespace(ClonePath=OTHER, Name="localfork")
        boxes = self._run_setup(
            [2026, 2025, 2024, 2023],
            [
                (2026, running, False),
                (2025, other, False),
                (2024, other, True),
            ],
            running,
        )
        states = {year: (box.IsChecked, box.IsEnabled) for year, box in boxes.items()}
        self.assertEqual(
            states,
            {
                "2027": (False, False),
                "2026": (True, True),
                "2025": (False, False),
                "2024": (True, False),
                "2023": (False, True),
            },
        )
        self.assertTrue(boxes["2025"].Content.endswith(" <localfork>"))
        self.assertIn("RevitAttachment.Current", boxes["2026"].Content)
        self.assertIn("RevitAttachment.AllUsers", boxes["2024"].Content)
        self.assertIn("RevitAttachment.NotAttached", boxes["2023"].Content)
        self.assertIn("RevitAttachment.NotInstalled", boxes["2027"].Content)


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
