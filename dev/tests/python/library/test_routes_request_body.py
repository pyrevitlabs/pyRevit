"""Check the Routes server decodes a JSON request body (regression for #4394)."""

import importlib.util
import io
import json
import logging
from pathlib import Path
import sys
import types
import unittest
from unittest import mock
from urllib.parse import urlparse

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

SERVER_DIR = Path(__file__).resolve().parents[4] / "pyrevitlib/pyrevit/routes/server"


def _module(name, **attributes):
    module = types.ModuleType(name)
    module.__dict__.update(attributes)
    return module


def _load(name, filename):
    spec = importlib.util.spec_from_file_location(name, str(SERVER_DIR / filename))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def _loads_str_only(text):
    """Parse JSON as IronPython 3.4 does: bytes are refused."""
    if not isinstance(text, str):
        raise TypeError("the JSON object must be str, not 'bytes'")
    return json.loads(text)


def _load_server():
    base = _load("routes_base_under_test", "base.py")
    stubs = {
        "pyrevit": _module("pyrevit"),
        "pyrevit.api": _module("pyrevit.api", UI=None),
        "pyrevit.coreutils": _module("pyrevit.coreutils", get_exception_message=str),
        "pyrevit.coreutils.logger": _module(
            "pyrevit.coreutils.logger", get_logger=logging.getLogger
        ),
        "pyrevit.compat": _module(
            "pyrevit.compat", PY2=False, PY3=True, urlparse=urlparse
        ),
        "pyrevit.routes": _module("pyrevit.routes"),
        "pyrevit.routes.server": _module(
            "pyrevit.routes.server",
            base=base,
            exceptions=None,
            handler=None,
            router=types.SimpleNamespace(extract_route_params=lambda *args: []),
        ),
    }
    with mock.patch.dict(sys.modules, stubs):
        server = _load("routes_server_under_test", "server.py")
    server.json = types.SimpleNamespace(loads=_loads_str_only)
    return server


@pytest.mark.regression
class RequestBodyTests(unittest.TestCase):
    """The request data a route handler receives for a request body."""

    @classmethod
    def setUpClass(cls):
        """Load the shipped server module once."""
        cls.server = _load_server()

    def _data(self, body, content_type="application/json"):
        request_handler = self.server.HttpRequestHandler.__new__(
            self.server.HttpRequestHandler
        )
        request_handler.rfile = io.BytesIO(body)
        request_handler.headers = {
            "content-length": str(len(body)),
            "content-type": content_type,
        }
        route = types.SimpleNamespace(pattern="/rooms")
        return request_handler._prepare_request(route, "/rooms", "POST").data

    def test_json_body_is_parsed(self):
        """Parse a JSON body with a json module that only takes str."""
        self.assertEqual({"count": 2}, self._data(b'{"count": 2}'))

    def test_json_body_is_read_as_utf8(self):
        """Keep text outside ASCII intact."""
        self.assertEqual(
            {"name": "Caf\u00e9"},
            self._data(
                '{"name": "Caf\u00e9"}'.encode("utf-8"),
                "application/json; charset=utf-8",
            ),
        )

    def test_json_body_may_start_with_a_byte_order_mark(self):
        """Accept the byte order mark some clients write."""
        self.assertEqual({"count": 2}, self._data(b'\xef\xbb\xbf{"count": 2}'))

    def test_other_bodies_stay_bytes(self):
        """Hand a body that is not JSON to the handler untouched."""
        self.assertEqual(b"\xff\x00", self._data(b"\xff\x00", "image/png"))


if __name__ == "__main__":
    unittest.main()
