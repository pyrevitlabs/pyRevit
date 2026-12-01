"""Check that pyrevit.compat's IronPython imports cannot loop back into pyrevit.

On IronPython ``pyrevit.compat`` imports ``pyrevit.netrequests`` while the
``pyrevit`` package is still loading, so nothing reachable from that import at
module level may need ``HOST_APP`` (regression for #4182).
"""

import ast
from pathlib import Path
import unittest

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

PYREVITLIB = Path(__file__).resolve().parents[4] / "pyrevitlib"
LOADING_MODULES = {"pyrevit", "pyrevit.compat"}


def _module_file(name):
    base = PYREVITLIB.joinpath(*name.split("."))
    for candidate in (base.with_suffix(".py"), base / "__init__.py"):
        if candidate.is_file():
            return candidate
    return None


def _module_level_nodes(body):
    for node in body:
        if isinstance(node, (ast.FunctionDef, ast.AsyncFunctionDef)):
            continue
        yield node
        for field in ("body", "orelse", "handlers", "finalbody"):
            children = getattr(node, field, None)
            if children:
                yield from _module_level_nodes(children)


def _imports(path):
    tree = ast.parse(path.read_text(encoding="utf-8"))
    for node in _module_level_nodes(tree.body):
        if isinstance(node, ast.Import):
            for alias in node.names:
                yield alias.name, []
        elif isinstance(node, ast.ImportFrom) and node.module and not node.level:
            yield node.module, [alias.name for alias in node.names]


def _pyrevit_modules_imported_by(path):
    for module, names in _imports(path):
        if module.split(".")[0] != "pyrevit":
            continue
        targets = {module}
        targets.update(
            "{}.{}".format(module, name)
            for name in names
            if _module_file("{}.{}".format(module, name))
        )
        for target in targets:
            parts = target.split(".")
            for end in range(2, len(parts) + 1):
                yield ".".join(parts[:end])


def _ironpython_roots():
    tree = ast.parse((PYREVITLIB / "pyrevit" / "compat.py").read_text("utf-8"))
    roots = set()
    for node in tree.body:
        if isinstance(node, ast.If) and getattr(node.test, "id", "") == "IRONPY":
            for child in _module_level_nodes(node.body):
                if isinstance(child, ast.Import):
                    roots.update(a.name for a in child.names)
                elif isinstance(child, ast.ImportFrom) and child.module:
                    roots.add(child.module)
    return roots


def _closure(roots):
    seen = set()
    pending = [r for r in roots if r not in LOADING_MODULES]
    while pending:
        name = pending.pop()
        path = _module_file(name)
        if name in seen or name in LOADING_MODULES or path is None:
            continue
        seen.add(name)
        pending.extend(_pyrevit_modules_imported_by(path))
    return seen


def _imports_host_app(path):
    return any(
        module == "pyrevit" and "HOST_APP" in names for module, names in _imports(path)
    )


@pytest.mark.regression
class IronPythonImportLoopTests(unittest.TestCase):
    def test_compat_imports_netrequests_on_ironpython(self):
        self.assertIn("pyrevit.netrequests", _ironpython_roots())

    def test_closure_does_not_include_coreutils(self):
        closure = _closure(_ironpython_roots())
        self.assertFalse(
            [name for name in closure if name.startswith("pyrevit.coreutils")],
            sorted(closure),
        )

    def test_closure_has_no_module_level_host_app_import(self):
        offenders = [
            name
            for name in _closure(_ironpython_roots())
            if _imports_host_app(_module_file(name))
        ]
        self.assertEqual(offenders, [])


if __name__ == "__main__":
    unittest.main()
