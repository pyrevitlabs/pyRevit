"""Host-free tests of ``pyrevit._get_execution_scope_value`` frame recovery.

The function is extracted by AST because ``pyrevit/__init__`` needs the Revit host to import.
"""

import ast
from pathlib import Path
import sys
import types
import unittest
from unittest import mock

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

INIT = Path(__file__).resolve().parents[4] / "pyrevitlib" / "pyrevit" / "__init__.py"
NOT_SET = object()


def _load_function():
    tree = ast.parse(INIT.read_text(encoding="utf-8"))
    node = next(
        n
        for n in tree.body
        if isinstance(n, ast.FunctionDef) and n.name == "_get_execution_scope_value"
    )
    namespace = {"sys": sys, "_EXEC_PARAMS_NOT_SET": NOT_SET}
    exec(
        compile(ast.Module(body=[node], type_ignores=[]), str(INIT), "exec"), namespace
    )
    return namespace["_get_execution_scope_value"], namespace


class ExecutionScopeValueTests(unittest.TestCase):
    """The lookup walks script frames and degrades to the not-set marker."""

    @classmethod
    def setUpClass(cls):
        lookup, cls.namespace = _load_function()
        cls.lookup = staticmethod(lookup)

    def _call_from_script_scope(self, scope):
        code = compile(
            "def entry(lookup):\n    return lookup('__execid__')\n", "s", "exec"
        )
        exec(code, scope)
        return scope["entry"](self.lookup)

    def test_it_finds_the_value_in_the_calling_script_scope(self):
        """A script frame holding the runtime supplies the value."""
        scope = {"__scriptruntime__": object(), "__execid__": "abc"}
        self.assertEqual("abc", self._call_from_script_scope(scope))

    def test_it_returns_the_marker_outside_any_script_scope(self):
        """Without a script frame the not-set marker comes back."""
        self.assertIs(NOT_SET, self._call_from_script_scope({}))

    def test_it_ignores_a_frame_that_lacks_the_runtime_marker(self):
        """A frame holding the name but not the runtime is not a script scope."""
        self.assertIs(NOT_SET, self._call_from_script_scope({"__execid__": "abc"}))

    def test_it_returns_the_marker_when_frames_are_unavailable(self):
        """An engine without sys._getframe degrades to the marker."""
        fake_sys = types.SimpleNamespace()
        with mock.patch.dict(self.namespace, {"sys": fake_sys}):
            self.assertIs(NOT_SET, self.lookup("__execid__"))

    def test_it_returns_the_marker_when_the_stack_is_too_shallow(self):
        """A ValueError from sys._getframe degrades to the marker."""

        def shallow(depth):
            raise ValueError("call stack is not deep enough")

        fake_sys = types.SimpleNamespace(_getframe=shallow)
        with mock.patch.dict(self.namespace, {"sys": fake_sys}):
            self.assertIs(NOT_SET, self.lookup("__execid__"))


if __name__ == "__main__":
    unittest.main()
