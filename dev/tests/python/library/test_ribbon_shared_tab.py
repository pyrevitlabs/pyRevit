"""Finding pyRevit's buttons on a tab that Revit owns too (#4422).

Loads ``pyrevitlib/pyrevit/coreutils/ribbon.py`` with a stubbed host. An extension
with a ``Modify.tab`` shares Revit's Modify tab, and Revit keeps a second, hidden
tab with the same title.
"""

import importlib.util
import pathlib
import sys
import types
import unittest
from unittest import mock

import pytest

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

RIBBON = (
    pathlib.Path(__file__).resolve().parents[4]
    / "pyrevitlib"
    / "pyrevit"
    / "coreutils"
    / "ribbon.py"
)
PYREVIT_TAG = "pyrevit_tab"


class PushButton:
    """Stands in for ``Autodesk.Revit.UI.PushButton``."""

    def __init__(self, name):
        self.Name = self.ItemText = name


def _panel(name, *buttons):
    return types.SimpleNamespace(
        Name=name, GetItems=lambda: [PushButton(button) for button in buttons]
    )


def _tab(tab_id, title, tag=None):
    return types.SimpleNamespace(
        Id=tab_id, Title=title, Tag=tag, IsVisible=True, Panels=[]
    )


def _load_ribbon(tabs, panels):
    """Load the module for a ribbon with ``tabs``.

    Args:
        tabs (list): tabs of the ribbon, in order
        panels (dict): panels of the tabs that Revit's API accepts, by tab id
    """
    ui = mock.MagicMock(PushButton=PushButton)
    for name in ("PulldownButton", "ComboBox", "RibbonItemData"):
        setattr(ui, name, type(name, (), {}))
    ad_windows = mock.MagicMock()
    ad_windows.ComponentManager.Ribbon.Tabs = tabs
    host_app = mock.MagicMock()
    host_app.uiapp.GetRibbonPanels = lambda name: panels[name]
    stubs = {
        "pyrevit": mock.MagicMock(HOST_APP=host_app, PyRevitException=Exception),
        "pyrevit.compat": mock.MagicMock(safe_strtype=str),
        "pyrevit.api": mock.MagicMock(UI=ui, AdWindows=ad_windows),
    }
    for name in (
        "pyrevit.coreutils",
        "pyrevit.coreutils.logger",
        "pyrevit.framework",
        "pyrevit.runtime",
        "pyrevit.revit",
    ):
        stubs[name] = mock.MagicMock()
    spec = importlib.util.spec_from_file_location("ribbon_under_test", RIBBON)
    module = importlib.util.module_from_spec(spec)
    with mock.patch.dict(sys.modules, stubs):
        spec.loader.exec_module(module)
    return module


class SharedTabTests(unittest.TestCase):
    def find(self, tabs, panels, button):
        found = [
            tab.find_child(button)
            for tab in _load_ribbon(tabs, panels).get_current_ui().get_pyrevit_tabs()
        ]
        return [child.name for child in found if child]

    @pytest.mark.regression
    def test_a_hidden_revit_tab_with_the_same_title_does_not_replace_it(self):
        tabs = [_tab("Modify", "Modify", PYREVIT_TAG), _tab("Second_Modify", "Modify")]

        self.assertEqual(
            self.find(tabs, {"Modify": [_panel("Tools", "Align")]}, "Align"),
            ["Align"],
        )

    def test_the_order_of_the_tabs_does_not_matter(self):
        tabs = [_tab("Second_Modify", "Modify"), _tab("Modify", "Modify", PYREVIT_TAG)]

        self.assertEqual(
            self.find(tabs, {"Modify": [_panel("Tools", "Align")]}, "Align"),
            ["Align"],
        )

    def test_a_tab_that_the_api_refuses_is_a_native_tab(self):
        tabs = [_tab("Modify", "Modify", PYREVIT_TAG), _tab("Second_Modify", "Modify")]
        ribbon_ui = _load_ribbon(tabs, {}).get_current_ui()

        self.assertEqual(ribbon_ui.get_pyrevit_tabs(), [])
        self.assertEqual([tab.name for tab in ribbon_ui], ["Modify"])


if __name__ == "__main__":
    unittest.main()
