"""Keep ``import pyrevit.forms`` from loading modules only a few calls need."""

import ast
import importlib.util
from pathlib import Path
import unittest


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


class FormsLazyImportTests(unittest.TestCase):
    """``webbrowser`` and ``colors`` load only in the calls that use them."""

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


if __name__ == "__main__":
    unittest.main()
