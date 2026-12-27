"""Check the Routes server posts handler results to a callback URL (#4563)."""

from http.server import BaseHTTPRequestHandler, HTTPServer
import importlib.util
import json
import logging
import os
from pathlib import Path
import sys
import threading
import types
import unittest
from unittest import mock

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Integration"

PYREVIT_DIR = Path(__file__).resolve().parents[4] / "pyrevitlib/pyrevit"


def _module(name, **attributes):
    module = types.ModuleType(name)
    module.__dict__.update(attributes)
    return module


def _load(name, filename):
    spec = importlib.util.spec_from_file_location(name, str(PYREVIT_DIR / filename))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def _load_handler():
    version = types.SimpleNamespace(Major=8)
    stubs = {
        "System": _module("System", Environment=types.SimpleNamespace(Version=version)),
        "requests": _module("requests"),
        "winreg": _module("winreg"),
        "pyrevit": _module("pyrevit"),
        "pyrevit.api": _module(
            "pyrevit.api", UI=types.SimpleNamespace(IExternalEventHandler=object)
        ),
        "pyrevit.coreutils": _module("pyrevit.coreutils", moduleutils=None),
        "pyrevit.coreutils.logger": _module(
            "pyrevit.coreutils.logger", get_logger=logging.getLogger
        ),
        "pyrevit.routes": _module("pyrevit.routes"),
    }
    with mock.patch.dict(sys.modules, stubs):
        sys.modules["pyrevit.compat"] = _load("compat_under_test", "compat.py")
        base = _load("routes_base_under_test", "routes/server/base.py")
        sys.modules["pyrevit.routes.server"] = _module(
            "pyrevit.routes.server", base=base, exceptions=None
        )
        return _load("routes_handler_under_test", "routes/server/handler.py")


class _CallbackListener(BaseHTTPRequestHandler):
    def _record(self):
        length = int(self.headers.get("Content-Length") or 0)
        self.server.received.append(
            (self.command, self.headers["Content-Type"], self.rfile.read(length))
        )
        self.send_response(200)
        self.end_headers()

    do_GET = do_POST = _record

    def log_message(self, *args):
        pass


@pytest.mark.regression
class CallbackDeliveryTests(unittest.TestCase):
    """The request a callback URL receives, over a real local connection."""

    @classmethod
    def setUpClass(cls):
        """Load the shipped handler and compat modules once."""
        cls.handler = _load_handler()

    def setUp(self):
        """Start a listener for the callback, reached without a proxy."""
        environment = mock.patch.dict(os.environ, {"no_proxy": "127.0.0.1"})
        environment.start()
        self.addCleanup(environment.stop)
        self.listener = HTTPServer(("127.0.0.1", 0), _CallbackListener)
        self.listener.received = []
        thread = threading.Thread(target=self.listener.serve_forever, daemon=True)
        thread.start()
        self.addCleanup(self.listener.server_close)
        self.addCleanup(thread.join, 5)
        self.addCleanup(self.listener.shutdown)
        self.url = "http://127.0.0.1:{}/".format(self.listener.server_port)

    def test_result_is_posted_as_json(self):
        """The handler result arrives as a JSON POST body."""
        self.handler.RequestHandler.make_callback(self.url, {"name": "Büro"})
        ((method, content_type, body),) = self.listener.received
        self.assertEqual(("POST", "application/json"), (method, content_type))
        self.assertEqual({"name": "Büro"}, json.loads(body))

    def test_result_without_data_is_still_a_post(self):
        """A handler that returns nothing sends an empty POST."""
        self.handler.RequestHandler.make_callback(self.url, None)
        ((method, _, body),) = self.listener.received
        self.assertEqual(("POST", b""), (method, body))

    def test_slow_receiver_does_not_hold_the_queue(self):
        """Execute returns to Revit while a callback is still being delivered."""
        dispatcher = self.handler.RequestHandler()
        dispatcher.prepare_handler_kwargs = lambda *args, **kwargs: {}
        release = threading.Event()
        self.addCleanup(release.set)
        delivered = threading.Event()

        def callback(url, response):
            release.wait(5)
            delivered.set()

        dispatcher.make_callback = callback
        request = types.SimpleNamespace(callback_url=self.url)
        item = self.handler.RequestWorkItem(request, lambda: "result")
        dispatcher.enqueue(item)
        dispatcher.Execute(None)
        self.assertEqual("result", item.response)
        self.assertFalse(delivered.is_set())
        release.set()
        self.assertTrue(delivered.wait(5))
