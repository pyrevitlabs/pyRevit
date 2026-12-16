"""Host-free checks that DevTools registers its CPython pane only on opt-in."""

import os
import runpy
import sys
import unittest
from types import ModuleType
from unittest import mock


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

DEVTOOLS_DIR = os.path.join(
    os.path.dirname(__file__),
    "..",
    "..",
    "..",
    "..",
    "extensions",
    "pyRevitDevTools.extension",
)
LIB_DIR = os.path.join(DEVTOOLS_DIR, "lib")
STARTUP = os.path.join(DEVTOOLS_DIR, "startup.cpython.py")


class FakeSection(object):
    def __init__(self, options):
        self._options = options

    def get_option(self, name, default_value=None):
        return self._options.get(name, default_value)


class FakeUserConfig(object):
    def __init__(self, sections):
        self._sections = sections

    def has_section(self, name):
        return name in self._sections

    def get_section(self, name):
        return FakeSection(self._sections[name])


def _modules(sections, panel):
    userconfig = ModuleType("pyrevit.userconfig")
    userconfig.user_config = FakeUserConfig(sections)
    pyrevit = ModuleType("pyrevit")
    pyrevit.userconfig = userconfig
    return {
        "pyrevit": pyrevit,
        "pyrevit.userconfig": userconfig,
        "cpython_dockable_panel": panel,
    }


class CPythonPanelSwitchTests(unittest.TestCase):
    def _run_startup(self, sections):
        panel = ModuleType("cpython_dockable_panel")
        panel.register = mock.Mock(return_value=True)
        with mock.patch.dict(sys.modules, _modules(sections, panel)):
            with mock.patch.object(sys, "path", [LIB_DIR] + sys.path):
                runpy.run_path(STARTUP)
        return panel.register

    def test_panel_is_not_registered_by_default(self):
        self._run_startup({}).assert_not_called()

    def test_panel_is_not_registered_when_option_is_false(self):
        sections = {"devtools_examples": {"register_cpython_panel": False}}
        self._run_startup(sections).assert_not_called()

    def test_panel_is_registered_when_opted_in(self):
        sections = {"devtools_examples": {"register_cpython_panel": True}}
        self._run_startup(sections).assert_called_once_with()

    def test_disabled_startup_never_imports_the_panel_module(self):
        modules = _modules({}, None)
        del modules["cpython_dockable_panel"]
        with mock.patch.dict(sys.modules, modules):
            with mock.patch.object(sys, "path", [LIB_DIR] + sys.path):
                runpy.run_path(STARTUP)
            self.assertNotIn("cpython_dockable_panel", sys.modules)


if __name__ == "__main__":
    unittest.main()
