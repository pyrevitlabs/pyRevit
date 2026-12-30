"""Exercise extension load-state resolution without a Revit host."""

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Integration"


import importlib.util
import json
import logging
import os
import sys
import tempfile
import types
import unittest
from pathlib import Path
from unittest.mock import patch

import pytest

REPO_ROOT = str(Path(__file__).resolve().parents[4])
PYREVIT_ROOT = os.path.join(REPO_ROOT, "pyrevitlib", "pyrevit")


def _load_module(name, path):
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


class _Configuration:
    def __init__(self):
        self.sections = {}

    def HasSection(self, name):
        return name in self.sections

    def AddSection(self, name):
        self.sections.setdefault(name, {})

    def HasSectionKey(self, name, key):
        return key in self.sections[name]

    def GetRawValueOrDefault(self, name, key, default=None):
        return self.sections[name].get(key, default)

    def SetRawValue(self, name, key, value):
        self.sections[name][key] = value


def _load_extpackages():
    pyrevit = types.ModuleType("pyrevit")
    pyrevit.PyRevitException = Exception
    pyrevit.HOST_APP = types.SimpleNamespace(username="test-user")
    pyrevit.EXTENSIONS_DEFAULT_DIR = ""
    pyrevit.labs = types.ModuleType("pyrevit.labs")
    coreutils = types.ModuleType("pyrevit.coreutils")
    coreutils.git = types.SimpleNamespace()
    coreutils.fully_remove_dir = lambda path: None
    coreutils.get_exception_message = str
    logger = types.ModuleType("pyrevit.coreutils.logger")
    logger.get_logger = logging.getLogger
    compat = types.ModuleType("pyrevit.compat")
    compat.safe_strtype = str
    extensions = types.ModuleType("pyrevit.extensions")
    ui_extension = types.SimpleNamespace(ID="extension", POSTFIX=".extension")
    lib_extension = types.SimpleNamespace(ID="lib", POSTFIX=".lib")
    extensions.ExtensionTypes = types.SimpleNamespace(
        UI_EXTENSION=ui_extension,
        get_ext_types=lambda: [ui_extension, lib_extension],
    )
    extensions.JSON_FILE_FORMAT = ".json"
    extensions.EXT_MANIFEST_FILE = "extension.json"
    pyrevit.extensions = extensions
    userconfig = types.ModuleType("pyrevit.userconfig")
    userconfig.user_config = None
    modules = {
        "pyrevit": pyrevit,
        "pyrevit.compat": compat,
        "pyrevit.coreutils": coreutils,
        "pyrevit.coreutils.logger": logger,
        "pyrevit.extensions": extensions,
        "pyrevit.userconfig": userconfig,
    }
    with patch.dict(sys.modules, modules):
        configparser = _load_module(
            "_test_configparser",
            os.path.join(PYREVIT_ROOT, "coreutils", "configparser.py"),
        )
        extpackages = _load_module(
            "_test_extpackages",
            os.path.join(PYREVIT_ROOT, "extensions", "extpackages.py"),
        )
    return extpackages, configparser


@pytest.mark.regression
class RocketModeDeclarationTests(unittest.TestCase):
    """Issue #4421: only the installed extension.json declares Rocket mode."""

    @classmethod
    def setUpClass(cls):
        """Load production modules with only host dependencies replaced."""
        cls.extpackages, _ = _load_extpackages()

    def _declared(self, manifest, catalog_value="True"):
        package = self.extpackages.ExtensionPackage(
            {
                "name": "Example",
                "url": "https://example.com/example.git",
                "rocket_mode_compatible": catalog_value,
            }
        )
        with tempfile.TemporaryDirectory() as root:
            if manifest is not None:
                directory = os.path.join(root, "Example.extension")
                os.makedirs(directory)
                with open(
                    os.path.join(directory, "extension.json"), "w", encoding="utf-8-sig"
                ) as handle:
                    handle.write(manifest)
            user_config = types.SimpleNamespace(
                get_thirdparty_ext_root_dirs=lambda: [root]
            )
            with patch.object(self.extpackages, "user_config", user_config):
                return package.rocket_mode_compatible

    def test_installed_manifest_value_wins_over_catalog(self):
        """A catalog entry can not declare what the installed extension does not."""
        self.assertIs(True, self._declared('{"rocket_mode_compatible": "True"}'))
        self.assertIs(True, self._declared('{"rocket_mode_compatible": true}'))
        self.assertIs(False, self._declared('{"rocket_mode_compatible": "False"}'))
        self.assertIs(False, self._declared("{}"))
        self.assertIs(False, self._declared("not json"))

    def test_package_that_is_not_installed_has_no_value(self):
        """The catalog is not a source for an extension that is not on disk."""
        self.assertIsNone(self._declared(None))

    def test_catalog_does_not_declare_rocket_mode(self):
        """A second declaration in the catalog would drift from extension.json."""
        catalog_path = os.path.join(
            PYREVIT_ROOT, os.pardir, os.pardir, "extensions", "extensions.json"
        )
        with open(catalog_path, encoding="utf-8") as handle:
            entries = json.load(handle)["extensions"]
        self.assertEqual(
            [], [x["name"] for x in entries if "rocket_mode_compatible" in x]
        )


class ExtensionPackageLoadStateTests(unittest.TestCase):
    """Load state resolves the manifest default when no choice is stored."""

    @classmethod
    def setUpClass(cls):
        """Load production modules with only host dependencies replaced."""
        cls.extpackages, cls.configparser = _load_extpackages()

    def setUp(self):
        """Isolate settings and capture snapshots at each persistence boundary."""
        self.backend = _Configuration()
        self.sections = self.configparser.ConfigSections(
            types.SimpleNamespace(Configuration=self.backend)
        )
        self.saved = []
        user_config = types.SimpleNamespace(
            has_section=self.sections.has_section,
            get_section=self.sections.get_section,
            add_section=self.sections.add_section,
            save_changes=lambda: self.saved.append(
                json.loads(json.dumps(self.backend.sections))
            ),
            get_ext_root_dirs=lambda: [],
            get_thirdparty_ext_root_dirs=lambda: [],
        )
        self.config_patch = patch.object(self.extpackages, "user_config", user_config)
        self.config_patch.start()
        self.addCleanup(self.config_patch.stop)
        self.package = self.extpackages.ExtensionPackage(
            {"name": "Example", "url": "https://example.com/example.git"}
        )

    def _installed_with_roots(self, shipped, thirdparty_roots):
        user_config = types.SimpleNamespace(
            get_thirdparty_ext_root_dirs=lambda: thirdparty_roots,
        )
        with (
            patch.object(self.extpackages, "user_config", user_config),
            patch.object(self.extpackages, "EXTENSIONS_DEFAULT_DIR", shipped),
        ):
            return self.package.is_installed

    def test_same_named_extension_resolves_to_user_root_before_shipped(self):
        """A package without a definition path matches a user root first."""
        with tempfile.TemporaryDirectory() as tmp:
            shipped = os.path.join(tmp, "shipped")
            thirdparty = os.path.join(tmp, "thirdparty")
            for root in (shipped, thirdparty):
                os.makedirs(os.path.join(root, "Example.extension"))
            self.assertEqual(
                os.path.join(thirdparty, "Example.extension"),
                self._installed_with_roots(shipped, [thirdparty]),
            )

    def test_shipped_root_registered_as_user_root_stays_last(self):
        """The shipped root is a fallback even when the user config lists it first."""
        with tempfile.TemporaryDirectory() as tmp:
            shipped = os.path.join(tmp, "shipped")
            thirdparty = os.path.join(tmp, "thirdparty")
            for root in (shipped, thirdparty):
                os.makedirs(os.path.join(root, "Example.extension"))
            self.assertEqual(
                os.path.join(thirdparty, "Example.extension"),
                self._installed_with_roots(shipped, [shipped + os.sep, thirdparty]),
            )

    def _installed_from_definitions(self, shipped, definitions):
        self.package.def_file_path = definitions
        return self._installed_with_roots(shipped, [])

    def test_definition_files_resolve_to_user_copy_in_any_order(self):
        """A same-named user copy beats the shipped one however the definitions arrive."""
        with tempfile.TemporaryDirectory() as tmp:
            shipped = os.path.join(tmp, "shipped")
            thirdparty = os.path.join(tmp, "thirdparty")
            definitions = []
            for root in (shipped, thirdparty):
                directory = os.path.join(root, "Example.extension")
                os.makedirs(directory)
                definitions.append(os.path.join(directory, "extension.json"))
                with open(definitions[-1], "w") as handle:
                    handle.write("{}")
            for ordered in (definitions, definitions[::-1]):
                self.assertEqual(
                    os.path.join(thirdparty, "Example.extension"),
                    self._installed_from_definitions(shipped, list(ordered)),
                )

    @unittest.skipUnless(os.path.normcase("A") == "a", "case-insensitive paths only")
    def test_shipped_root_matches_regardless_of_letter_case(self):
        """A shipped root listed in other letter case is still the last fallback."""
        with tempfile.TemporaryDirectory() as tmp:
            shipped = os.path.join(tmp, "shipped")
            thirdparty = os.path.join(tmp, "thirdparty")
            for root in (shipped, thirdparty):
                os.makedirs(os.path.join(root, "Example.extension"))
            self.assertEqual(
                os.path.join(thirdparty, "Example.extension"),
                self._installed_with_roots(shipped, [shipped.upper(), thirdparty]),
            )

    @unittest.skipUnless(os.path.normcase("A") == "a", "case-insensitive paths only")
    def test_a_folder_in_other_letter_case_is_the_same_extension(self):
        """It has the same config section, so another token would replace its own."""
        with tempfile.TemporaryDirectory() as tmp:
            installed = os.path.join(tmp, "eXample.extension")
            os.makedirs(installed)

            self.assertEqual(
                installed, self._installed_with_roots(os.path.join(tmp, "none"), [tmp])
            )

    def test_shipped_extension_is_found_when_no_user_copy_exists(self):
        """A package only the shipped root has still resolves."""
        with tempfile.TemporaryDirectory() as tmp:
            shipped = os.path.join(tmp, "shipped")
            thirdparty = os.path.join(tmp, "thirdparty")
            os.makedirs(os.path.join(shipped, "Example.extension"))
            os.makedirs(thirdparty)
            self.assertEqual(
                os.path.join(shipped, "Example.extension"),
                self._installed_with_roots(shipped, [thirdparty]),
            )

    def _assert_nothing_written(self, before):
        self.assertEqual([], self.saved)
        self.assertEqual(before, self.backend.sections)

    def _credential_only_section(self):
        config = self.sections.add_section("Example.extension")
        config.credential = "sealed-test-credential"
        return json.loads(json.dumps(self.backend.sections))

    def test_absent_section_uses_manifest_default(self):
        """No section at all: the manifest default decides and nothing is created."""
        self.assertTrue(self.package.is_enabled)
        self.package.default_enabled = False
        self.assertFalse(self.package.is_enabled)

        self._assert_nothing_written({})

    def test_credential_only_section_honours_opt_out_manifest(self):
        """A section created by storing a credential is not an explicit enable."""
        before = self._credential_only_section()
        self.package.default_enabled = False

        self.assertFalse(self.package.is_enabled)
        self._assert_nothing_written(before)

    def test_credential_only_section_honours_default_manifest(self):
        """Reading the load state must not raise when the key is absent."""
        before = self._credential_only_section()

        self.assertTrue(self.package.is_enabled)
        self._assert_nothing_written(before)

    def test_explicit_disable_wins_over_manifest(self):
        """An explicit disabled=true is honoured regardless of the manifest."""
        self.sections.add_section("Example.extension").disabled = True
        before = json.loads(json.dumps(self.backend.sections))

        self.assertFalse(self.package.is_enabled)
        self._assert_nothing_written(before)

    def test_explicit_enable_wins_over_manifest(self):
        """An explicit disabled=false is honoured regardless of the manifest."""
        self.sections.add_section("Example.extension").disabled = False
        before = json.loads(json.dumps(self.backend.sections))
        self.package.default_enabled = False

        self.assertTrue(self.package.is_enabled)
        self._assert_nothing_written(before)

    def test_config_access_seeds_nothing(self):
        """The write path creates the section but persists no defaults."""
        self.package.default_enabled = False
        self.package.builtin = True

        config = self.package.config

        self.assertFalse(config.has_option("disabled"))
        self.assertFalse(config.has_option("private_repo"))
        self.assertEqual([], self.saved)

    def test_toggle_from_manifest_default_stores_explicit_choice(self):
        """Toggling an opt-out package with no stored choice enables it."""
        before = self._credential_only_section()
        self.package.default_enabled = False

        self.package.toggle_package()

        section = self.backend.sections["Example.extension"]
        self.assertEqual("false", section["disabled"])
        self.assertEqual(
            before["Example.extension"]["credential"], section["credential"]
        )
        self.assertNotIn("private_repo", section)
        self.assertTrue(self.package.is_enabled)
        self.assertEqual(1, len(self.saved))


if __name__ == "__main__":
    unittest.main()
