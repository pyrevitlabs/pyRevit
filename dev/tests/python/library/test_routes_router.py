"""Tests for typed route parameters in the routes server router.

The router is loaded by path rather than imported, because importing anything under
`pyrevit` pulls in .NET and needs a Revit host. Its three pyrevit dependencies
(`envvars`, the logger and the request handler) are served through stub modules, so
these tests exercise the shipped matching and casting code.
"""

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"


import ast
import importlib.util
import logging
import os
import sys
import types
import unittest
import uuid
from pathlib import Path
from unittest import mock

import pytest

REPO_ROOT = str(Path(__file__).resolve().parents[4])
ROUTER_PATH = os.path.join(
    REPO_ROOT, "pyrevitlib", "pyrevit", "routes", "server", "router.py"
)
HANDLER_PATH = os.path.join(
    REPO_ROOT, "pyrevitlib", "pyrevit", "routes", "server", "handler.py"
)
MARKER = "PYREVIT_TEST_ROUTE_SEGMENT_EVALUATED"


def _shipped_reserved_var_names():
    with open(HANDLER_PATH, encoding="utf-8") as handler_file:
        tree = ast.parse(handler_file.read())
    constants = {}
    reserved = []
    for node in tree.body:
        if not isinstance(node, ast.Assign) or len(node.targets) != 1:
            continue
        name = node.targets[0].id if isinstance(node.targets[0], ast.Name) else None
        if isinstance(node.value, ast.Constant):
            constants[name] = node.value.value
        elif name == "RESERVED_VAR_NAMES":
            reserved = [constants[item.id] for item in node.value.elts]
    return reserved


def _stub_modules():
    envvars = types.ModuleType("pyrevit.coreutils.envvars")
    envvars.ROUTES_ROUTES = "ROUTES_ROUTES"
    envvars.get_pyrevit_env_var = lambda name: None
    envvars.set_pyrevit_env_var = lambda name, value: None

    logger = types.ModuleType("pyrevit.coreutils.logger")
    logger.get_logger = logging.getLogger

    coreutils = types.ModuleType("pyrevit.coreutils")
    coreutils.envvars = envvars
    coreutils.logger = logger

    handler = types.ModuleType("pyrevit.routes.server.handler")
    handler.RESERVED_VAR_NAMES = _shipped_reserved_var_names()

    server = types.ModuleType("pyrevit.routes.server")
    server.handler = handler

    return {
        "pyrevit": types.ModuleType("pyrevit"),
        "pyrevit.coreutils": coreutils,
        "pyrevit.coreutils.envvars": envvars,
        "pyrevit.coreutils.logger": logger,
        "pyrevit.routes": types.ModuleType("pyrevit.routes"),
        "pyrevit.routes.server": server,
        "pyrevit.routes.server.handler": handler,
    }


def _load_router():
    spec = importlib.util.spec_from_file_location(
        "routes_router_under_test", ROUTER_PATH
    )
    module = importlib.util.module_from_spec(spec)
    with mock.patch.dict(sys.modules, _stub_modules()):
        spec.loader.exec_module(module)
    return module


router = _load_router()


def _route(pattern, method="GET"):
    return router.Route(pattern=pattern, method=method)


def _params(pattern, path):
    return {
        param.key: param.value for param in router.extract_route_params(pattern, path)
    }


class TypedParameterMatchTests(unittest.TestCase):
    def test_int_parameter_matches_digits_and_yields_an_int(self):
        pattern = "/sisters/<int:version>"
        self.assertTrue(router.route_match(_route(pattern), "/sisters/2026", "GET"))
        self.assertEqual(_params(pattern, "/sisters/2026"), {"version": 2026})

    def test_int_parameter_rejects_text(self):
        self.assertFalse(
            router.route_match(
                _route("/sisters/<int:version>"), "/sisters/latest", "GET"
            )
        )

    def test_method_must_match(self):
        self.assertFalse(
            router.route_match(
                _route("/sisters/<int:version>"), "/sisters/2026", "POST"
            )
        )

    def test_float_and_double_parameters_yield_floats(self):
        self.assertEqual(
            _params("/scale/<float:factor>", "/scale/1.5"), {"factor": 1.5}
        )
        self.assertEqual(
            _params("/scale/<double:factor>", "/scale/2.25"), {"factor": 2.25}
        )
        self.assertTrue(
            router.route_match(_route("/scale/<double:factor>"), "/scale/2.25", "GET")
        )

    def test_float_and_double_parameters_reject_values_that_are_not_finite(self):
        for pattern in ("/scale/<float:factor>", "/scale/<double:factor>"):
            for text in ("nan", "NaN", "inf", "-inf", "Infinity", "1e999"):
                with self.subTest(pattern=pattern, text=text):
                    self.assertFalse(
                        router.route_match(_route(pattern), "/scale/" + text, "GET")
                    )

    def test_bool_parameter_accepts_true_false_one_and_zero(self):
        pattern = "/flag/<bool:state>"
        expected = {
            "true": True,
            "True": True,
            "1": True,
            "false": False,
            "FALSE": False,
            "0": False,
        }
        for text, value in expected.items():
            with self.subTest(text=text):
                self.assertTrue(
                    router.route_match(_route(pattern), "/flag/" + text, "GET")
                )
                self.assertIs(_params(pattern, "/flag/" + text)["state"], value)

    def test_bool_parameter_rejects_other_text(self):
        for text in ("yes", "2", "not True", ""):
            with self.subTest(text=text):
                self.assertFalse(
                    router.route_match(
                        _route("/flag/<bool:state>"), "/flag/" + text, "GET"
                    )
                )

    def test_uuid_parameter_matches_a_uuid_only(self):
        pattern = "/posts/<uuid:pid>"
        value = "661a4f7a-7377-11ea-9494-acde48001122"
        self.assertTrue(router.route_match(_route(pattern), "/posts/" + value, "GET"))
        self.assertEqual(_params(pattern, "/posts/" + value), {"pid": uuid.UUID(value)})
        self.assertFalse(router.route_match(_route(pattern), "/posts/12", "GET"))

    def test_several_typed_parameters_in_one_pattern(self):
        pattern = "/archive/<int:year>/<int:month>/<int:day>/posts/<int:pid>"
        path = "/archive/2026/12/4/posts/77"
        self.assertTrue(router.route_match(_route(pattern), path, "GET"))
        self.assertEqual(
            _params(pattern, path), {"year": 2026, "month": 12, "day": 4, "pid": 77}
        )

    def test_untyped_and_unknown_type_parameters_receive_the_raw_text(self):
        self.assertEqual(
            _params("/files/<name>", "/files/plan.rvt"), {"name": "plan.rvt"}
        )
        self.assertTrue(
            router.route_match(_route("/files/<text:name>"), "/files/plan.rvt", "GET")
        )
        self.assertEqual(
            _params("/files/<text:name>", "/files/plan.rvt"), {"name": "plan.rvt"}
        )


@pytest.mark.regression
class PathValuesAreNeverEvaluatedTests(unittest.TestCase):
    """#4363: a typed path segment is parsed, never evaluated."""

    EXPRESSIONS = (
        "__import__('os').environ.__setitem__('%s','1')" % MARKER,
        "__import__('os').getpid()",
        "1+1",
        "int('7')",
        "7)or(1",
        "True",
    )

    def test_an_expression_in_a_typed_segment_does_not_match_and_does_not_run(self):
        patterns = (
            "/sisters/<int:version>",
            "/scale/<float:factor>",
            "/scale/<double:factor>",
        )
        with mock.patch.dict(os.environ):
            os.environ.pop(MARKER, None)
            for pattern in patterns:
                prefix = pattern.split("<")[0]
                for expression in self.EXPRESSIONS:
                    with self.subTest(pattern=pattern, expression=expression):
                        path = prefix + expression
                        self.assertFalse(
                            router.route_match(_route(pattern), path, "GET")
                        )
                        router.extract_route_params(pattern, path)
                        self.assertNotIn(MARKER, os.environ)

    def test_a_bool_segment_is_matched_as_text_not_as_an_expression(self):
        with mock.patch.dict(os.environ):
            os.environ.pop(MARKER, None)
            for expression in self.EXPRESSIONS[:5]:
                with self.subTest(expression=expression):
                    path = "/flag/" + expression
                    self.assertFalse(
                        router.route_match(_route("/flag/<bool:state>"), path, "GET")
                    )
                    self.assertNotIn(MARKER, os.environ)

    def test_a_value_that_does_not_parse_is_passed_on_as_text(self):
        self.assertEqual(
            _params("/sisters/<int:version>", "/sisters/1+1"), {"version": "1+1"}
        )


class AddRouteValidationTests(unittest.TestCase):
    def _add(self, pattern):
        routes = {}
        with mock.patch.object(router, "get_routes", return_value=routes):
            router.add_route("test-api", pattern, "GET", lambda: None)
        return routes

    def test_a_pattern_using_a_reserved_name_is_logged_and_not_registered(self):
        with self.assertLogs("routes_router_under_test", level="ERROR") as logged:
            routes = self._add("/posts/<int:uiapp>")

        self.assertEqual(routes, {})
        self.assertIn(
            "Route pattern is invalid: /posts/<int:uiapp>", "\n".join(logged.output)
        )

    def test_the_shipped_reserved_names_include_the_handler_arguments(self):
        self.assertEqual(
            sorted(_shipped_reserved_var_names()), sorted(["request", "uiapp"])
        )

    def test_a_pattern_with_ordinary_names_is_registered(self):
        routes = self._add("/posts/<int:pid>")

        self.assertEqual(list(routes), [_route("/posts/<int:pid>")])


if __name__ == "__main__":
    unittest.main()
