"""Exercise Desktop Connector API loading and workspace lookup without Revit."""

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Integration"


import os
from pathlib import Path
import sys
import tempfile
from types import ModuleType, SimpleNamespace
import unittest
from unittest.mock import MagicMock, patch

import pytest


REPO_ROOT = Path(__file__).resolve().parents[4]
ADC_PATH = REPO_ROOT / "pyrevitlib/pyrevit/interop/adc.py"


class _Registry:
    """Stand in for winreg, keyed by hive."""

    HKEY_CURRENT_USER = "HKCU"
    HKEY_LOCAL_MACHINE = "HKLM"

    def __init__(self, values):
        self.values = values

    def OpenKey(self, hive, path):
        if hive not in self.values:
            raise OSError(path)
        return hive

    def QueryValueEx(self, key, name):
        return self.values[key], 1

    def CloseKey(self, key):
        pass


def _lock_reply(result):
    return SimpleNamespace(Result=result, Message="")


def _module(name, **attributes):
    module = ModuleType(name)
    module.__dict__.update(attributes)
    return module


def _load_adc(newer_host=False, installed=True, public=True, registry=None):
    """Execute adc.py against stubbed pyRevit, .NET and Autodesk modules."""
    service = MagicMock()
    legacy = _module("Autodesk.DesktopConnector.API", DesktopConnectorService=service)
    public_api = _module("Autodesk.DesktopConnector.API.Public")
    if public:
        public_api.DesktopConnectorApiClient = MagicMock()
    legacy.Public = public_api
    host = SimpleNamespace(is_newer_than=lambda _: newer_host, proc_path="")
    stubs = {
        "pyrevit": _module("pyrevit", PyRevitException=Exception, HOST_APP=host),
        "pyrevit.compat": _module("pyrevit.compat", winreg=_Registry(registry or {})),
        "pyrevit.coreutils": _module("pyrevit.coreutils"),
        "pyrevit.coreutils.logger": _module(
            "pyrevit.coreutils.logger", get_logger=lambda _: MagicMock()
        ),
        "pyrevit.framework": _module(
            "pyrevit.framework",
            Process=MagicMock(),
            System=MagicMock(),
            add_reference_to_file=MagicMock(),
        ),
        "System": _module("System"),
        "System.Reflection": _module("System.Reflection", Assembly=MagicMock()),
        "Autodesk": _module(
            "Autodesk",
            DesktopConnector=SimpleNamespace(API=legacy),
        ),
        "Autodesk.DesktopConnector": _module("Autodesk.DesktopConnector", API=legacy),
        "Autodesk.DesktopConnector.API": legacy,
        "Autodesk.DesktopConnector.API.Public": public_api,
    }
    namespace = {"__name__": "adc_under_test"}
    code = compile(ADC_PATH.read_text(encoding="utf-8"), str(ADC_PATH), "exec")
    with (
        patch.dict(sys.modules, stubs),
        patch("os.path.exists", return_value=installed),
    ):
        exec(code, namespace)
    return namespace, service


@pytest.mark.regression
class AdcApiLoadingTests(unittest.TestCase):
    """Importing the module must load an API (issue #4586)."""

    def test_revit_2024_loads_the_legacy_api(self):
        """.NET Framework hosts use the legacy API."""
        adc, _ = _load_adc(newer_host=False)
        self.assertEqual("legacy", adc["_api_mode"])
        self.assertIsNotNone(adc["API"])

    def test_newer_revit_prefers_public_and_never_touches_legacy(self):
        """The legacy service is never instantiated."""
        adc, service = _load_adc(newer_host=True)
        self.assertEqual("public", adc["_api_mode"])
        self.assertIsNone(adc["API"])
        service.assert_not_called()

    def test_newer_revit_without_public_api_uses_legacy(self):
        """Older Desktop Connector installs still work."""
        adc, _ = _load_adc(newer_host=True, public=False)
        self.assertEqual("legacy", adc["_api_mode"])

    def test_missing_desktop_connector_does_not_break_the_import(self):
        """No installation means no API."""
        adc, _ = _load_adc(installed=False)
        self.assertIsNone(adc["_api_mode"])


@pytest.mark.regression
class AdcCustomWorkspaceTests(unittest.TestCase):
    """The filesystem fallback must honour a moved workspace (issue #3576)."""

    def setUp(self):
        """Isolate each test from the real user profile."""
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        environment = patch.dict(os.environ, {"USERPROFILE": ""})
        environment.start()
        self.addCleanup(environment.stop)

    def _keynote_file(self, *parts):
        path = Path(self.temp.name, *parts, "Org", "Project", "keynotes.txt")
        path.parent.mkdir(parents=True)
        path.write_text("", encoding="utf-8")
        return str(path)

    def _resolve(self, registry):
        adc, _ = _load_adc(installed=False, registry=registry)
        return adc["get_local_path"]("Autodesk Docs://Org/Project/keynotes.txt")

    def test_resolves_below_the_configured_accdocs_folder(self):
        """Mirror the default layout."""
        expected = self._keynote_file("ACCDocs")
        self.assertEqual(expected, self._resolve({"HKCU": self.temp.name}))

    def test_resolves_directly_below_the_configured_folder(self):
        """Accept projects without a connector folder."""
        expected = self._keynote_file()
        self.assertEqual(expected, self._resolve({"HKLM": self.temp.name}))

    def test_user_setting_wins_over_machine_setting(self):
        """HKCU takes precedence over HKLM."""
        expected = self._keynote_file("user")
        self._keynote_file("machine")
        registry = {
            "HKCU": str(Path(self.temp.name, "user")),
            "HKLM": str(Path(self.temp.name, "machine")),
        }
        self.assertEqual(expected, self._resolve(registry))

    def test_non_string_setting_is_ignored(self):
        """A malformed user value must not hide the machine setting."""
        expected = self._keynote_file()
        self.assertEqual(expected, self._resolve({"HKCU": 1, "HKLM": self.temp.name}))

    def test_legacy_drive_prefix_is_stripped_whatever_its_case(self):
        """The drive name matches case-insensitively, so strip by length."""
        adc, _ = _load_adc(installed=False)
        drive = SimpleNamespace(Name="Autodesk Docs", WorkspaceLocation=self.temp.name)
        self.assertEqual(
            os.path.normpath(os.path.join(self.temp.name, "Org/keynotes.txt")),
            adc["_drive_path_to_local_path"](drive, "autodesk docs://Org/keynotes.txt"),
        )

    def test_variables_in_the_setting_are_expanded(self):
        """Autodesk's admin guide recommends %userprofile% in the value."""
        expected = self._keynote_file()
        with patch.dict(os.environ, {"ADC_TEST_ROOT": self.temp.name}):
            self.assertEqual(expected, self._resolve({"HKCU": "%ADC_TEST_ROOT%"}))

    def _load_with_legacy_drive(self, workspace):
        adc, service = _load_adc(registry={"HKCU": self.temp.name})
        drive = SimpleNamespace(Name="Autodesk Docs", WorkspaceLocation=workspace)
        service.return_value.GetDrives.return_value = [drive]
        return adc, service.return_value

    def _resolve_with_legacy_drive(self, workspace):
        adc, _ = self._load_with_legacy_drive(workspace)
        return adc["get_local_path"]("Autodesk Docs://Org/Project/keynotes.txt")

    def test_api_path_that_exists_wins_over_the_folder_search(self):
        """The API names the file it manages."""
        self._keynote_file()
        expected = self._keynote_file("api")
        workspace = str(Path(self.temp.name, "api"))
        self.assertEqual(expected, self._resolve_with_legacy_drive(workspace))

    def test_missing_api_path_falls_back_to_the_folder_search(self):
        """A path without a file must not hide the file on disk."""
        expected = self._keynote_file()
        workspace = str(Path(self.temp.name, "gone"))
        self.assertEqual(expected, self._resolve_with_legacy_drive(workspace))

    def test_missing_api_path_without_a_local_copy_finds_nothing(self):
        """Callers never get a path to a file that is not there."""
        workspace = str(Path(self.temp.name, "gone"))
        self.assertIsNone(self._resolve_with_legacy_drive(workspace))

    def test_lock_targets_the_file_the_folder_search_found(self):
        """The file that is opened is the file that gets locked."""
        expected = self._keynote_file()
        workspace = str(Path(self.temp.name, "gone"))
        adc, service = self._load_with_legacy_drive(workspace)
        service.LockFile.return_value = _lock_reply("Success")
        adc["lock_file"]("Autodesk Docs://Org/Project/keynotes.txt")
        service.GetItemsByWorkspacePaths.assert_called_once_with([expected])
        service.LockFile.assert_called_once()

    def test_refused_lock_and_unlock_raise(self):
        """Desktop Connector reports a refusal in its reply, not by raising."""
        self._keynote_file()
        adc, service = self._load_with_legacy_drive(self.temp.name)
        path = "Autodesk Docs://Org/Project/keynotes.txt"
        for result in (
            "FileLockedByAnotherUser",
            "LockRequired",
            "Failure",
            "BlockedByPendingAction",
        ):
            service.LockFile.return_value = _lock_reply(result)
            service.UnlockFile.return_value = _lock_reply(result)
            for operation in ("lock_file", "unlock_file"):
                with self.assertRaises(adc["AdcLockRefusedError"]) as caught:
                    adc[operation](path)
                self.assertEqual(result, caught.exception.result)

    def test_accepted_lock_and_unlock_do_not_raise(self):
        """A drive without locking support has nothing to refuse."""
        self._keynote_file()
        adc, service = self._load_with_legacy_drive(self.temp.name)
        path = "Autodesk Docs://Org/Project/keynotes.txt"
        for result in ("Success", "LockNotSupported"):
            service.LockFile.return_value = _lock_reply(result)
            service.UnlockFile.return_value = _lock_reply(result)
            adc["lock_file"](path)
            adc["unlock_file"](path)

    def test_without_a_setting_nothing_is_found(self):
        """An unregistered folder is not searched."""
        self._keynote_file()
        self.assertIsNone(self._resolve({}))


if __name__ == "__main__":
    unittest.main()
