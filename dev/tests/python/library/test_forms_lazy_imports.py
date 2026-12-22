"""Keep ``import pyrevit.forms`` from loading modules only a few calls need."""

import ast
import copy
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


def _imported_names(path):
    for node in _load_time_nodes(ast.parse(path.read_text(encoding="utf-8-sig"))):
        if isinstance(node, ast.Import):
            for alias in node.names:
                yield alias.name
        elif isinstance(node, ast.ImportFrom) and not node.level:
            yield node.module
            for alias in node.names:
                yield node.module + "." + alias.name


class FormsLazyImportTests(unittest.TestCase):
    """``forms.webbrowser`` and ``forms.colors`` load on first use."""

    def setUp(self):
        """Load ``_lazy`` with both deferred modules not yet imported."""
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
        spec = importlib.util.spec_from_file_location("forms_lazy", FORMS / "_lazy.py")
        self.lazy = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(self.lazy)

    def test_forms_modules_do_not_import_them_at_load(self):
        """No ``pyrevit.forms`` module imports either one outside a function."""
        found = [
            "{} imports {}".format(path.relative_to(FORMS), name)
            for path in FORMS.rglob("*.py")
            for name in _imported_names(path)
            if name in DEFERRED
        ]
        self.assertEqual([], found)

    def test_modules_load_on_first_attribute_access(self):
        """Creating the stand-ins imports nothing; using them does."""
        self.assertFalse(set(DEFERRED) & set(sys.modules))
        self.assertTrue(callable(self.lazy.webbrowser.open_new_tab))
        self.assertIn("black", self.lazy.colors.COLORS)
        self.assertLessEqual(set(DEFERRED), set(sys.modules))

    def test_dir_lists_the_real_module(self):
        """Inspecting a stand-in shows what the module offers."""
        self.assertIn("open_new_tab", dir(self.lazy.webbrowser))

    def test_copies_do_not_recurse(self):
        """``copy`` probes attributes on an instance that skipped ``__init__``."""
        for clone in (copy.copy, copy.deepcopy):
            self.assertTrue(callable(clone(self.lazy.webbrowser).open_new_tab))


if __name__ == "__main__":
    unittest.main()
