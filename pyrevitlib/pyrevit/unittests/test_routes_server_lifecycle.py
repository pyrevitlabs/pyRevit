# -*- coding: utf-8 -*-
"""Tests for the routes server lifecycle across a session reload.

A reload tears the session down and builds a new one on a worker thread, so
every step exercised here runs off Revit's STA UI thread, where an escaping
exception terminates the host. Two properties matter:

* stopping must not raise, and must release the port whatever else fails - a
  port left bound is a port the reloaded session cannot rebind;
* the registration must be cleared even when the stop failed, otherwise the
  next activation hands the dead server back instead of binding, and the
  reloaded session silently serves no routes at all.

Both were lost in the reload that killed Revit (#3473). Nothing on this path may
write to stderr either, for the reason the request path may not: an exception
printed off a worker thread is what terminated the process.
"""

TEST_ENVIRONMENT = "Revit"
TEST_LEVEL = "Integration"


import json
import sys
import threading
import time
import unittest

from pyrevit.coreutils import envvars
from pyrevit.routes import server as routes
from pyrevit.routes.server import server as routes_server
from pyrevit.routes.server import serverinfo
from pyrevit.routes.server import base, handler


class _RecordingLogger(object):
    """Minimal mlogger stand-in that records what would be logged."""

    def __init__(self):
        self.records = []

    def _record(self, level, fmt, args):
        self.records.append((level, fmt % args if args else fmt))

    def debug(self, fmt, *args):
        self._record("debug", fmt, args)

    def info(self, fmt, *args):
        self._record("info", fmt, args)

    def error(self, fmt, *args, **kwargs):
        self._record("error", fmt, args)

    def has_errors(self):
        return any(level == "error" for level, _ in self.records)


class _RecordingStream(object):
    """Minimal stream stand-in that records what would be written."""

    def __init__(self):
        self.writes = []

    def write(self, payload):
        self.writes.append(payload)

    def flush(self):
        pass


class _DeadThread(object):
    """Thread stand-in for an accept loop that already exited."""

    def is_alive(self):
        return False

    def join(self, timeout=None):
        return None


class _LiveThread(object):
    """Thread stand-in for an accept loop that is still up."""

    def is_alive(self):
        return True

    def join(self, timeout=None):
        return None


class _StubExternalEvent(object):
    """Record native event disposal without calling the Revit API."""

    def __init__(self):
        self.dispose_calls = 0

    def Dispose(self):
        self.dispose_calls += 1


class _StubIdlingEvent(object):
    """Run subscribed handlers only when the test advances Revit's idle cycle."""

    def __init__(self):
        self.handlers = []

    def __iadd__(self, callback):
        self.handlers.append(callback)
        return self

    def __isub__(self, callback):
        self.handlers.remove(callback)
        return self

    def fire(self):
        for callback in list(self.handlers):
            callback(None, None)


class _StubUiApplication(object):
    """Expose a controllable Idling event for deferred disposal."""

    def __init__(self):
        self.Idling = _StubIdlingEvent()


class _StubHttpServer(object):
    """ThreadedHttpServer stand-in whose shutdown/close can be made to fail."""

    def __init__(self, shutdown_error=None, close_error=None):
        self.shutdown_error = shutdown_error
        self.close_error = close_error
        self.shutdown_calls = 0
        self.close_calls = 0
        self.request_handler = handler.RequestHandler()
        self.external_event = _StubExternalEvent()
        self.request_handler.external_event = self.external_event

    def shutdown(self):
        self.shutdown_calls += 1
        if self.shutdown_error is not None:
            raise self.shutdown_error

    def server_close(self):
        self.close_calls += 1
        if self.close_error is not None:
            raise self.close_error


class _UnacknowledgedHttpServer(_StubHttpServer):
    """ThreadedHttpServer stand-in whose shutdown only returns when released.

    The wait is short and bounded so that a stop which does not bound its own
    wait shows up as a slow test rather than as a hung suite.
    """

    release_after = 2.0

    def __init__(self):
        _StubHttpServer.__init__(self)
        self.release = threading.Event()

    def shutdown(self):
        _StubHttpServer.shutdown(self)
        self.release.wait(self.release_after)


class _UnstoppableThread(_LiveThread):
    """Thread stand-in for an accept loop that never ends, whatever the timeout.

    A real join spends the timeout it is given, so this one records what it was
    asked for and spends it. Returning instantly instead would make a second
    full-length wait look free, which is the very thing under test.
    """

    def __init__(self):
        _LiveThread.__init__(self)
        self.join_timeouts = []

    def join(self, timeout=None):
        self.join_timeouts.append(timeout)
        if timeout:
            time.sleep(timeout)
        return None


class RoutesServerStopTests(unittest.TestCase):
    """Tests for RoutesServer.stop, which runs on the session reload thread."""

    def setUp(self):
        """Isolate the server module logger."""
        self.logger = _RecordingLogger()
        self._original_mlogger = routes_server.mlogger
        routes_server.mlogger = self.logger

    def tearDown(self):
        """Restore the server module logger."""
        routes_server.mlogger = self._original_mlogger

    @staticmethod
    def _make_routes_server(http_server=None, server_thread="live"):
        instance = routes_server.RoutesServer.__new__(routes_server.RoutesServer)
        instance.host = "127.0.0.1"
        instance.port = 12345
        instance.server = http_server or _StubHttpServer()
        if server_thread == "live":
            instance.server_thread = _LiveThread()
        elif server_thread == "unstoppable":
            instance.server_thread = _UnstoppableThread()
        elif server_thread == "dead":
            instance.server_thread = _DeadThread()
        else:
            instance.server_thread = None
        return instance

    def test_stop_fails_all_pending_requests_and_rejects_new_work(self):
        """Session reload releases every API waiter with a service error."""
        instance = self._make_routes_server()
        dispatcher = instance.server.request_handler
        called = []

        def route(request, uiapp):
            called.append(request.path)

        items = [
            handler.RequestWorkItem(base.Request(path="/%s" % index), route)
            for index in range(10)
        ]
        for item in items:
            self.assertIsNone(dispatcher.enqueue(item))
        instance.stop()
        dispatcher.Execute(None)
        rejected = handler.RequestWorkItem(base.Request(), route)
        self.assertIsNotNone(dispatcher.enqueue(rejected))
        items.append(rejected)

        for item in items:
            self.assertTrue(item.event.wait(0.1))
            self.assertEqual(503, item.response.status)
            parsed = handler.RequestHandler.parse_response(item.response)
            self.assertIn("stopped or reloaded", parsed.data)
            self.assertIn('"exception"', parsed.data)
        self.assertEqual([], called)

    def test_stop_notifies_queued_callbacks_outside_queue_lock(self):
        """Accepted callback requests receive their stopped-server rejection."""
        instance = self._make_routes_server()
        dispatcher = instance.server.request_handler
        callbacks = []
        notified = threading.Event()

        def callback(url, response):
            acquired = dispatcher._lock.acquire(False)
            if acquired:
                dispatcher._lock.release()
            callbacks.append((url, response.status, acquired))
            if len(callbacks) == 2:
                notified.set()
            else:
                raise ValueError("first callback failed")

        dispatcher.make_callback = callback
        for url in ("http://callback/first", "http://callback/second"):
            request = base.Request(data={"callbackUrl": url})
            item = handler.RequestWorkItem(request, lambda request, uiapp: None)
            self.assertIsNone(dispatcher.enqueue(item))

        instance.stop()
        self.assertTrue(notified.wait(5))
        instance.stop()
        self.assertEqual(
            [
                ("http://callback/first", 503, True),
                ("http://callback/second", 503, True),
            ],
            callbacks,
        )

    def test_stop_disposes_unused_external_event_once(self):
        """An event with no Execute in flight can be released immediately."""
        instance = self._make_routes_server()
        instance.stop()
        instance.stop()
        self.assertEqual(1, instance.server.external_event.dispose_calls)

    def test_stop_retains_accepted_raise_before_first_execute(self):
        """An accepted native raise must remain valid even without a UI app."""
        instance = self._make_routes_server()
        dispatcher = instance.server.request_handler
        dispatcher.external_event.Raise = lambda: (
            routes_server.UI.ExternalEventRequest.Accepted
        )
        dispatcher.raise_event()
        instance.stop()
        self.assertEqual(0, instance.server.external_event.dispose_calls)
        self.assertIsNotNone(dispatcher.external_event)
        uiapp = _StubUiApplication()
        dispatcher.Execute(uiapp)
        self.assertEqual(0, instance.server.external_event.dispose_calls)
        uiapp.Idling.fire()
        self.assertEqual(1, instance.server.external_event.dispose_calls)

    def test_stop_retains_new_raise_after_previous_idle(self):
        """A previous Execute does not make a later pending raise disposable."""
        instance = self._make_routes_server()
        dispatcher = instance.server.request_handler
        uiapp = _StubUiApplication()
        dispatcher.Execute(uiapp)
        uiapp.Idling.fire()
        dispatcher.external_event.Raise = lambda: (
            routes_server.UI.ExternalEventRequest.Pending
        )
        dispatcher.raise_event()
        instance.stop()
        self.assertEqual(0, instance.server.external_event.dispose_calls)
        self.assertTrue(dispatcher._raised)

    def test_idling_subscription_failure_keeps_execute_guarded(self):
        """A managed subscription failure cannot escape the API entry point."""
        instance = self._make_routes_server()
        dispatcher = instance.server.request_handler
        item = handler.RequestWorkItem(
            base.Request(), lambda request, uiapp: "response"
        )
        dispatcher.enqueue(item)
        dispatcher.Execute(object())
        self.assertEqual("response", item.response)
        instance.stop()
        self.assertEqual(0, instance.server.external_event.dispose_calls)

    def test_idling_unsubscription_failure_is_contained(self):
        """A failed unsubscribe cannot escape or prevent stopped-event disposal."""
        instance = self._make_routes_server()
        dispatcher = instance.server.request_handler
        uiapp = _StubUiApplication()
        dispatcher.Execute(uiapp)
        uiapp.Idling.handlers[:] = []
        instance.stop()
        dispatcher._on_idle(None, None)
        self.assertEqual(1, instance.server.external_event.dispose_calls)

    def test_external_event_creation_failure_does_not_bind_socket(self):
        """Native event creation precedes binding the port during activation."""
        original_ui = routes_server.UI
        original_http_server = routes_server.ThreadedHttpServer
        calls = []

        class FailingExternalEvent(object):
            @staticmethod
            def Create(dispatcher):
                raise ValueError("not in API context")

        class StubUI(object):
            ExternalEvent = FailingExternalEvent

        routes_server.UI = StubUI
        routes_server.ThreadedHttpServer = lambda *args: calls.append(args)
        try:
            self.assertRaises(ValueError, routes_server.RoutesServer, "127.0.0.1", 0)
            self.assertEqual([], calls)
        finally:
            routes_server.UI = original_ui
            routes_server.ThreadedHttpServer = original_http_server

    def test_bind_failure_disposes_new_external_event(self):
        """A port conflict cannot leak the unused event created before binding."""
        original_ui = routes_server.UI
        original_http_server = routes_server.ThreadedHttpServer
        external_event = _StubExternalEvent()

        class StubExternalEventFactory(object):
            @staticmethod
            def Create(dispatcher):
                return external_event

        class StubUI(object):
            ExternalEvent = StubExternalEventFactory

        def fail_bind(*args):
            raise OSError("port already in use")

        routes_server.UI = StubUI
        routes_server.ThreadedHttpServer = fail_bind
        try:
            self.assertRaises(OSError, routes_server.RoutesServer, "127.0.0.1", 0)
            self.assertEqual(1, external_event.dispose_calls)
        finally:
            routes_server.UI = original_ui
            routes_server.ThreadedHttpServer = original_http_server

    def test_handler_that_stops_server_keeps_its_response(self):
        """Reload initiated by an active route preserves sync and callback results."""
        for callback_url in (None, "http://callback/"):
            instance = self._make_routes_server()
            dispatcher = instance.server.request_handler
            callbacks = []
            notified = threading.Event()
            uiapp = _StubUiApplication()
            external_event = instance.server.external_event

            def route(request, uiapp):
                instance.stop()
                self.assertEqual(0, external_event.dispose_calls)
                return {"session_id": "reloaded-session"}

            def callback(url, response):
                callbacks.append((url, json.loads(response.data)))
                notified.set()

            dispatcher.make_callback = callback
            request = base.Request(data={"callbackUrl": callback_url})
            item = handler.RequestWorkItem(request, route)
            queued = handler.RequestWorkItem(base.Request(), route)
            self.assertIsNone(dispatcher.enqueue(item))
            self.assertIsNone(dispatcher.enqueue(queued))
            dispatcher.Execute(uiapp)

            self.assertTrue(item.event.wait(0.1))
            self.assertEqual({"session_id": "reloaded-session"}, item.response)
            self.assertTrue(queued.event.wait(0.1))
            self.assertEqual(503, queued.response.status)
            if callback_url:
                self.assertTrue(notified.wait(5))
            expected = [(callback_url, item.response)] if callback_url else []
            self.assertEqual(expected, callbacks)
            self.assertEqual(0, external_event.dispose_calls)
            uiapp.Idling.fire()
            self.assertEqual(1, external_event.dispose_calls)
            self.assertEqual([], uiapp.Idling.handlers)
            instance.stop()
            uiapp.Idling.fire()
            self.assertEqual(1, external_event.dispose_calls)

    def test_stop_after_execute_defers_disposal_until_next_idle(self):
        """Disposal cannot race the tail of Execute before Revit regains control."""
        instance = self._make_routes_server()
        dispatcher = instance.server.request_handler
        uiapp = _StubUiApplication()
        item = handler.RequestWorkItem(
            base.Request(), lambda request, uiapp: "normal response"
        )
        self.assertIsNone(dispatcher.enqueue(item))
        dispatcher.Execute(uiapp)
        self.assertEqual("normal response", item.response)
        instance.stop()
        self.assertEqual(0, instance.server.external_event.dispose_calls)
        uiapp.Idling.fire()
        self.assertEqual(1, instance.server.external_event.dispose_calls)
        self.assertEqual([], uiapp.Idling.handlers)

    def test_stop_joins_the_accept_loop_and_closes_the_socket(self):
        """A stop shuts the accept loop down, releases the socket and forgets the thread."""
        instance = self._make_routes_server()

        instance.stop()

        self.assertEqual(1, instance.server.shutdown_calls)
        self.assertEqual(1, instance.server.close_calls)
        self.assertIsNone(instance.server_thread)

    def test_stop_releases_the_port_even_when_shutdown_fails(self):
        """A failed shutdown must still release the listening socket."""
        instance = self._make_routes_server(
            http_server=_StubHttpServer(shutdown_error=OSError("bad file descriptor"))
        )

        instance.stop()

        self.assertEqual(1, instance.server.close_calls)

    def test_stop_contains_failures_of_either_kind(self):
        """Shutdown and close failures are contained whatever exception type is raised."""
        for error in (
            OSError("bad file descriptor"),
            ValueError("socket is closed"),
            RuntimeError("cannot access a disposed object"),
        ):
            instance = self._make_routes_server(
                http_server=_StubHttpServer(shutdown_error=error, close_error=error)
            )

            instance.stop()

    def test_stop_does_not_wait_on_a_dead_accept_loop(self):
        """An exited accept loop can never acknowledge, so the stop must skip the wait."""
        instance = self._make_routes_server(server_thread="dead")

        instance.stop()

        self.assertEqual(0, instance.server.shutdown_calls)
        self.assertEqual(1, instance.server.close_calls)

    def test_stop_gives_up_on_a_loop_that_never_acknowledges(self):
        """A shutdown that never returns must not hold the reload.

        BaseServer.shutdown blocks until the accept loop acknowledges, with no
        timeout of its own, so a wedged loop would keep the port bound and the
        registration alive - the reload would never finish. The wait is bounded
        instead, and the port is released on the way out either way.
        """
        http_server = _UnacknowledgedHttpServer()
        instance = self._make_routes_server(http_server=http_server)

        try:
            started = time.time()
            instance.stop(timeout=0.05)
            elapsed = time.time() - started

            self.assertLess(
                elapsed,
                _UnacknowledgedHttpServer.release_after / 2,
                "the stop waited for the shutdown instead of bounding it",
            )
            self.assertEqual(1, http_server.close_calls)
            self.assertIsNone(instance.server_thread)
            self.assertTrue(
                self.logger.has_errors(),
                "a loop that outlives the wait is reported, not silently dropped",
            )
        finally:
            http_server.release.set()

    def test_stop_spends_one_budget_across_both_waits(self):
        """A wedged loop must not cost the reload one timeout per wait.

        The shutdown request and the join that follows each get a timeout, so
        taken separately they let a reload wait twice what it was promised. The
        second wait has to be given only what the first one left over.
        """
        http_server = _UnacknowledgedHttpServer()
        instance = self._make_routes_server(
            http_server=http_server, server_thread="unstoppable"
        )
        accept_loop = instance.server_thread

        try:
            instance.stop(timeout=0.05)

            self.assertEqual(1, len(accept_loop.join_timeouts))
            self.assertLess(
                accept_loop.join_timeouts[0],
                0.05,
                "the join repeated a budget the shutdown request had already spent",
            )
        finally:
            http_server.release.set()

    def test_stop_does_not_wait_on_a_server_that_never_started(self):
        """A server whose accept loop never started must still be releasable."""
        instance = self._make_routes_server(server_thread="never-started")

        instance.stop()

        self.assertEqual(0, instance.server.shutdown_calls)
        self.assertEqual(1, instance.server.close_calls)

    def test_stop_is_safe_to_call_twice(self):
        """Deactivation may reach an already stopped server."""
        instance = self._make_routes_server()

        instance.stop()
        shutdown_calls = instance.server.shutdown_calls
        instance.stop()

        self.assertEqual(
            shutdown_calls,
            instance.server.shutdown_calls,
            "a second stop has no accept loop left to shut down",
        )

    def test_stop_does_not_write_to_stderr(self):
        """A failing stop must never reach the script output console."""
        instance = self._make_routes_server(
            http_server=_StubHttpServer(
                shutdown_error=OSError("bad file descriptor"),
                close_error=OSError("bad file descriptor"),
            )
        )
        recorder = _RecordingStream()
        original_stderr = sys.stderr
        sys.stderr = recorder
        try:
            instance.stop()
        finally:
            sys.stderr = original_stderr

        self.assertEqual([], recorder.writes)


class RoutesServerStartTests(unittest.TestCase):
    """Tests for the accept loop that RoutesServer.start owns."""

    def setUp(self):
        """Isolate the server module logger."""
        self.logger = _RecordingLogger()
        self._original_mlogger = routes_server.mlogger
        routes_server.mlogger = self.logger
        self._servers = []

    def tearDown(self):
        """Restore the server module logger."""
        for instance in self._servers:
            instance.stop(timeout=0.5)
        routes_server.mlogger = self._original_mlogger

    def _start_real_server(self):
        instance = routes_server.RoutesServer(host="127.0.0.1", port=0)
        self._servers.append(instance)
        return instance

    def test_a_live_server_runs_exactly_one_accept_loop(self):
        """A second start must not put a second accept loop on the same socket."""
        instance = self._start_real_server()

        first_thread = instance.server_thread
        instance.start()

        self.assertIs(first_thread, instance.server_thread)
        self.assertTrue(instance.is_running)

    def test_a_stopped_server_reports_itself_as_not_running(self):
        """A stopped server no longer reports a live accept loop."""
        instance = self._start_real_server()

        instance.stop()

        self.assertFalse(instance.is_running)

    def test_stop_releases_the_port_for_the_next_session(self):
        """The next session can bind the port the stopped server had."""
        instance = self._start_real_server()
        port = instance.server.server_address[1]

        instance.stop()

        replacement = routes_server.RoutesServer(host="127.0.0.1", port=port)
        self._servers.append(replacement)
        self.assertEqual(port, replacement.server.server_address[1])

    def test_request_threads_are_not_joined_on_close(self):
        """A request in flight during a reload must not hold the host."""
        self.assertTrue(routes_server.ThreadedHttpServer.daemon_threads)
        self.assertFalse(routes_server.ThreadedHttpServer.block_on_close)


class _EnvVarStore(object):
    """Stand-in for the session env var holding the active routes server."""

    def __init__(self, set_error=None):
        self.values = {}
        self.set_error = set_error

    def get(self, name):
        return self.values.get(name)

    def set(self, name, value):
        if self.set_error is not None:
            raise self.set_error
        if value is None:
            self.values.pop(name, None)
        else:
            self.values[name] = value


class _StubRoutesServer(object):
    """RoutesServer stand-in whose stop can be made to fail."""

    def __init__(self, stop_error=None, is_running=True):
        self.stop_error = stop_error
        self.is_running = is_running
        self.stop_calls = 0

    def stop(self):
        self.stop_calls += 1
        if self.stop_error is not None:
            raise self.stop_error

    def __str__(self):
        return "<stub routes server>"


class _StubServerInfo(object):
    """serverinfo.register() result stand-in."""

    server_host = "127.0.0.1"
    server_port = 21244


class _LifecycleTestCase(unittest.TestCase):
    """Base case that isolates the session env var and the serverinfo registry."""

    def setUp(self):
        """Swap in the recording logger, env var store and registry stubs."""
        self.logger = _RecordingLogger()
        self._original_mlogger = routes.mlogger
        routes.mlogger = self.logger
        self.env_vars = _EnvVarStore()
        self.unregister_calls = []
        self.register_calls = []
        self._original_get = envvars.get_pyrevit_env_var
        self._original_set = envvars.set_pyrevit_env_var
        self._original_register = serverinfo.register
        self._original_unregister = serverinfo.unregister
        envvars.get_pyrevit_env_var = self.env_vars.get
        envvars.set_pyrevit_env_var = self.env_vars.set
        serverinfo.register = self._register
        serverinfo.unregister = self._count_unregister

    def tearDown(self):
        """Restore the session env var access and the serverinfo registry."""
        routes.mlogger = self._original_mlogger
        envvars.get_pyrevit_env_var = self._original_get
        envvars.set_pyrevit_env_var = self._original_set
        serverinfo.register = self._original_register
        serverinfo.unregister = self._original_unregister

    def _count_unregister(self):
        self.unregister_calls.append(True)

    def _register(self):
        self.register_calls.append(True)
        return _StubServerInfo()

    def _activate(self, stub_server):
        self.env_vars.set(envvars.ROUTES_SERVER, stub_server)

    def _patch_routes_server_class(self, replacement):
        """Make activate_server build `replacement` instead of a real server."""
        original = routes_server.RoutesServer
        routes_server.RoutesServer = lambda host, port: replacement
        self.addCleanup(setattr, routes_server, "RoutesServer", original)
        return replacement


class DeactivateServerTests(_LifecycleTestCase):
    """Tests for routes.deactivate_server, the reload's teardown step."""

    def test_deactivation_stops_and_deregisters_the_server(self):
        """Deactivation stops the server and drops its registration."""
        stub_server = _StubRoutesServer()
        self._activate(stub_server)

        routes.deactivate_server()

        self.assertEqual(1, stub_server.stop_calls)
        self.assertIsNone(self.env_vars.get(envvars.ROUTES_SERVER))
        self.assertEqual(1, len(self.unregister_calls))

    def test_deactivation_clears_registration_even_when_stop_fails(self):
        """A dead server must not stay registered: the next activation would skip binding."""
        self._activate(_StubRoutesServer(stop_error=RuntimeError("socket is closed")))

        routes.deactivate_server()

        self.assertIsNone(self.env_vars.get(envvars.ROUTES_SERVER))
        self.assertEqual(1, len(self.unregister_calls))

    def test_deactivation_survives_a_failing_unregister(self):
        """A failed deregistration still clears the session env var."""
        self._activate(_StubRoutesServer())
        serverinfo.unregister = self._raise_unregister

        routes.deactivate_server()

        self.assertIsNone(self.env_vars.get(envvars.ROUTES_SERVER))

    def test_deactivation_deregisters_when_clearing_the_env_var_fails(self):
        """A failing env var write must not skip the deregistration.

        The deregistration is what keeps the next session from being handed this
        server, so it cannot be the step that an earlier failure takes out.
        """
        self._activate(_StubRoutesServer())
        self.env_vars.set_error = RuntimeError("the session is already gone")

        routes.deactivate_server()

        self.assertEqual(1, len(self.unregister_calls))
        self.assertTrue(self.logger.has_errors())

    @staticmethod
    def _raise_unregister():
        raise OSError("cannot delete the instance data file")

    def test_deactivation_with_no_active_server_does_nothing(self):
        """Deactivating with nothing active touches nothing."""
        routes.deactivate_server()

        self.assertEqual([], self.unregister_calls)

    def test_deactivation_does_not_write_to_stderr(self):
        """A failing deactivation must never reach the script output console."""
        self._activate(_StubRoutesServer(stop_error=RuntimeError("socket is closed")))
        recorder = _RecordingStream()
        original_stderr = sys.stderr
        sys.stderr = recorder
        try:
            routes.deactivate_server()
        finally:
            sys.stderr = original_stderr

        self.assertEqual([], recorder.writes)

    def test_a_failed_stop_is_reported(self):
        """A stop that failed during a reload has to be visible."""
        self._activate(_StubRoutesServer(stop_error=RuntimeError("socket is closed")))

        routes.deactivate_server()

        self.assertTrue(
            self.logger.has_errors(),
            "a stop that failed during a reload has to be visible",
        )


class ActivateServerTests(_LifecycleTestCase):
    """Tests for routes.activate_server, the reload's last step."""

    def test_activation_hands_back_a_server_that_is_already_active(self):
        """Activating twice in one session reuses the running server."""
        stub_server = _StubRoutesServer()
        self._activate(stub_server)

        self.assertIs(stub_server, routes.activate_server())
        self.assertEqual(0, stub_server.stop_calls)

    def test_activation_replaces_a_server_whose_accept_loop_exited(self):
        """A registered server that no longer accepts is torn down, not handed back.

        Handing it back is the dead registration #3473 was reported for, reached
        from the other end: the server is in the env var but nothing is listening.
        """
        dead_server = _StubRoutesServer(is_running=False)
        replacement = self._patch_routes_server_class(_StubRoutesServer())
        self._activate(dead_server)

        self.assertIs(replacement, routes.activate_server())
        self.assertEqual(1, dead_server.stop_calls)
        self.assertEqual(1, len(self.register_calls))
        self.assertIs(replacement, self.env_vars.get(envvars.ROUTES_SERVER))

    def test_init_stops_the_active_server_before_activating_again(self):
        """Every session load still stops the previous server."""
        stub_server = _StubRoutesServer()
        self._activate(stub_server)

        routes.init()

        self.assertEqual(1, stub_server.stop_calls)
        self.assertIsNone(self.env_vars.get(envvars.ROUTES_SERVER))

    def test_a_failed_activation_is_reported(self):
        """A server that cannot bind the port is reported."""
        serverinfo.register = self._raise_register

        self.assertIsNone(routes.activate_server())

        self.assertTrue(self.logger.has_errors())
        self.assertEqual(1, len(self.unregister_calls))

    def test_a_failed_activation_survives_a_failing_unregister(self):
        """A failed activation reports both failures instead of raising the second."""
        serverinfo.register = self._raise_register
        serverinfo.unregister = self._raise_unregister

        self.assertIsNone(routes.activate_server())

        self.assertTrue(self.logger.has_errors())

    @staticmethod
    def _raise_register():
        raise OSError("cannot bind the routes port")

    @staticmethod
    def _raise_unregister():
        raise OSError("cannot delete the instance data file")
