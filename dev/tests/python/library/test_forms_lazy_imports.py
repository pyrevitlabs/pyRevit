"""Keep ``import pyrevit.forms`` from loading modules only a few calls need."""

import ast
import importlib.util
from pathlib import Path
import sys
from types import ModuleType
import unittest
from unittest import mock


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

PYREVITLIB = Path(__file__).resolve().parents[4] / "pyrevitlib"
FORMS = PYREVITLIB / "pyrevit" / "forms"
DEFERRED = ("webbrowser", "pyrevit.coreutils.colors")


def _load_time_nodes(node):
    yield node
    for child in ast.iter_child_nodes(node):
        if not isinstance(child, (ast.FunctionDef, ast.Lambda)):
            yield from _load_time_nodes(child)


def _package(path):
    return ".".join(path.parent.relative_to(PYREVITLIB).parts)


def _imported_names(source, package):
    for node in _load_time_nodes(ast.parse(source)):
        if isinstance(node, ast.Import):
            for alias in node.names:
                yield alias.name
        elif isinstance(node, ast.ImportFrom):
            module = importlib.util.resolve_name(
                "." * node.level + (node.module or ""), package
            )
            yield module
            for alias in node.names:
                yield module + "." + alias.name


def _lazy_module_class():
    tree = ast.parse((PYREVITLIB / "pyrevit" / "compat.py").read_text("utf-8"))
    tree.body = [n for n in tree.body if getattr(n, "name", None) == "_LazyModule"]
    scope = {}
    exec(compile(tree, "compat.py", "exec"), scope)
    return scope["_LazyModule"]


def _declared_stand_ins():
    tree = ast.parse((FORMS / "_common.py").read_text(encoding="utf-8"))
    return {
        node.targets[0].id: node.value.args[0].value
        for node in tree.body
        if isinstance(node, ast.Assign)
        and isinstance(node.value, ast.Call)
        and getattr(node.value.func, "id", None) == "_LazyModule"
    }


class FormsLazyImportTests(unittest.TestCase):
    """``forms.webbrowser`` and ``forms.colors`` load on first use."""

    def test_forms_sources_do_not_import_them_at_load(self):
        """The ``pyrevit.forms`` sources import neither outside a function.

        Modules those sources pull in from elsewhere are not followed.
        """
        found = [
            "{} imports {}".format(path.relative_to(FORMS), name)
            for path in FORMS.rglob("*.py")
            for name in _imported_names(
                path.read_text(encoding="utf-8-sig"), _package(path)
            )
            if name in DEFERRED
        ]
        self.assertEqual([], found)

    def test_stand_ins_load_the_leaf_module_on_first_use(self):
        """A dotted name resolves to the submodule, not the top package."""
        patcher = mock.patch.dict(sys.modules)
        patcher.start()
        self.addCleanup(patcher.stop)
        for name in DEFERRED:
            sys.modules.pop(name, None)
        sys.modules["pyrevit"] = ModuleType("pyrevit")
        sys.modules["pyrevit"].__path__ = []
        coreutils = ModuleType("pyrevit.coreutils")
        coreutils.__path__ = [str(PYREVITLIB / "pyrevit" / "coreutils")]
        sys.modules["pyrevit.coreutils"] = coreutils
        declared = _declared_stand_ins()
        self.assertEqual(set(DEFERRED), set(declared.values()))
        lazy_module = _lazy_module_class()

        stand_ins = {name: lazy_module(target) for name, target in declared.items()}

        self.assertFalse(set(DEFERRED) & set(sys.modules))
        self.assertTrue(callable(stand_ins["webbrowser"].open_new_tab))
        self.assertIn("black", stand_ins["colors"].COLORS)


if __name__ == "__main__":
    unittest.main()
