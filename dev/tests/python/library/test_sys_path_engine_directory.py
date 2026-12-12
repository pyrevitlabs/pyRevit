"""Engine directory test must not depend on first-import sys.path state (#4390).

The runtime resets ``sys.path`` before every command, so the engine folder that
``add_to_sys_path`` added at the first ``import pyrevit`` is gone from the
second command on. ``EngineDirectoryTests`` now checks ``add_to_sys_path``
itself against a ``sys.path`` without the folder. The hosted test module needs
Revit, so its source is extracted and run here against the real helpers.
"""

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

import ast
import os.path as op
from pathlib import Path
import shutil
import sys
import tempfile
from types import SimpleNamespace
import unittest

import pytest


REPO = Path(__file__).resolve().parents[4]
PYREVIT_INIT = REPO / "pyrevitlib" / "pyrevit" / "__init__.py"
HOSTED_TEST = REPO / "pyrevitlib" / "pyrevit" / "unittests" / "test_sys_path.py"


def _nodes(path, names):
    tree = ast.parse(path.read_text(encoding="utf-8"))
    picked = []
    for node in tree.body:
        if isinstance(node, (ast.FunctionDef, ast.ClassDef)) and node.name in names:
            picked.append(node)
        elif isinstance(node, ast.Assign) and any(
            isinstance(t, ast.Name) and t.id in names for t in node.targets
        ):
            picked.append(node)
    return ast.Module(body=picked, type_ignores=[])


def _load(engines_dir):
    namespace = {"op": op, "sys": sys, "unittest": unittest, "basestring": str}
    exec(
        compile(
            _nodes(PYREVIT_INIT, {"_TEXT_TYPES", "_sys_path_key", "add_to_sys_path"}),
            str(PYREVIT_INIT),
            "exec",
        ),
        namespace,
    )
    namespace["pyrevit"] = SimpleNamespace(ENGINES_DIR=engines_dir)
    exec(
        compile(
            _nodes(HOSTED_TEST, {"_key", "_count", "EngineDirectoryTests"}),
            str(HOSTED_TEST),
            "exec",
        ),
        namespace,
    )
    return namespace


def _run(namespace, test_name):
    suite = unittest.TestSuite([namespace["EngineDirectoryTests"](test_name)])
    result = unittest.TestResult()
    suite.run(result)
    return result


@pytest.mark.regression
class EngineDirectoryIndependenceTests(unittest.TestCase):
    TEST = "test_engine_directory_is_on_sys_path_once"

    def setUp(self):
        self.engines_dir = tempfile.mkdtemp()
        self.snapshot = list(sys.path)
        self.addCleanup(shutil.rmtree, self.engines_dir, ignore_errors=True)
        self.addCleanup(self._restore_sys_path)

    def _restore_sys_path(self):
        sys.path[:] = self.snapshot

    def test_old_assertion_fails_after_the_per_command_reset(self):
        namespace = _load(self.engines_dir)
        sys.path[:] = [p for p in sys.path if p != self.engines_dir]
        self.assertEqual(0, len(namespace["_count"](sys.path, self.engines_dir)))

    def test_passes_after_the_per_command_reset(self):
        namespace = _load(self.engines_dir)
        sys.path[:] = [p for p in sys.path if p != self.engines_dir]
        result = _run(namespace, self.TEST)
        self.assertTrue(result.wasSuccessful(), result.failures + result.errors)
        self.assertEqual(1, result.testsRun)

    def test_passes_when_the_folder_is_already_on_sys_path(self):
        namespace = _load(self.engines_dir)
        sys.path.append(self.engines_dir)
        result = _run(namespace, self.TEST)
        self.assertTrue(result.wasSuccessful(), result.failures + result.errors)

    def test_restores_sys_path(self):
        namespace = _load(self.engines_dir)
        before = list(sys.path)
        _run(namespace, self.TEST)
        self.assertEqual(before, sys.path)

    def test_fails_if_add_to_sys_path_never_adds(self):
        namespace = _load(self.engines_dir)
        namespace["add_to_sys_path"] = lambda *paths: None
        self.assertFalse(_run(namespace, self.TEST).wasSuccessful())

    def test_fails_if_add_to_sys_path_adds_twice(self):
        namespace = _load(self.engines_dir)
        namespace["add_to_sys_path"] = lambda *paths: sys.path.extend(paths * 2)
        self.assertFalse(_run(namespace, self.TEST).wasSuccessful())
