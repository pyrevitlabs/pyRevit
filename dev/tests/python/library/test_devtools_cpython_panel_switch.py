"""Host-free checks of the opt-in CPython pane switch (issue #4334)."""

import os
import runpy
import sys
import unittest
from types import ModuleType
from unittest import mock

import pytest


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


def _modules(panel, user_config):
    userconfig = ModuleType("pyrevit.userconfig")
    userconfig.user_config = user_config
    pyrevit = ModuleType("pyrevit")
    pyrevit.userconfig = userconfig
    return {
        "pyrevit": pyrevit,
        "pyrevit.userconfig": userconfig,
        "cpython_dockable_panel": panel,
    }


CONFIGPARSER = os.path.join(
    DEVTOOLS_DIR, "..", "..", "pyrevitlib", "pyrevit", "coreutils", "configparser.py"
)


def _real_decode_option_value():
    pyrevit = ModuleType("pyrevit")
    pyrevit.coreutils = ModuleType("pyrevit.coreutils")
    with mock.patch.dict(
        sys.modules, {"pyrevit": pyrevit, "pyrevit.coreutils": pyrevit.coreutils}
    ):
        return runpy.run_path(CONFIGPARSER)["decode_option_value"]


def _run_startup(user_config):
    panel = ModuleType("cpython_dockable_panel")
    panel.register = mock.Mock(return_value=True)
    modules = _modules(panel, user_config)
    with mock.patch.dict(sys.modules, modules):
        with mock.patch.object(sys, "path", [LIB_DIR] + sys.path):
            runpy.run_path(STARTUP)
    return panel.register


def _config(options):
    return FakeUserConfig({"devtools_examples": options})


@pytest.mark.regression
class CPythonPanelSwitchTests(unittest.TestCase):
    def test_panel_is_not_registered_without_the_section(self):
        _run_startup(FakeUserConfig({})).assert_not_called()

    def test_panel_is_not_registered_when_option_is_false(self):
        _run_startup(_config({"register_cpython_panel": False})).assert_not_called()

    def test_panel_is_registered_when_opted_in(self):
        _run_startup(
            _config({"register_cpython_panel": True})
        ).assert_called_once_with()

    def test_missing_option_in_existing_section_is_off(self):
        _run_startup(_config({})).assert_not_called()

    def test_quoted_string_value_is_off(self):
        for value in ("false", "true", "1"):
            _run_startup(_config({"register_cpython_panel": value})).assert_not_called()

    def test_missing_user_config_is_off(self):
        _run_startup(None).assert_not_called()

    def test_disabled_startup_never_imports_the_panel_module(self):
        modules = _modules(None, FakeUserConfig({}))
        del modules["cpython_dockable_panel"]
        with mock.patch.dict(sys.modules, modules):
            with mock.patch.object(sys, "path", [LIB_DIR] + sys.path):
                runpy.run_path(STARTUP)
            self.assertNotIn("cpython_dockable_panel", sys.modules)

    def test_stored_true_decodes_to_bool_and_quoted_true_does_not(self):
        decode = _real_decode_option_value()
        self.assertIs(decode("true"), True)
        self.assertIsNot(decode('"true"'), True)


if __name__ == "__main__":
    unittest.main()
