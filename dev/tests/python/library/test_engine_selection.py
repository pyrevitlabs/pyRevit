"""Host-free regression tests for #4549: engine selection from the attachment."""

import ast
from pathlib import Path
from types import SimpleNamespace
import unittest
from unittest import mock

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

REPO = Path(__file__).resolve().parents[4]
SESSIONINFO = REPO / "pyrevitlib/pyrevit/loader/sessioninfo.py"
SETTINGS = (
    REPO
    / "extensions/pyRevitCore.extension/pyRevit.tab/pyRevit.panel"
    / "Settings.smartbutton"
)

ATTACHMENT_TYPES = SimpleNamespace(
    AllUsers="AllUsers", CurrentUser="CurrentUser", PerLaunch="PerLaunch"
)
MESSAGE_KEYS = {
    "PerLaunch": "CoreSettings.ActiveEngine.PerLaunch",
    "AllUsers": "CoreSettings.ActiveEngine.AllUsers",
}


def _load(path, names, namespace):
    tree = ast.parse(path.read_text(encoding="utf-8-sig"))
    nodes = list(tree.body)
    for node in tree.body:
        if isinstance(node, ast.ClassDef):
            nodes.extend(node.body)
    functions = [
        node
        for node in nodes
        if isinstance(node, ast.FunctionDef) and node.name in names
    ]
    exec(
        compile(ast.Module(body=functions, type_ignores=[]), str(path), "exec"),
        namespace,
    )
    return namespace


def _attachment(
    clone=None, engine=None, attachment_type="CurrentUser", read_only=False
):
    return SimpleNamespace(
        Clone=clone,
        Engine=engine,
        AttachmentType=attachment_type,
        IsReadOnly=lambda: read_only,
        Manifest=SimpleNamespace(Assembly="loader.dll", FilePath="pyRevit.addin"),
    )


@pytest.mark.regression
class SessionRuntimeVarsTests(unittest.TestCase):
    """Session setup records the attachment's clone and engine."""

    def _run_setup(self, attachment):
        env = {}
        logger = mock.Mock()
        namespace = _load(
            SESSIONINFO,
            ["setup_runtime_vars"],
            {
                "_perfblock": lambda name: mock.MagicMock(),
                "versionmgr": mock.Mock(),
                "HOST_APP": SimpleNamespace(subversion="2026.1"),
                "envvars": SimpleNamespace(
                    VERSION_ENVVAR="VERSION",
                    APPVERSION_ENVVAR="APPVERSION",
                    CLONENAME_ENVVAR="CLONE",
                    IPYVERSION_ENVVAR="IPY",
                    CPYVERSION_ENVVAR="CPY",
                    set_pyrevit_env_var=env.__setitem__,
                ),
                "user_config": SimpleNamespace(
                    get_current_attachment=lambda: attachment,
                    get_active_cpython_engine=lambda: None,
                ),
                "mlogger": logger,
                "set_loaded_pyrevit_referenced_modules": lambda modules: None,
                "runtime": mock.Mock(),
            },
        )
        namespace["setup_runtime_vars"]()
        return env, logger

    def test_resolved_engine_is_recorded(self):
        """A resolved attachment records its clone name and engine version."""
        clone = SimpleNamespace(Name="dev", ClonePath="C:/dev")
        env, logger = self._run_setup(_attachment(clone, SimpleNamespace(Version=2712)))
        self.assertEqual(("dev", "2712"), (env["CLONE"], env["IPY"]))
        logger.warning.assert_not_called()

    def test_unmatched_engine_names_the_manifest(self):
        """A clone without a matching engine is unknown and warns with the manifest."""
        clone = SimpleNamespace(Name="dev", ClonePath="C:/dev")
        env, logger = self._run_setup(_attachment(clone))
        self.assertEqual(("Unknown", "0"), (env["CLONE"], env["IPY"]))
        warning = logger.warning.call_args[0]
        self.assertIn("loader.dll", warning)
        self.assertIn("pyRevit.addin", warning)

    def test_missing_attachment_is_unknown(self):
        """No attachment is unknown without a warning."""
        env, logger = self._run_setup(None)
        self.assertEqual(("Unknown", "0"), (env["CLONE"], env["IPY"]))
        logger.warning.assert_not_called()


@pytest.mark.regression
class SettingsEngineLockTests(unittest.TestCase):
    """Settings locks the engine list when saving can not change the engine."""

    def _load_settings(self, **names):
        namespace = {"PyRevit": SimpleNamespace(PyRevitAttachmentType=ATTACHMENT_TYPES)}
        namespace.update(names)
        return _load(
            SETTINGS / "settings_ui.py",
            [
                "engine_lock_message_key",
                "_setup_runtime_engines",
                "update_addinfiles",
            ],
            namespace,
        )

    def _setup_engines(self, attachment_type, read_only=False):
        namespace = self._load_settings(
            PyRevitEngineConfig=None,
            NETCORE=True,
            EXEC_PARAMS=SimpleNamespace(engine_ver="2712"),
        )
        shown = []
        note = SimpleNamespace(Text=None)
        window = SimpleNamespace(
            availableEngines=SimpleNamespace(IsEnabled=True),
            engine_lock_tb=note,
            get_locale_string=lambda key: key,
            show_element=shown.append,
        )
        clone = SimpleNamespace(GetEngines=lambda netcore: [])
        namespace["_setup_runtime_engines"](
            window,
            _attachment(clone, attachment_type=attachment_type, read_only=read_only),
        )
        return window.availableEngines.IsEnabled, note.Text, shown == [note]

    def test_launched_and_all_users_sessions_are_locked_with_a_reason(self):
        """Launched and all-users sessions disable the list and show why."""
        for attachment_type, key in MESSAGE_KEYS.items():
            self.assertEqual(
                (False, key, True),
                self._setup_engines(attachment_type),
                attachment_type,
            )

    def test_current_user_attachment_stays_editable(self):
        """A writable current-user attachment keeps the list enabled."""
        self.assertEqual((True, None, False), self._setup_engines("CurrentUser"))

    def test_read_only_manifest_stays_locked(self):
        """A read-only manifest disables the list without a note."""
        self.assertEqual(
            (False, None, False), self._setup_engines("CurrentUser", read_only=True)
        )

    def test_saving_writes_nothing_for_locked_attachments(self):
        """Saving makes no attachment call where the list shows a lock note."""
        for attachment_type in MESSAGE_KEYS:
            attachments = mock.Mock()
            user_config = SimpleNamespace(
                get_current_attachment=lambda cached, kind=attachment_type: _attachment(
                    attachment_type=kind
                )
            )
            namespace = self._load_settings(user_config=user_config)
            namespace["PyRevit"].PyRevitAttachments = attachments
            namespace["update_addinfiles"](SimpleNamespace())
            self.assertEqual([], attachments.method_calls, attachment_type)

    def test_every_dictionary_has_the_lock_messages(self):
        """Every language has both lock messages."""
        dictionaries = sorted(SETTINGS.glob("SettingsWindow.ResourceDictionary.*.xaml"))
        self.assertTrue(dictionaries)
        for dictionary in dictionaries:
            text = dictionary.read_text(encoding="utf-8-sig")
            for key in MESSAGE_KEYS.values():
                self.assertIn('x:Key="{}"'.format(key), text, dictionary.name)


if __name__ == "__main__":
    unittest.main()
