"""Reference check of the symbols the CLI library parser must find in pyrevitlib.

``lookup_pyrevit_api`` indexes ``pyrevitlib`` with ``PyRevitLibraryParser.cs``,
a line scanner, so it can drift from what Python itself sees. This test reads
the real library sources with ``ast`` and asserts, under the parser's rules,
that the symbols from issue #4310 exist where the parser looks for them:
``HOST_APP`` behind the private ``_HostApplication`` class, the nested classes
of ``rpw.db.collector``, and the ``pyrevit.script``, ``pyrevit.interop`` and
``pyrevit.coreutils`` modules. It also checks that ``IndexedPaths`` in
``PyRevitLibraryIndex.cs`` covers those areas.

Scope: this does not execute the C# parser. The C# side is covered by
``LibraryIndexTests`` in ``dev/pyRevitLabs/tests/pyRevitCLI.Tests``.
"""

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Integration"


import ast
import os.path as op
import re
import unittest
from pathlib import Path


ROOT_DIR = Path(__file__).resolve().parents[4]
PYREVITLIB_DIR = ROOT_DIR / "pyrevitlib"
INDEX_SOURCE = ROOT_DIR / "dev/pyRevitLabs/pyRevitCLI/PyRevitLibraryIndex.cs"

REQUIRED_INDEXED_PATHS = (
    "pyrevit/__init__.py",
    "pyrevit/script.py",
    "pyrevit/interop",
    "pyrevit/coreutils",
)

BLOCK_FIELDS = ("body", "orelse", "finalbody", "handlers")


def _module_name(path):
    relative = path.relative_to(PYREVITLIB_DIR).with_suffix("")
    parts = list(relative.parts)
    if parts[-1] == "__init__":
        parts.pop()
    return ".".join(parts)


def _blocks(node):
    for field in BLOCK_FIELDS:
        for child in getattr(node, field, None) or []:
            yield child


def _assigned_names(node):
    targets = node.targets if isinstance(node, ast.Assign) else [node.target]
    return [target.id for target in targets if isinstance(target, ast.Name)]


def _class_members(node, owner):
    """Public symbols of a class body, nested classes included."""
    symbols = set()
    for child in _flatten(node.body):
        if isinstance(child, (ast.FunctionDef, ast.AsyncFunctionDef)):
            if not child.name.startswith("_"):
                symbols.add(f"{owner}.{child.name}")
        elif isinstance(child, ast.ClassDef) and not child.name.startswith("_"):
            symbols.add(f"{owner}.{child.name}")
            symbols |= _class_members(child, f"{owner}.{child.name}")
    return symbols


def _flatten(body):
    """Statements of a body, looking through if, try, with and loop blocks."""
    for node in body:
        if isinstance(
            node,
            (ast.If, ast.Try, ast.With, ast.For, ast.While, ast.ExceptHandler),
        ):
            yield from _flatten(list(_blocks(node)))
        else:
            yield node


def public_symbols(path):
    """Public dotted symbols of one module, as the parser must report them.

    Module-level functions, classes, nested classes, methods and assignments are
    included wherever they sit outside a function body. An assignment
    ``NAME = _Private(...)`` of a class defined in the same file also exposes
    that class's public members under ``NAME``.
    """
    tree = ast.parse(path.read_text(encoding="utf-8-sig"), filename=str(path))
    symbols = set()
    private_members = {}
    for node in _flatten(tree.body):
        if isinstance(node, (ast.FunctionDef, ast.AsyncFunctionDef)):
            if not node.name.startswith("_"):
                symbols.add(node.name)
        elif isinstance(node, ast.ClassDef):
            members = _class_members(node, node.name)
            if node.name.startswith("_"):
                private_members[node.name] = members
            else:
                symbols.add(node.name)
                symbols |= members
        elif isinstance(node, (ast.Assign, ast.AnnAssign)):
            for name in _assigned_names(node):
                if name.startswith("_"):
                    continue
                symbols.add(name)
                value = node.value
                if (
                    isinstance(value, ast.Call)
                    and isinstance(value.func, ast.Name)
                    and value.func.id in private_members
                ):
                    prefix = value.func.id
                    symbols |= {
                        name + member[len(prefix) :]
                        for member in private_members[prefix]
                    }
    return symbols


def library_symbols(relative):
    """Map ``module -> public symbols`` for a file or folder below pyrevitlib."""
    target = PYREVITLIB_DIR / relative
    files = [target] if target.is_file() else sorted(target.rglob("*.py"))
    return {_module_name(path): public_symbols(path) for path in files}


def indexed_paths():
    source = INDEX_SOURCE.read_text(encoding="utf-8")
    block = re.search(r"IndexedPaths\s*=\s*\{(?P<body>.*?)\};", source, re.DOTALL)
    return re.findall(r'"([^"]+)"', block.group("body"))


class IndexedPathsTests(unittest.TestCase):
    """The CLI index covers the areas issue #4310 reported as missing."""

    def test_required_areas_are_indexed(self):
        paths = indexed_paths()
        for required in REQUIRED_INDEXED_PATHS:
            self.assertIn(required, paths)

    def test_every_indexed_path_exists(self):
        for relative in indexed_paths():
            self.assertTrue(
                op.exists(PYREVITLIB_DIR / relative),
                f"IndexedPaths entry {relative} is not in pyrevitlib",
            )


class KeyLibrarySymbolTests(unittest.TestCase):
    """Symbols the parser used to miss exist in the real sources."""

    def test_host_app_is_a_module_level_instance_of_a_private_class(self):
        symbols = library_symbols("pyrevit/__init__.py")["pyrevit"]

        self.assertIn("HOST_APP", symbols)
        self.assertNotIn("_HostApplication", symbols)
        for member in ("version", "post_command", "is_newer_than", "doc"):
            self.assertIn(f"HOST_APP.{member}", symbols)

    def test_collector_nested_classes_are_owned_by_their_outer_class(self):
        symbols = library_symbols("rpw/db/collector.py")["rpw.db.collector"]

        nested = {
            symbol
            for symbol in symbols
            if symbol.startswith("FilterClasses.") and symbol.count(".") == 1
        }
        self.assertGreaterEqual(len(nested), 16)
        self.assertIn("FilterClasses.WhereFilter", nested)
        self.assertIn("FilterClasses.WhereFilter.apply", symbols)

    def test_script_interop_and_coreutils_modules_have_public_symbols(self):
        script = library_symbols("pyrevit/script.py")
        self.assertTrue(script["pyrevit.script"])

        interop = library_symbols("pyrevit/interop")
        for module in ("adc", "bbx", "ifc", "pts", "stl", "xl"):
            self.assertTrue(interop[f"pyrevit.interop.{module}"], module)

        coreutils = library_symbols("pyrevit/coreutils")
        self.assertIn("kill_tasks", coreutils["pyrevit.coreutils"])
        self.assertIn("Timer.restart", coreutils["pyrevit.coreutils"])
        self.assertIn("get_credential", coreutils["pyrevit.coreutils.credentials"])

    def test_indexed_paths_hold_far_more_than_the_original_selection(self):
        total = sum(
            len(symbols)
            for relative in indexed_paths()
            for symbols in library_symbols(relative).values()
        )

        self.assertGreater(total, 2000)


if __name__ == "__main__":
    unittest.main()
