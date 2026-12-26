"""Portable tests for forms helpers whose engine contracts need no Revit host."""

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

import ast
import datetime
import importlib.util
import sys
from pathlib import Path
from types import ModuleType, SimpleNamespace
import unittest
from unittest import mock

import pytest


FORMS = Path(__file__).resolve().parents[4] / "pyrevitlib" / "pyrevit" / "forms"


def _load_shared():
    spec = importlib.util.spec_from_file_location(
        "forms_backend_shared", FORMS / "backends" / "_shared.py"
    )
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def _load(module, names, scope, class_name=None):
    tree = ast.parse((FORMS / module).read_text(encoding="utf-8"))
    body = tree.body
    if class_name:
        body = next(node for node in body if getattr(node, "name", None) == class_name)
        body = body.body
    tree.body = [node for node in body if getattr(node, "name", None) in names]
    exec(compile(tree, module, "exec"), scope)
    return scope


class _Dictionary(dict):
    def ContainsKey(self, key):
        return key in self


class PendingDockableShowTests(unittest.TestCase):
    """A pending show left by a dead handler must not block later shows."""

    def setUp(self):
        """Load the pending-show helpers with a deterministic token source."""
        guids = iter(["first", "second", "third"])
        self.scope = _load(
            "_pane_show.py",
            {
                "_pending_entry",
                "_pending_entry_token",
                "_pending_entry_is_stale",
                "_claim_pending_show",
            },
            {
                "_PENDING_SHOW_STALE_SECONDS": 10,
                "framework": SimpleNamespace(
                    System=SimpleNamespace(
                        Guid=SimpleNamespace(
                            NewGuid=lambda: SimpleNamespace(
                                ToString=lambda: next(guids)
                            )
                        )
                    )
                ),
            },
        )
        self.claim = self.scope["_claim_pending_show"]

    def test_live_show_is_not_duplicated(self):
        """A show with a recent heartbeat keeps its token."""
        pending = _Dictionary()
        self.assertEqual("first", self.claim(pending, "pane", 100.0))
        self.assertIsNone(self.claim(pending, "pane", 105.0))
        self.assertEqual("first", self.scope["_pending_entry_token"](pending["pane"]))

    def test_show_without_recent_heartbeat_is_replaced(self):
        """A show whose handler stopped beating is taken over."""
        pending = _Dictionary()
        self.claim(pending, "pane", 100.0)
        self.assertEqual("second", self.claim(pending, "pane", 111.0))
        self.assertEqual("second", self.scope["_pending_entry_token"](pending["pane"]))

    def test_legacy_and_future_entries_are_replaced(self):
        """Entries without a valid recent heartbeat never block a show."""
        pending = _Dictionary(pane="token-without-heartbeat", other="x|200.0")
        self.assertEqual("first", self.claim(pending, "pane", 100.0))
        self.assertEqual("second", self.claim(pending, "other", 100.0))


class BalloonTimestampTests(unittest.TestCase):
    """InfoCenter receives a managed DateTime from both engines."""

    def test_python_datetime_is_converted(self):
        """Python datetimes become DateTime; managed values pass through."""
        scope = _load(
            "notify.py",
            {"_to_clr_datetime"},
            {"datetime": datetime, "System": SimpleNamespace(DateTime=lambda *a: a)},
        )
        convert = scope["_to_clr_datetime"]
        value = datetime.datetime(2019, 1, 2, 3, 4, 5, 678999)
        self.assertEqual((2019, 1, 2, 3, 4, 5, 678), convert(value))
        managed = object()
        self.assertIs(managed, convert(managed))


class PickFileTests(unittest.TestCase):
    """Multi-file picks return the dialog's String[], as on develop's IronPython."""

    def _pick(self, **kwargs):
        file_names = ("C:/a.csv", "C:/b.csv")
        dialog = SimpleNamespace(ShowDialog=lambda: "ok", FileNames=file_names)
        scope = _load(
            "native.py",
            {"pick_file"},
            {
                "Forms": SimpleNamespace(
                    OpenFileDialog=lambda: dialog,
                    DialogResult=SimpleNamespace(OK="ok"),
                ),
                "coreutils": SimpleNamespace(dletter_to_unc=lambda path: "unc:" + path),
                "utils": SimpleNamespace(refuse_in_agent_run=lambda action: None),
            },
        )
        return file_names, scope["pick_file"](multi_file=True, **kwargs)

    def test_multi_file_returns_the_managed_array(self):
        """The managed String[] is returned as is, so ``.Length`` keeps working."""
        file_names, picked = self._pick()
        self.assertIs(file_names, picked)

    def test_multi_file_unc_paths_return_a_list(self):
        """UNC conversion builds a Python list, as it always has."""
        file_names, picked = self._pick(unc_paths=True)
        self.assertEqual(["unc:" + path for path in file_names], picked)


class _Proxy(object):
    def __init__(self, item):
        self.item = item


class _Selector(object):
    def __init__(self, items_source):
        self.ItemsSource = items_source


class ResetCallbackTests(unittest.TestCase):
    """Reset callbacks see the listed items and their changes reach the list."""

    @staticmethod
    def _backend(engine):
        shared = _load_shared()
        scope = _load(
            "backends/{}.py".format(engine),
            {"items_of", "rebind_if_changed"},
            {
                "same_items": shared.same_items,
                "unwrap_item": lambda value: value.item,
                "list_source": lambda values: [_Proxy(v) for v in values],
            },
        )
        return SimpleNamespace(**scope)

    def _reset(self, engine, items_source, reset_func):
        scope = _load(
            "listdialog.py",
            {"button_reset"},
            {"_backend": self._backend(engine)},
            class_name="SelectFromList",
        )
        dialog = SimpleNamespace(list_lb=_Selector(items_source), reset_func=reset_func)
        scope["button_reset"](dialog, None, None)
        return dialog

    def test_ironpython_items_receive_the_live_collection(self):
        """IronPython callbacks mutate the bound ItemsSource itself."""
        live = ["a", "b"]
        observed = []

        def reset(values):
            observed.append(values)
            values.remove("b")

        dialog = self._reset("_ipy", live, reset)
        self.assertIs(live, observed[0])
        self.assertIs(live, dialog.list_lb.ItemsSource)
        self.assertEqual(["a"], live)

    def test_proxied_items_are_unwrapped_and_rebound_after_changes(self):
        """CPython callbacks get Python items; list edits are rebound."""
        first, second = object(), object()
        observed = []

        def reset(values):
            observed.append(list(values))
            values.remove(second)

        dialog = self._reset("_cpy", [_Proxy(first), _Proxy(second)], reset)
        self.assertEqual([[first, second]], observed)
        self.assertEqual([first], [p.item for p in dialog.list_lb.ItemsSource])

    def test_proxied_items_keep_their_binding_when_unchanged(self):
        """Unchanged CPython lists keep the existing bound collection."""
        proxies = [_Proxy(object())]
        dialog = self._reset("_cpy", proxies, lambda values: None)
        self.assertIs(proxies, dialog.list_lb.ItemsSource)


class CommandSwitchTitleTests(unittest.TestCase):
    """CommandSwitchWindow keeps a caller's title and defaults otherwise."""

    def _title(self, title, command_title=None):
        class InputWindow(object):
            def __init__(self, context, title, width, height, **kwargs):
                self.Title = title
                self._context = context
                self._setup(**kwargs)

            def __getattr__(self, name):
                control = mock.MagicMock()
                setattr(self, name, control)
                return control

        window_class = _load(
            "commanddialog.py",
            {"CommandSwitchWindow"},
            {
                "TemplateUserInputWindow": InputWindow,
                "EXEC_PARAMS": SimpleNamespace(command_title=command_title),
                "DEFAULT_CMDSWITCHWND_WIDTH": 1,
                "DEFAULT_INPUTWINDOW_HEIGHT": 1,
                "DEFAULT_RECOGNIZE_ACCESS_KEY": True,
                "applocales": mock.MagicMock(),
                "framework": mock.MagicMock(),
                "_backend": mock.MagicMock(),
            },
        )["CommandSwitchWindow"]
        window_class._setup_response = window_class._filter_options = mock.Mock()
        return window_class(["a"], title, 1, 1, message="m").Title

    def test_given_title_is_kept(self):
        """A ``title=`` passed to ``show`` is the window title."""
        self.assertEqual("CAD Audit", self._title("CAD Audit"))

    @pytest.mark.regression
    def test_missing_title_defaults_to_the_command_title(self):
        """Without a title the window shows the button title (issue #4381)."""
        self.assertEqual("Raum prüfen", self._title(None, "Raum prüfen"))
        self.assertEqual("Raum prüfen", self._title("", "Raum prüfen"))

    def test_missing_title_outside_a_command_is_left_to_the_locale_string(self):
        """The base window then looks up the localized default title."""
        self.assertIsNone(self._title(None))


class SharedBackendTests(unittest.TestCase):
    """Engine-neutral helpers behave the same for both backends."""

    def setUp(self):
        """Load the shared helpers without WPF."""
        self.shared = _load_shared()

    def test_same_items_compares_identity_and_order(self):
        """Equal but distinct objects, or a reordering, count as a change."""
        first, second = [1000], [1000]
        self.assertTrue(self.shared.same_items([first, second], (first, second)))
        self.assertFalse(self.shared.same_items([first, second], [second, first]))
        self.assertFalse(self.shared.same_items([first], [[1000]]))
        self.assertFalse(self.shared.same_items([first], [first, second]))

    def test_disposing_disposes_only_on_failure(self):
        """A failed construction disposes the form and re-raises the error."""
        disposed = []
        target = object()
        with self.shared.Disposing(target, disposed.append) as entered:
            self.assertIs(target, entered)
        self.assertEqual([], disposed)
        with self.assertRaises(ValueError):
            with self.shared.Disposing(target, disposed.append):
                raise ValueError("setup failed")
        self.assertEqual([target], disposed)

    def test_disposing_ignores_system_exit(self):
        """Only errors dispose; exiting the script leaves the form alone."""
        disposed = []
        with self.assertRaises(SystemExit):
            with self.shared.Disposing(object(), disposed.append):
                raise SystemExit()
        self.assertEqual([], disposed)

    def test_pane_options_copy_only_set_values(self):
        """Unset pane options keep Revit's defaults on the target."""
        panel = SimpleNamespace(
            initial_state="state", editor_interaction=None, contextual_help="help"
        )
        target = SimpleNamespace(EditorInteraction="default")
        self.shared.apply_pane_options(panel, target)
        self.assertEqual("state", target.InitialState)
        self.assertEqual("default", target.EditorInteraction)
        self.assertEqual("help", target.ContextualHelp)


class XamlLocaleFallbackTests(unittest.TestCase):
    """``base._resolve_xaml_source`` walks the five-step locale chain in order."""

    def setUp(self):
        """Load the resolver against a temporary command folder."""
        import os
        import shutil
        import tempfile

        self.folder = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.folder, True)
        self.scope = _load(
            "base.py",
            {"_resolve_xaml_source"},
            {
                "os": os,
                "op": os.path,
                "applocales": SimpleNamespace(find_locale_file=self._find_locale_file),
                "EXEC_PARAMS": SimpleNamespace(command_path=str(self.folder)),
            },
        )
        self.resolve = self.scope["_resolve_xaml_source"]

    @staticmethod
    def _find_locale_file(xaml_path, infix="ResourceDictionary"):
        base = Path(xaml_path).with_suffix("")
        middle = ".{}".format(infix) if infix else ""
        for code in ("de_de", "en_us"):
            path = base.with_name("{}{}.{}.xaml".format(base.name, middle, code))
            if path.is_file():
                return str(path)
        return None

    def _touch(self, *names):
        for name in names:
            (self.folder / name).write_text("<Window/>", encoding="utf-8")

    def _resolved(self):
        path, resources = self.resolve("ui.xaml")
        return (
            Path(path).name,
            Path(resources).name if resources is not None else None,
        )

    def test_full_localized_replacement_wins(self):
        """A <name>.<locale>.xaml replaces everything else."""
        self._touch(
            "ui.xaml",
            "ui.de_de.xaml",
            "ui.en_us.xaml",
            "ui.ResourceDictionary.de_de.xaml",
        )
        self.assertEqual(("ui.de_de.xaml", None), self._resolved())

    def test_english_replacement_is_second(self):
        """Without a localized file the English replacement is used."""
        self._touch("ui.xaml", "ui.en_us.xaml", "ui.ResourceDictionary.de_de.xaml")
        self.assertEqual(("ui.en_us.xaml", None), self._resolved())

    def test_localized_resource_dictionary_is_third(self):
        """The base file merges the localized strings next."""
        self._touch(
            "ui.xaml",
            "ui.ResourceDictionary.de_de.xaml",
            "ui.ResourceDictionary.en_us.xaml",
        )
        self.assertEqual(
            ("ui.xaml", "ui.ResourceDictionary.de_de.xaml"), self._resolved()
        )

    def test_english_resource_dictionary_is_fourth(self):
        """The English strings are merged when no localized ones exist."""
        self._touch("ui.xaml", "ui.ResourceDictionary.en_us.xaml")
        self.assertEqual(
            ("ui.xaml", "ui.ResourceDictionary.en_us.xaml"), self._resolved()
        )

    def test_bare_file_is_last(self):
        """Without any localization the bare file loads unmerged."""
        self._touch("ui.xaml")
        self.assertEqual(("ui.xaml", None), self._resolved())

    def test_relative_name_resolves_against_command_folder(self):
        """A bare file name is looked up in the command's bundle folder."""
        self._touch("ui.xaml")
        path, _ = self.resolve("ui.xaml")
        self.assertEqual(self.folder / "ui.xaml", Path(path))


class AgentRunGuardTests(unittest.TestCase):
    """A window or dialog that waits for a user is refused during an agent run (issue #4309)."""

    def setUp(self):
        """Load the guard helper and the shown-window entry points on the real agent state."""
        agent_spec = importlib.util.spec_from_file_location(
            "pyrevit.agent", FORMS.parent / "agent" / "__init__.py"
        )
        self.agent = importlib.util.module_from_spec(agent_spec)
        agent_spec.loader.exec_module(self.agent)
        pyrevit = ModuleType("pyrevit")
        pyrevit.agent = self.agent
        patcher = mock.patch.dict(
            sys.modules, {"pyrevit": pyrevit, "pyrevit.agent": self.agent}
        )
        patcher.start()
        self.addCleanup(patcher.stop)
        self.addCleanup(self.agent.end_run)
        self.shown = []
        base = _load("utils.py", {"refuse_in_agent_run"}, {})
        self.utils = SimpleNamespace(refuse_in_agent_run=base["refuse_in_agent_run"])
        backend_window = SimpleNamespace(
            Show=lambda window: self.shown.append("show"),
            ShowDialog=lambda window: self.shown.append("dialog") or True,
        )
        self.window = _load(
            "base.py",
            {"Show", "ShowDialog", "_refuse_show"},
            {"utils": self.utils, "_backend": SimpleNamespace(Window=backend_window)},
            class_name="WPFWindow",
        )
        calls = self.window_calls = []
        scope = self.window

        class StubWindow(object):
            Show = scope["Show"]
            ShowDialog = scope["ShowDialog"]
            _refuse_show = scope["_refuse_show"]

            def Close(self):
                calls.append("close")

            def _unsubscribe_theme_changed(self):
                calls.append("unsubscribe")

        self.make_window = StubWindow
        self.native = _load(
            "native.py",
            {"pick_file", "pick_folder", "save_file", "ask_for_color"},
            {
                "utils": self.utils,
                "CPDialogs": None,
                "Forms": SimpleNamespace(
                    OpenFileDialog=lambda: self.shown.append("file"),
                    SaveFileDialog=lambda: self.shown.append("file"),
                    FolderBrowserDialog=lambda: self.shown.append("file"),
                    ColorDialog=lambda: self.shown.append("file"),
                ),
            },
        )

    def test_a_window_shown_during_a_run_raises_and_names_the_guard(self):
        """Show and ShowDialog fail at once instead of hanging until run_hung."""
        self.agent.begin_run()
        for name in ("Show", "ShowDialog"):
            with self.assertRaises(self.agent.AgentGuardError) as caught:
                getattr(self.make_window(), name)()
            self.assertIn("agent run guard", str(caught.exception))
            self.assertIn("Do not use pyrevit.forms", str(caught.exception))
        self.assertEqual([], self.shown)

    def test_a_refused_window_is_closed_and_unsubscribed(self):
        """A window built before the refusal does not stay subscribed to theme changes."""
        self.agent.begin_run()
        with self.assertRaises(self.agent.AgentGuardError):
            self.make_window().ShowDialog()
        self.assertEqual(["close", "unsubscribe"], self.window_calls)

    def test_a_window_shown_outside_a_run_is_left_open(self):
        """Only a refusal releases the window."""
        self.make_window().ShowDialog()
        self.assertEqual([], self.window_calls)

    def test_a_window_shown_outside_a_run_reaches_the_backend(self):
        """Regular scripts show windows exactly as before."""
        self.make_window().Show()
        self.assertTrue(self.make_window().ShowDialog())
        self.assertEqual(["show", "dialog"], self.shown)

    def test_file_and_color_dialogs_are_refused_during_a_run(self):
        """The WinForms dialogs are guarded before any dialog is created."""
        self.agent.begin_run()
        for name in ("pick_file", "pick_folder", "save_file", "ask_for_color"):
            with self.assertRaises(self.agent.AgentGuardError, msg=name):
                self.native[name]()
        self.assertEqual([], self.shown)

    def test_a_host_without_the_agent_package_is_never_refused(self):
        """A test host that stages only pyrevit.forms has no run to guard."""
        with mock.patch.dict(sys.modules, {"pyrevit": ModuleType("pyrevit")}):
            sys.modules.pop("pyrevit.agent", None)
            self.utils.refuse_in_agent_run("anything")
            self.make_window().Show()
            self.assertTrue(self.make_window().ShowDialog())
        self.assertEqual(["show", "dialog"], self.shown)

    def test_the_guard_is_off_again_after_the_run_ends(self):
        """A reused engine does not keep refusing windows."""
        self.agent.begin_run()
        self.agent.end_run()
        self.make_window().Show()
        self.assertEqual(["show"], self.shown)


if __name__ == "__main__":
    unittest.main()
