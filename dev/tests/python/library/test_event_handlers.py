"""Host-free tests for shared event-handler registration and cleanup."""

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"


import ast
import importlib.util
import os
import sys
import types
import unittest
from pathlib import Path
from unittest import mock

import pytest


REPO_ROOT = str(Path(__file__).resolve().parents[4])
EVENTS_PATH = os.path.join(REPO_ROOT, "pyrevitlib", "pyrevit", "revit", "events.py")
AGENT_PATH = os.path.join(REPO_ROOT, "pyrevitlib", "pyrevit", "agent", "__init__.py")


def _load_agent():
    spec = importlib.util.spec_from_file_location("pyrevit.agent", AGENT_PATH)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


_AGENT = _load_agent()
_module_patcher = None


def setUpModule():
    """Make ``from pyrevit import agent`` resolve for calls made after a load."""
    global _module_patcher
    pyrevit = types.ModuleType("pyrevit")
    pyrevit.agent = _AGENT
    _module_patcher = mock.patch.dict(
        sys.modules, {"pyrevit": pyrevit, "pyrevit.agent": _AGENT}
    )
    _module_patcher.start()


def tearDownModule():
    """Restore the modules replaced by :func:`setUpModule`."""
    _module_patcher.stop()


def _fake_exception_message(ex):
    return str(ex)


class _ArrayList(list):
    def Add(self, value):
        self.append(value)

    def Remove(self, value):
        list.remove(self, value)

    @property
    def Count(self):
        return len(self)


class _Hashtable(dict):
    @property
    def Keys(self):
        return list(self)

    @property
    def Count(self):
        return len(self)

    def ContainsKey(self, key):
        return key in self

    def Remove(self, key):
        self.pop(key, None)


class _AppDomain:
    def __init__(self):
        self.data = {}

    def GetData(self, key):
        return self.data.get(key)

    def SetData(self, key, value):
        self.data[key] = value


class _EventHook:
    def __init__(self):
        self.handlers = []
        self.fail_removals = set()

    def __iadd__(self, handler):
        self.handlers.append(handler)
        return self

    def __isub__(self, handler):
        if handler in self.fail_removals:
            raise RuntimeError("simulated Revit event removal failure")
        self.handlers.remove(handler)
        return self


class _EventInfo:
    def __init__(self, name):
        self.name = name

    def AddEventHandler(self, source, handler):
        hook = getattr(source, self.name)
        hook += handler

    def RemoveEventHandler(self, source, handler):
        hook = getattr(source, self.name)
        hook -= handler


class _EventSourceType:
    def GetEvent(self, name):
        return _EventInfo(name)


class _EventSource:
    def GetType(self):
        return _EventSourceType()


class _Application(_EventSource):
    def __init__(self):
        self.DocumentChanged = _EventHook()
        self.DocumentClosed = _EventHook()
        self.DocumentOpened = _EventHook()


class _UIApplication(_EventSource):
    def __init__(self):
        self.ViewActivated = _EventHook()
        self.SelectionChanged = _EventHook()


class _HostApplication:
    @property
    def has_api_context(self):
        return self._api_context

    @property
    def app(self):
        return self._app if self._api_context else None

    @property
    def uiapp(self):
        return self._uiapp if self._api_context else None

    def __init__(self, revit_year=2026):
        self.revit_year = revit_year
        self._api_context = True
        self._app = _Application()
        self._uiapp = _UIApplication()

    def is_older_than(self, version):
        return self.revit_year < version


class _Action:
    """Stands in for ``System.Action``."""

    def __init__(self, func):
        self.func = func

    def __call__(self):
        self.func()


class _ApiContextQueue:
    """Stands in for the runtime's ``ApiContextQueue``.

    Like pythonnet, it refuses anything but an ``Action`` delegate.
    """

    def __init__(self, response="Accepted"):
        self.response = response
        self.pending = []

    def Schedule(self, callback):
        if not isinstance(callback, _Action):
            raise TypeError("No method matches given arguments for Schedule")
        if self.response not in ("Denied", "TimedOut"):
            self.pending.append(callback)
        return self.response

    def execute(self):
        pending, self.pending = self.pending, []
        for callback in pending:
            callback()


class _Logger:
    def __init__(self):
        self.errors = []
        self.exc_infos = []

    def error(self, message, *args, **kwargs):
        self.errors.append(message % args if args else message)
        self.exc_infos.append(kwargs.get("exc_info"))

    def debug(self, message, *args):
        pass


class _EventHandlerFactory:
    def __getitem__(self, event_args_type):
        return lambda handler: handler


class _ExternalEventFactory:
    """Records every ``ExternalEvent.Create`` call."""

    def __init__(self):
        self.created = []

    def Create(self, handler):
        self.created.append(handler)
        return types.SimpleNamespace(Raise=lambda: "Accepted")


def _module(name, **values):
    result = types.ModuleType(name)
    for key, value in values.items():
        setattr(result, key, value)
    return result


def load_events_module(
    app_domain,
    host,
    exec_id,
    logger,
    api_context_queue,
    has_selection_changed_args=True,
    external_events=None,
):
    """Import the production events module with isolated host and CLR doubles."""
    ui_events = types.SimpleNamespace(
        ViewActivatedEventArgs=type("ViewActivatedArgs", (), {})
    )
    if has_selection_changed_args:
        ui_events.SelectionChangedEventArgs = type("SelectionChangedArgs", (), {})
    system_collections = _module(
        "System.Collections", ArrayList=_ArrayList, Hashtable=_Hashtable
    )
    system = _module("System", Action=_Action)
    system.Collections = system_collections

    pyrevit = _module(
        "pyrevit",
        HOST_APP=host,
        EXEC_PARAMS=types.SimpleNamespace(exec_id=exec_id),
        DB=types.SimpleNamespace(
            Events=types.SimpleNamespace(
                DocumentChangedEventArgs=type("DocChangedArgs", (), {}),
                DocumentClosedEventArgs=type("DocClosedArgs", (), {}),
                DocumentOpenedEventArgs=type("DocOpenedArgs", (), {}),
            )
        ),
        UI=types.SimpleNamespace(
            IExternalEventHandler=type("IExternalEventHandler", (), {}),
            Events=ui_events,
            ExternalEvent=external_events or _ExternalEventFactory(),
            ExternalEventRequest=types.SimpleNamespace(
                Denied="Denied", TimedOut="TimedOut"
            ),
        ),
        framework=types.SimpleNamespace(
            AppDomain=types.SimpleNamespace(CurrentDomain=app_domain),
            EventHandler=_EventHandlerFactory(),
        ),
        compat=types.SimpleNamespace(IRONPY=False),
        PyRevitCPythonNotSupported=RuntimeError,
    )
    coreutils = _module(
        "pyrevit.coreutils", get_exception_message=_fake_exception_message
    )
    envvars = _module(
        "pyrevit.coreutils.envvars",
        REGISTEREDEVENTHANDLERS_ENVVAR="PYREVIT_REGISTEREDEVENTHANDLERS",
    )
    logger_module = _module("pyrevit.coreutils.logger", get_logger=lambda name: logger)
    runtime_types = _module("pyrevit.runtime.types", ApiContextQueue=api_context_queue)
    runtime = _module("pyrevit.runtime", types=runtime_types)
    pyrevit.coreutils = coreutils
    pyrevit.runtime = runtime
    pyrevit.agent = _AGENT
    coreutils.envvars = envvars

    replacements = {
        "System": system,
        "System.Collections": system_collections,
        "pyrevit": pyrevit,
        "pyrevit.agent": pyrevit.agent,
        "pyrevit.coreutils": coreutils,
        "pyrevit.coreutils.envvars": envvars,
        "pyrevit.coreutils.logger": logger_module,
        "pyrevit.runtime": runtime,
        "pyrevit.runtime.types": runtime_types,
    }
    previous = {key: sys.modules.get(key) for key in replacements}
    sys.modules.update(replacements)
    try:
        module_name = "pyrevit_test_events_{}".format(exec_id)
        spec = importlib.util.spec_from_file_location(module_name, EVENTS_PATH)
        events = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(events)
        events._exception_message = _fake_exception_message
    finally:
        for key, old_module in previous.items():
            if old_module is None:
                sys.modules.pop(key, None)
            else:
                sys.modules[key] = old_module

    return events


class EventHandlerCleanupTests(unittest.TestCase):
    """Cover cross-engine cleanup, failures, and API-context routing."""

    def setUp(self):
        """Create a fresh shared registry and Revit application double."""
        self.app_domain = _AppDomain()
        self.host = _HostApplication()
        self.logger = _Logger()
        self.queue = _ApiContextQueue()

    def _load(self, exec_id, response="Accepted"):
        self.queue.response = response
        return load_events_module(
            self.app_domain, self.host, exec_id, self.logger, self.queue
        )

    def test_reload_removes_handlers_when_script_skipped_stop_events(self):
        """A later engine unregisters handlers left by an abnormal script exit."""
        script_events = self._load("script-execution")
        script_events.handle("view-activated")(lambda sender, args: None)
        registered_handler = self.host._uiapp.ViewActivated.handlers[0]

        reload_events = self._load("reload-execution")
        reload_events.unregister_all_exec_handlers()

        self.assertNotIn(registered_handler, self.host._uiapp.ViewActivated.handlers)
        self.assertIsNone(
            self.app_domain.GetData(
                reload_events.envvars.REGISTEREDEVENTHANDLERS_ENVVAR
            )
        )

        next_handler = lambda sender, args: None
        script_events.register_handler(
            "view-activated", next_handler, "next-script-execution"
        )
        next_registered_handler = self.host._uiapp.ViewActivated.handlers[-1]
        next_reload_events = self._load("next-reload-execution")
        next_reload_events.unregister_all_exec_handlers()
        self.assertNotIn(
            next_registered_handler, self.host._uiapp.ViewActivated.handlers
        )

    def test_duplicate_subscriptions_are_all_removed(self):
        """Cleanup detaches each delegate registered for the same event."""
        events = self._load("script-execution")
        events.register_handler("view-activated", lambda *_: None, "exec")
        events.register_handler("view-activated", lambda *_: None, "exec")
        self.assertEqual(len(self.host._uiapp.ViewActivated.handlers), 2)

        events.unregister_all_exec_handlers()

        self.assertEqual(self.host._uiapp.ViewActivated.handlers, [])

    def test_removal_failure_does_not_block_other_groups_or_reload(self):
        """Log a failing detach, release its registry group, and continue."""
        events = self._load("reload-execution")
        events.register_handler("view-activated", lambda *_: None, "failed-exec")
        events.register_handler("doc-opened", lambda *_: None, "healthy-exec")
        failed_handler = self.host._uiapp.ViewActivated.handlers[0]
        self.host._uiapp.ViewActivated.fail_removals.add(failed_handler)

        events.unregister_all_exec_handlers()

        self.assertEqual(self.host._app.DocumentOpened.handlers, [])
        self.assertIn(failed_handler, self.host._uiapp.ViewActivated.handlers)
        self.assertTrue(self.logger.errors)
        self.assertIsNone(
            self.app_domain.GetData(events.envvars.REGISTEREDEVENTHANDLERS_ENVVAR)
        )

    def test_non_api_reload_routes_cleanup_through_external_event(self):
        """Perform Revit event removal only when the deferred API callback runs."""
        events = self._load("reload-execution")
        events.register_handler("view-activated", lambda *_: None, "script-exec")
        registered_handler = self.host._uiapp.ViewActivated.handlers[0]
        self.host._api_context = False

        events.unregister_all_exec_handlers()

        self.assertIn(registered_handler, self.host._uiapp.ViewActivated.handlers)
        self.host._api_context = True
        self.queue.execute()
        self.assertNotIn(registered_handler, self.host._uiapp.ViewActivated.handlers)
        self.assertIsNone(
            self.app_domain.GetData(events.envvars.REGISTEREDEVENTHANDLERS_ENVVAR)
        )

    def test_denied_external_event_does_not_block_cleanup_caller(self):
        """Keep handlers tracked and subscribed when an external event is denied."""
        events = self._load("reload-execution", response="Denied")
        events.register_handler("view-activated", lambda *_: None, "script-exec")
        registered_handler = self.host._uiapp.ViewActivated.handlers[0]
        self.host._api_context = False

        events.unregister_all_exec_handlers()

        self.assertTrue(self.logger.errors)
        self.assertIn(registered_handler, self.host._uiapp.ViewActivated.handlers)
        registered_handlers = self.app_domain.GetData(
            events.envvars.REGISTEREDEVENTHANDLERS_ENVVAR
        )
        self.assertIn("script-exec", registered_handlers)
        self.assertIn(
            registered_handler,
            registered_handlers["script-exec"]["view-activated"],
        )


class ReplaceHandlerTests(unittest.TestCase):
    """A smart button reload swaps its subscription instead of adding one."""

    def setUp(self):
        """Load the events module with a fresh process-wide slot store."""
        self.app_domain = _AppDomain()
        self.host = _HostApplication()
        self.logger = _Logger()
        self.events = load_events_module(
            self.app_domain, self.host, "selfinit", self.logger, _ApiContextQueue()
        )

    def test_replace_detaches_the_previous_load_subscription(self):
        """Only the latest handler stays subscribed under the slot."""
        source = self.host._uiapp
        first = self.events.replace_handler(
            "slot", source, "ViewActivated", lambda *_: None, object
        )
        second = self.events.replace_handler(
            "slot", source, "ViewActivated", lambda *_: None, object
        )

        self.assertEqual([second], source.ViewActivated.handlers)
        self.assertNotEqual(first, second)
        self.assertIs(second, self.app_domain.GetData("slot"))

    def test_release_detaches_and_clears_the_slot(self):
        """Releasing leaves no subscription and no stored delegate."""
        source = self.host._uiapp
        self.events.replace_handler(
            "slot", source, "ViewActivated", lambda *_: None, object
        )

        self.events.release_handler("slot", source, "ViewActivated")
        self.events.release_handler("slot", source, "ViewActivated")

        self.assertEqual([], source.ViewActivated.handlers)
        self.assertIsNone(self.app_domain.GetData("slot"))

    def test_failing_detach_is_logged_and_does_not_block_the_next_load(self):
        """A delegate Revit refuses to detach leaves the slot to the next load."""
        source = self.host._uiapp
        stale = self.events.replace_handler(
            "slot", source, "ViewActivated", lambda *_: None, object
        )
        source.ViewActivated.fail_removals.add(stale)

        fresh = self.events.replace_handler(
            "slot", source, "ViewActivated", lambda *_: None, object
        )

        self.assertTrue(self.logger.errors)
        self.assertIs(fresh, self.app_domain.GetData("slot"))
        self.assertEqual([stale, fresh], source.ViewActivated.handlers)

    def test_failed_detach_is_retried_until_it_succeeds(self):
        """A later release detaches the delegate a previous release could not."""
        source = self.host._uiapp
        stale = self.events.replace_handler(
            "slot", source, "ViewActivated", lambda *_: None, object
        )
        source.ViewActivated.fail_removals.add(stale)
        self.events.replace_handler(
            "slot", source, "ViewActivated", lambda *_: None, object
        )
        source.ViewActivated.fail_removals.discard(stale)

        self.events.release_handler("slot", source, "ViewActivated")

        self.assertEqual([], source.ViewActivated.handlers)
        self.assertIsNone(self.app_domain.GetData("slot"))
        self.assertIsNone(self.app_domain.GetData("slot:stale"))

    def test_detach_failing_again_stays_queued_for_the_next_release(self):
        """A delegate that still refuses to detach is kept for another try."""
        source = self.host._uiapp
        stale = self.events.replace_handler(
            "slot", source, "ViewActivated", lambda *_: None, object
        )
        source.ViewActivated.fail_removals.add(stale)

        self.events.release_handler("slot", source, "ViewActivated")
        self.events.release_handler("slot", source, "ViewActivated")

        self.assertEqual([stale], source.ViewActivated.handlers)
        self.assertEqual([stale], list(self.app_domain.GetData("slot:stale")))
        self.assertIsNone(self.app_domain.GetData("slot"))


class DeprecatedNamesTests(unittest.TestCase):
    """Names public in 7.0 still import, without registering anything with Revit."""

    def setUp(self):
        """Load the events module with an ExternalEvent factory that records calls."""
        self.external_events = _ExternalEventFactory()
        self.events = load_events_module(
            _AppDomain(),
            _HostApplication(),
            "third-party",
            _Logger(),
            _ApiContextQueue(),
            external_events=self.external_events,
        )

    def test_handler_unregisterer_names_still_import(self):
        """The 7.0 names exist with their documented replacement values."""
        self.assertIsInstance(
            self.events.HANDLER_UNREGISTERER, self.events.FuncAsEventHandler
        )
        self.assertIsNone(self.events.HANDLER_UNREGISTERER_EXTEVENT)

    def test_import_creates_no_external_event(self):
        """Importing the module hands no Python handler to Revit."""
        self.assertEqual([], self.external_events.created)


class PreSelectionChangedHostTests(unittest.TestCase):
    """Revit 2021/2022 lack ``UI.Events.SelectionChangedEventArgs``."""

    def setUp(self):
        """Load the events module against a Revit 2022 API surface."""
        self.logger = _Logger()
        self.host = _HostApplication(revit_year=2022)
        self.events = load_events_module(
            _AppDomain(),
            self.host,
            "revit-2022",
            self.logger,
            _ApiContextQueue(),
            has_selection_changed_args=False,
        )

    def test_selection_changed_is_refused_with_an_error(self):
        """Attaching the missing event logs instead of raising."""
        self.assertIsNone(self.events.add_handler("selection-changed", print))
        self.events.remove_handler("selection-changed", print)
        self.assertEqual(2, len(self.logger.errors))
        self.assertEqual([], self.host._uiapp.SelectionChanged.handlers)

    def test_other_events_still_attach(self):
        """Events that exist on older hosts keep working."""
        handler = self.events.add_handler("view-activated", print)
        self.assertIn(handler, self.host._uiapp.ViewActivated.handlers)


class _FailingApiContextQueue(_ApiContextQueue):
    def Schedule(self, callback):
        raise RuntimeError("no API context queue")


class ExecuteInRevitContextTests(unittest.TestCase):
    """Report whether a callback was queued and run it only when it was."""

    def setUp(self):
        """Load the events module against the runtime queue shared by engines."""
        self.logger = _Logger()
        self.queue = _ApiContextQueue()
        self.events = load_events_module(
            _AppDomain(), _HostApplication(), "context-exec", self.logger, self.queue
        )
        self.calls = []

    def _callback(self, *args, **kwargs):
        self.calls.append((args, kwargs))

    def test_accepted_request_queues_and_runs_callback(self):
        """An accepted request returns True and runs the callback once."""
        queued = self.events.execute_in_revit_context(self._callback, 1, key="value")

        self.assertTrue(queued)
        self.assertEqual(self.calls, [])
        self.queue.execute()
        self.queue.execute()
        self.assertEqual(self.calls, [((1,), {"key": "value"})])
        self.assertEqual(self.logger.errors, [])

    def test_denied_request_discards_callback(self):
        """A denied request returns False and never runs the callback."""
        self.queue.response = "Denied"

        queued = self.events.execute_in_revit_context(self._callback)

        self.assertFalse(queued)
        self.queue.execute()
        self.assertEqual(self.calls, [])
        self.assertTrue(self.logger.errors)

    def test_schedule_failure_discards_callback(self):
        """A queue that cannot schedule returns False and logs the reason."""
        events = load_events_module(
            _AppDomain(),
            _HostApplication(),
            "failing-exec",
            self.logger,
            _FailingApiContextQueue(),
        )

        queued = events.execute_in_revit_context(self._callback)

        self.assertFalse(queued)
        self.assertEqual(self.calls, [])
        self.assertTrue(self.logger.errors)

    def test_failing_callback_is_logged(self):
        """An exception in the callback is logged instead of reaching Revit."""

        def callback():
            raise ValueError("boom")

        self.events.execute_in_revit_context(callback)
        self.queue.execute()

        self.assertEqual(["ExternalEvent error: boom"], self.logger.errors)
        self.assertEqual([True], self.logger.exc_infos)

    @pytest.mark.regression
    def test_failing_callback_is_printed_to_the_scheduling_output(self):
        """The output window is opened before the error is logged (#4381)."""
        printed = []
        self.events._scheduling_output = lambda: types.SimpleNamespace(
            print_md=printed.append
        )
        self.logger.error = lambda message, *args, **kwargs: printed.append(
            message % args
        )

        def commit_value():
            raise ValueError("boom")

        self.events.execute_in_revit_context(commit_value)
        self.queue.execute()

        self.assertEqual(
            ["**Error in** `commit_value`", "ExternalEvent error: boom"], printed
        )


class EventsImportEnvironmentTests(unittest.TestCase):
    def test_module_level_coreutils_imports_stay_within_the_csharp_host_stubs(self):
        with open(EVENTS_PATH, encoding="utf-8") as source:
            tree = ast.parse(source.read())
        imported = {
            alias.name
            for node in tree.body
            if isinstance(node, ast.ImportFrom) and node.module == "pyrevit.coreutils"
            for alias in node.names
        }
        self.assertLessEqual(imported, {"envvars"})


class AgentRunGuardTests(unittest.TestCase):
    """Handlers and queued callbacks during an agent run (issue #4309)."""

    def setUp(self):
        """Load the events module against one shared agent state."""
        self.agent = _AGENT
        self.host = _HostApplication()
        self.logger = _Logger()
        self.queue = _ApiContextQueue()
        self.events = load_events_module(
            _AppDomain(), self.host, "exec", self.logger, self.queue
        )

    def tearDown(self):
        """Leave no run active for the next test."""
        self.agent.end_run()

    def test_execute_in_revit_context_is_refused_during_a_run(self):
        """A callback queued by a run would execute after the run ended."""
        self.agent.begin_run()
        with self.assertRaises(self.agent.AgentGuardError) as caught:
            self.events.execute_in_revit_context(lambda: None)
        self.assertIn("agent run guard", str(caught.exception))
        self.assertEqual([], self.queue.pending)

    def test_execute_in_revit_context_works_outside_a_run(self):
        """Regular scripts keep queueing callbacks."""
        calls = []
        self.assertTrue(self.events.execute_in_revit_context(lambda: calls.append(1)))
        self.queue.execute()
        self.assertEqual([1], calls)

    def test_every_handler_entry_point_is_detached_when_the_run_ends(self):
        """add_handler, register_handler, handle and replace_handler are all in the ledger."""
        hook = self.host._uiapp.ViewActivated
        self.agent.begin_run()
        self.events.add_handler("view-activated", lambda *_: None)
        self.events.register_handler("view-activated", lambda *_: None, "group")
        self.events.handle("view-activated")(lambda *_: None)
        self.events.replace_handler(
            "slot",
            self.host._uiapp,
            "ViewActivated",
            lambda *_: None,
            object,
        )
        self.assertEqual(4, len(hook.handlers))
        self.assertEqual(0, self.agent.end_run())
        self.assertEqual([], hook.handlers)

    def test_a_handler_added_by_an_extension_during_the_run_is_detached_too(self):
        """Tracking follows the run, not the caller, so a reload during a run loses its handlers."""
        extension_events = load_events_module(
            _AppDomain(), self.host, "extension", self.logger, self.queue
        )
        self.agent.begin_run()
        extension_events.add_handler("view-activated", lambda *_: None)
        self.agent.end_run()
        self.assertEqual([], self.host._uiapp.ViewActivated.handlers)

    def test_registry_entries_of_a_run_are_dropped_when_it_ends(self):
        """register_handler and handle leave nothing in the process-wide registry."""
        domain = _AppDomain()
        events = load_events_module(domain, self.host, "exec", self.logger, self.queue)
        key = events.envvars.REGISTEREDEVENTHANDLERS_ENVVAR
        self.agent.begin_run()
        events.register_handler("view-activated", lambda *_: None, "group")
        events.handle("view-activated")(lambda *_: None)
        self.assertIsNotNone(domain.GetData(key))
        self.assertEqual(0, self.agent.end_run())
        self.assertIsNone(domain.GetData(key))

    def test_a_group_keeps_the_handlers_of_other_runs(self):
        """Only the entries the run added are dropped from a shared group."""
        domain = _AppDomain()
        events = load_events_module(domain, self.host, "exec", self.logger, self.queue)
        key = events.envvars.REGISTEREDEVENTHANDLERS_ENVVAR
        events.register_handler("view-activated", lambda *_: None, "group")
        self.agent.begin_run()
        events.register_handler("view-activated", lambda *_: None, "group")
        self.agent.end_run()
        self.assertEqual(1, len(domain.GetData(key)["group"]["view-activated"]))

    def test_a_replace_slot_of_a_run_is_cleared_unless_replaced_since(self):
        """The slot drops the run's handler but keeps a handler set by someone else."""
        domain = _AppDomain()
        events = load_events_module(domain, self.host, "exec", self.logger, self.queue)
        source = self.host._uiapp

        def replace():
            events.replace_handler(
                "slot", source, "ViewActivated", lambda *_: None, object
            )

        self.agent.begin_run()
        replace()
        self.assertEqual(0, self.agent.end_run())
        self.assertIsNone(domain.GetData("slot"))
        self.assertEqual([], self.host._uiapp.ViewActivated.handlers)

        self.agent.begin_run()
        replace()
        other = object()
        domain.SetData("slot", other)
        self.agent.end_run()
        self.assertIs(other, domain.GetData("slot"))

    def test_a_host_without_the_agent_package_is_never_refused(self):
        """A test host that stages only revit.events has no run to guard."""
        with mock.patch.dict(sys.modules, {"pyrevit": types.ModuleType("pyrevit")}):
            sys.modules.pop("pyrevit.agent", None)
            calls = []
            self.assertTrue(
                self.events.execute_in_revit_context(lambda: calls.append(1))
            )
            self.events.add_handler("view-activated", lambda *_: None)
        self.queue.execute()
        self.assertEqual([1], calls)
        self.assertEqual(1, len(self.host._uiapp.ViewActivated.handlers))

    def test_handlers_added_outside_a_run_are_left_alone(self):
        """Only handlers added during a run are detached by it."""
        hook = self.host._uiapp.ViewActivated
        self.events.add_handler("view-activated", lambda *_: None)
        self.agent.begin_run()
        self.agent.end_run()
        self.assertEqual(1, len(hook.handlers))


if __name__ == "__main__":
    unittest.main()
