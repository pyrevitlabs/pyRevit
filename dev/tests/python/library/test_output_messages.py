"""Host-free tests for page message dispatch in ``pyrevit.output`` (#4521, #4522).

Loads ``pyrevitlib/pyrevit/output/__init__.py`` with stubbed ``pyrevit``
modules for each engine flag and checks that page messages reach their handlers
only through ``events.execute_in_revit_context``, that one handler's scheduling
failure is logged without affecting the others, that logging it never shows a
hidden window, and that all wrappers on a window share one subscription, which
ends with the window.
"""

import contextlib
import functools
import gc
import importlib.util
import json
import pathlib
import sys
import types
import unittest
import uuid
import weakref
from unittest import mock

import pytest

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

OUTPUT = (
    pathlib.Path(__file__).resolve().parents[4]
    / "pyrevitlib"
    / "pyrevit"
    / "output"
    / "__init__.py"
)


def _module(name, **values):
    module = types.ModuleType(name)
    module.__dict__.update(values)
    return module


class AgentGuardError(Exception):
    """Stands in for ``pyrevit.agent.AgentGuardError``."""


class ApiContext:
    """Records what is scheduled and runs it only when told to.

    Reads ``func.__globals__`` when scheduling, as the real function does, and
    returns or raises the outcome set for a handler in ``outcomes``.
    """

    def __init__(self, outcomes=None):
        self.scheduled = []
        self.outcomes = outcomes or {}

    def execute_in_revit_context(self, func, *args):
        outcome = self.outcomes.get(func, True)
        if isinstance(outcome, Exception):
            raise outcome
        func.__globals__.items()
        if outcome:
            self.scheduled.append((func, args))
        return outcome

    def run_scheduled(self):
        pending, self.scheduled = self.scheduled, []
        for func, args in pending:
            func(*args)


class RecordingLogger:
    """Keeps ``(level, text)`` of every record."""

    def __init__(self, debug_visible=False):
        self.records = []
        self.debug_visible = debug_visible

    def is_enabled_for(self, level):
        return self.debug_visible

    def debug(self, message, *args):
        self.records.append(("debug", message % args))

    def error(self, message, *args):
        self.records.append(("error", message % args))


class FakeEvent:
    """A .NET event: ``+=`` and ``-=`` on the attribute, and a call to raise it.

    Only the very object that was added can be removed, as with pythonnet, where
    a bound method that is read again is another object.
    """

    def __init__(self):
        self.subscribers = []
        self.cleared = False

    def clear(self):
        """What setting the event to null in C# does: it calls nobody any more.

        pythonnet still keeps its own registration, and the subscriber with it,
        until Python removes it.
        """
        self.cleared = True

    def __iadd__(self, subscriber):
        self.subscribers.append(subscriber)
        return self

    def __isub__(self, subscriber):
        self.subscribers = [
            known for known in self.subscribers if known is not subscriber
        ]
        return self

    def __call__(self, args=None):
        if self.cleared:
            return
        for subscriber in list(self.subscribers):
            subscriber(None, args)


class FakeOutput:
    """The ``ScriptOutput`` members the message code reads."""

    def __init__(self, ready=True, visible=True, supports_messages=True):
        self.posted = []
        self.open_window(visible, supports_messages)
        self.IsWindowReady = ready
        self.IsWindowClosed = not ready

    def open_window(self, visible=True, supports_messages=True):
        """Put a new window in place, as after the user closed the last one."""
        self.IsWindowReady = True
        self.IsWindowClosed = False
        self._window = types.SimpleNamespace(
            OutputUniqueId=str(uuid.uuid4()),
            WebMessageReceived=FakeEvent(),
            Closed=FakeEvent(),
            IsVisible=visible,
            SupportsWebMessages=supports_messages,
            PostWebMessage=self._post,
        )

    @property
    def window(self):
        if not self.IsWindowReady:
            raise AssertionError("reading window reopens a closed output window")
        return self._window

    def _post(self, text):
        self.posted.append(text)
        return True

    def close_window(self):
        """Close in the order of ``ScriptConsole``, which clears its event first."""
        window = self._window
        window.WebMessageReceived.clear()
        self.IsWindowReady = False
        self.IsWindowClosed = True
        window.Closed()

    def page_posts(self, text):
        """Raise the window event for one message of the page."""
        self._window.WebMessageReceived(types.SimpleNamespace(Json=text))


def stub_modules(ironpython, api_context, logger, output):
    events = _module(
        "pyrevit.revit.events",
        execute_in_revit_context=api_context.execute_in_revit_context,
    )
    modules = {
        "pyrevit.compat": _module(
            "pyrevit.compat", IRONPY=ironpython, PY3=True, safe_strtype=str
        ),
        "pyrevit.coreutils.envvars": _module(
            "pyrevit.coreutils.envvars",
            OUTPUT_STYLESHEET_ENVVAR="stylesheet",
            set_pyrevit_env_var=lambda *args: None,
        ),
        "pyrevit.coreutils.charts": _module("pyrevit.coreutils.charts"),
        "pyrevit.coreutils.logger": _module(
            "pyrevit.coreutils.logger", get_logger=lambda name: logger
        ),
        "pyrevit.runtime": _module("pyrevit.runtime"),
        "pyrevit.runtime.types": _module(
            "pyrevit.runtime.types", ScriptConsoleManager=None, ScriptOutput=None
        ),
        "pyrevit.userconfig": _module(
            "pyrevit.userconfig",
            user_config=types.SimpleNamespace(output_stylesheet=None),
        ),
        "pyrevit.output": _module("pyrevit.output"),
        "pyrevit.output.linkmaker": _module("pyrevit.output.linkmaker"),
        "pyrevit.revit": _module("pyrevit.revit", events=events),
        "pyrevit.revit.events": events,
    }
    coreutils = _module(
        "pyrevit.coreutils",
        envvars=modules["pyrevit.coreutils.envvars"],
        charts=modules["pyrevit.coreutils.charts"],
        logger=modules["pyrevit.coreutils.logger"],
        get_exception_message=str,
    )
    modules["pyrevit.coreutils"] = coreutils
    modules["pyrevit.output"].linkmaker = modules["pyrevit.output.linkmaker"]
    modules["pyrevit"] = _module(
        "pyrevit",
        HOST_APP=None,
        EXEC_PARAMS=types.SimpleNamespace(
            script_runtime=types.SimpleNamespace(OutputService=output)
        ),
        DB=None,
        framework=None,
        coreutils=coreutils,
    )
    return modules


class PageMessageDispatchTests(unittest.TestCase):
    def setUp(self):
        self.logger = RecordingLogger()
        self.output = FakeOutput()

    @contextlib.contextmanager
    def wrapper(self, ironpython=False, api_context=None):
        with self.wrappers(ironpython, api_context) as new_wrapper:
            yield new_wrapper()

    @contextlib.contextmanager
    def wrappers(self, ironpython=False, api_context=None):
        """A function that wraps the window anew, as every ``get_output()`` does."""
        modules = stub_modules(
            ironpython, api_context or ApiContext(), self.logger, self.output
        )
        with mock.patch.dict(sys.modules, modules):
            spec = importlib.util.spec_from_file_location("output_under_test", OUTPUT)
            module = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(module)

            def new_wrapper():
                wrapper = module.PyRevitOutputWindow.__new__(module.PyRevitOutputWindow)
                wrapper._rt_out = self.output
                return wrapper

            yield new_wrapper

    def dispatch(self, ironpython, text, handlers, outcomes=None):
        api_context = ApiContext(outcomes)
        with self.wrapper(ironpython, api_context) as wrapper:
            for handler in handlers:
                self.assertTrue(wrapper.on_message(handler))
            self.output.page_posts(text)
        return api_context

    def test_handlers_wait_for_the_api_context_on_both_engines(self):
        for ironpython in (True, False):
            with self.subTest(ironpython=ironpython):
                seen = []

                def remember(message, seen=seen):
                    seen.append(message)

                api_context = self.dispatch(
                    ironpython, json.dumps({"ids": [1]}), [remember]
                )
                self.assertEqual(seen, [])
                api_context.run_scheduled()
                self.assertEqual(seen, [{"ids": [1]}])

    def test_each_handler_is_scheduled_in_registration_order(self):
        calls = []

        def first(message):
            calls.append(("first", message))

        def second(message):
            calls.append(("second", message))

        self.dispatch(False, '"go"', [first, second]).run_scheduled()
        self.assertEqual(calls, [("first", "go"), ("second", "go")])

    def test_text_that_is_not_json_schedules_nothing(self):
        api_context = self.dispatch(False, "not json", [print])
        self.assertEqual(api_context.scheduled, [])

    @pytest.mark.regression
    def test_a_partial_does_not_keep_the_next_handler_from_being_scheduled(self):
        def refresh(message):
            pass

        partial = functools.partial(refresh)
        api_context = self.dispatch(False, '"go"', [partial, refresh])
        self.assertEqual(api_context.scheduled, [(refresh, ("go",))])
        self.assertEqual([level for level, _ in self.logger.records], ["error"])
        self.assertIn("refresh", self.logger.records[0][1])

    @pytest.mark.regression
    def test_a_refused_handler_does_not_keep_the_others_from_being_scheduled(self):
        def refused(message):
            pass

        def first(message):
            pass

        def last(message):
            pass

        api_context = self.dispatch(
            False,
            '"go"',
            [first, refused, last],
            {refused: AgentGuardError("not during a run")},
        )
        self.assertEqual([func for func, _ in api_context.scheduled], [first, last])
        self.assertEqual([level for level, _ in self.logger.records], ["error"])
        self.assertIn("refused", self.logger.records[0][1])
        self.assertIn("not during a run", self.logger.records[0][1])

    @pytest.mark.regression
    def test_a_false_result_names_the_handler_without_a_second_error(self):
        def rejected(message):
            pass

        def last(message):
            pass

        api_context = self.dispatch(False, '"go"', [rejected, last], {rejected: False})
        self.assertEqual([func for func, _ in api_context.scheduled], [last])
        self.assertEqual([level for level, _ in self.logger.records], ["debug"])
        self.assertIn("rejected", self.logger.records[0][1])

    @pytest.mark.regression
    def test_a_failure_is_never_logged_visibly_while_the_window_is_hidden(self):
        def refused(message):
            pass

        self.output = FakeOutput(visible=False)
        for debug_visible, levels in ((False, ["debug"]), (True, [])):
            with self.subTest(debug_visible=debug_visible):
                self.logger = RecordingLogger(debug_visible)
                self.dispatch(
                    False, '"go"', [refused], {refused: AgentGuardError("no")}
                )
                self.assertEqual([level for level, _ in self.logger.records], levels)

    @pytest.mark.regression
    def test_an_unsupported_window_is_recorded_at_debug_level(self):
        for output in (FakeOutput(ready=False), FakeOutput(supports_messages=False)):
            with self.subTest(ready=output.IsWindowReady):
                self.output = output
                self.logger = RecordingLogger()
                with self.wrapper() as wrapper:
                    self.assertIs(wrapper.on_message(print), False)
                self.assertEqual([level for level, _ in self.logger.records], ["debug"])

    @pytest.mark.regression
    def test_a_handler_registered_through_two_wrappers_runs_once(self):
        calls = []

        def refresh(message):
            calls.append(message)

        api_context = ApiContext()
        with self.wrappers(api_context=api_context) as new_wrapper:
            new_wrapper().on_message(refresh)
            new_wrapper().on_message(refresh)
            self.output.page_posts('"go"')
        api_context.run_scheduled()
        self.assertEqual(calls, ["go"])

    @pytest.mark.regression
    def test_each_handler_gets_its_own_message(self):
        """One that edits its message must not change what the next one sees (#4522)."""
        seen = []

        def editing(message):
            message["ids"].append(2)
            message["channel"] = "other"

        def reading(message):
            seen.append(message)

        api_context = ApiContext()
        with self.wrappers(api_context=api_context) as new_wrapper:
            new_wrapper().on_message(editing)
            new_wrapper().on_message(reading, "grid-1")
            self.output.page_posts('{"channel": "grid-1", "ids": [1]}')
        api_context.run_scheduled()
        self.assertEqual(seen, [{"channel": "grid-1", "ids": [1]}])

    @pytest.mark.regression
    def test_a_handler_can_be_removed_through_another_wrapper(self):
        """The window has no subscriber left once the last handler is gone."""

        def first(message):
            pass

        def second(message):
            pass

        window = self.output.window
        api_context = ApiContext()
        with self.wrappers(api_context=api_context) as new_wrapper:
            new_wrapper().on_message(first)
            new_wrapper().on_message(second)
            new_wrapper().off_message(first)
            self.output.page_posts('"go"')
            self.assertEqual([func for func, _ in api_context.scheduled], [second])
            new_wrapper().off_message(second)
            self.assertEqual(window.WebMessageReceived.subscribers, [])
            self.assertEqual(window.Closed.subscribers, [])

            new_wrapper().on_message(first)
            self.output.page_posts('"again"')
        self.assertEqual(api_context.scheduled[1:], [(first, ("again",))])

    @pytest.mark.regression
    def test_closing_the_window_lets_go_of_the_handlers(self):
        """A handler often holds a document or a form, which must not outlive it."""

        class Tool:
            def refresh(self, message):
                pass

        tool = Tool()
        alive = weakref.ref(tool)
        with self.wrappers() as new_wrapper:
            wrapper = new_wrapper()
            wrapper.on_message(tool.refresh)
            self.output.close_window()
            wrapper.off_message(print)
            del tool
            gc.collect()
            self.assertIsNone(alive())

    @pytest.mark.regression
    def test_a_closed_window_holds_no_part_of_the_module(self):
        """Its runtime keeps it, and the module would keep the script engine (#4522)."""
        window = self.output.window
        with self.wrappers() as new_wrapper:
            new_wrapper().on_message(print)
            self.output.close_window()
        self.assertEqual(window.Closed.subscribers, [])
        self.assertEqual(window.WebMessageReceived.subscribers, [])

    def test_a_window_that_never_closes_is_let_go_with_its_handlers(self):
        """A window that was never shown raises no Closed event."""

        class Tool:
            def refresh(self, message):
                pass

        tool = Tool()
        alive = weakref.ref(tool)
        with self.wrappers() as new_wrapper:
            new_wrapper().on_message(tool.refresh)
            del tool
            gc.collect()
            self.assertIsNotNone(alive())
            self.output.open_window()
            gc.collect()
            self.assertIsNone(alive())

    @pytest.mark.regression
    def test_a_handler_with_and_without_a_channel_runs_once(self):
        """Two registrations of one handler ran it twice for one message (#4522)."""

        def refresh(message):
            pass

        api_context = ApiContext()
        with self.wrapper(api_context=api_context) as wrapper:
            wrapper.on_message(refresh)
            wrapper.on_message(refresh, channel="grid-1")
            self.output.page_posts('{"channel": "grid-1"}')
        self.assertEqual(len(api_context.scheduled), 1)

    @pytest.mark.regression
    def test_a_wrapper_can_register_again_on_the_next_window(self):
        def refresh(message):
            pass

        api_context = ApiContext()
        with self.wrappers(api_context=api_context) as new_wrapper:
            wrapper = new_wrapper()
            wrapper.on_message(refresh)
            self.output.close_window()
            self.output.open_window()
            self.output.page_posts('"before"')
            wrapper.on_message(refresh)
            self.output.page_posts('"after"')
        self.assertEqual(api_context.scheduled, [(refresh, ("after",))])

    def test_removing_a_handler_never_reopens_a_closed_window(self):
        self.output = FakeOutput(ready=False)
        with self.wrapper() as wrapper:
            wrapper.off_message(print)

    @pytest.mark.regression
    def test_a_message_is_only_scheduled_for_its_own_channel(self):
        """Handlers without a channel still see every message."""

        def grid(message):
            pass

        def report(message):
            pass

        def everything(message):
            pass

        api_context = ApiContext()
        with self.wrappers(api_context=api_context) as new_wrapper:
            new_wrapper().on_message(grid, channel="grid-1")
            new_wrapper().on_message(report, channel="report-1")
            new_wrapper().on_message(everything)
            self.output.page_posts('{"channel": "report-1"}')
            self.output.page_posts('["no channel"]')
        self.assertEqual(
            [func for func, _ in api_context.scheduled],
            [report, everything, everything],
        )

    @pytest.mark.regression
    def test_encoded_json_is_posted_verbatim_and_only_to_an_open_window(self):
        with self.wrapper() as wrapper:
            self.assertIs(wrapper._post_json('{"a": [1,2]}'), True)
        self.assertEqual(self.output.posted, ['{"a": [1,2]}'])
        self.output = FakeOutput(ready=False)
        with self.wrapper() as wrapper:
            self.assertIs(wrapper._post_json("{}"), False)
        self.assertEqual(self.output.posted, [])


if __name__ == "__main__":
    unittest.main()
