"""Keep the heavy pyrevit imports out of the session-load selfinit scripts (#4334).

Every smartbutton `__selfinit__` runs while the ribbon is built, in an engine
that imports pyrevitlib from scratch. A module-level import of `pyrevit.forms`
there, directly or through a bundle or extension lib module, is paid on every
session even though forms are only needed once the button is clicked.

The loader executes a smartbutton script in a scope whose `__name__` is not
`__main__` (checked against the IronPython 2.7 engine), so the click-only
`if __name__ == "__main__":` block is skipped and its imports do not count.
Imports inside `__selfinit__` itself count, since it runs at load.
The scan follows imports into the bundle, the extension `lib` folder and
pyrevitlib, including parent package `__init__` files. Limits: it is static
and only sees module-level imports and those in the `__selfinit__` body,
not in helpers it calls; `pyrevit.revit` importing `pyrevit.revit.valuecodec`
eagerly is a library cost, not checked here. Discovery covers only the
pyRevitCore and pyRevitTools extensions and `script.py` files that define
`__selfinit__`.
"""

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

import ast
import functools
import subprocess
import sys
from pathlib import Path

import pytest


ROOT = Path(__file__).resolve().parents[4]
EXTENSIONS = (
    ROOT / "extensions/pyRevitCore.extension",
    ROOT / "extensions/pyRevitTools.extension",
)
HEAVY = ("pyrevit.forms",)
PYREVITLIB = ROOT / "pyrevitlib"


@functools.lru_cache(maxsize=None)
def _parse(path):
    return ast.parse(path.read_text(encoding="utf-8-sig"))


def _is_heavy(name):
    return any(name == heavy or name.startswith(heavy + ".") for heavy in HEAVY)


def _selfinit_scripts():
    scripts = []
    for extension in EXTENSIONS:
        for script in sorted(extension.rglob("script.py")):
            if "def __selfinit__" in script.read_text(encoding="utf-8-sig"):
                scripts.append(script)
    return scripts


def _is_main_guard(node):
    test = node.test
    return (
        isinstance(test, ast.Compare)
        and isinstance(test.left, ast.Name)
        and test.left.id == "__name__"
    )


def _load_time_statements(body):
    for node in body:
        if isinstance(node, ast.FunctionDef) and node.name == "__selfinit__":
            yield from _load_time_statements(node.body)
            continue
        if isinstance(node, (ast.FunctionDef, ast.AsyncFunctionDef, ast.ClassDef)):
            continue
        yield node
        for field in ("body", "orelse", "finalbody"):
            if field == "body" and isinstance(node, ast.If) and _is_main_guard(node):
                continue
            children = getattr(node, field, None)
            if isinstance(children, list):
                yield from _load_time_statements(children)
        for handler in getattr(node, "handlers", []):
            yield from _load_time_statements(handler.body)


def _module_level_imports(tree):
    for node in _load_time_statements(tree.body):
        if isinstance(node, ast.Import):
            for alias in node.names:
                yield alias.name
        elif isinstance(node, ast.ImportFrom) and node.module and not node.level:
            yield node.module
            for alias in node.names:
                yield node.module + "." + alias.name


@functools.lru_cache(maxsize=None)
def _local_modules(name, search_dirs):
    parts = name.split(".")
    for directory in search_dirs:
        for end in range(len(parts), 0, -1):
            base = directory.joinpath(*parts[:end])
            for candidate in (base.with_suffix(".py"), base / "__init__.py"):
                if candidate.is_file():
                    packages = [
                        directory.joinpath(*parts[:size], "__init__.py")
                        for size in range(1, end)
                    ]
                    return [pkg for pkg in packages if pkg.is_file()] + [candidate]
    return []


@functools.lru_cache(maxsize=None)
def _file_imports(path):
    return tuple(_module_level_imports(_parse(path)))


def _heavy_imports(path, search_dirs, seen):
    if path in seen:
        return []
    seen.add(path)
    found = []
    for name in _file_imports(path):
        if _is_heavy(name):
            found.append("%s imports %s" % (path.name, name))
            continue
        for local in _local_modules(name, search_dirs):
            found.extend(_heavy_imports(local, search_dirs, seen))
    return found


def _search_dirs(script):
    extension = next(e for e in EXTENSIONS if e in script.parents)
    return (script.parent, extension / "lib", PYREVITLIB)


def test_selfinit_scripts_are_discovered():
    names = {script.parent.name for script in _selfinit_scripts()}
    assert {"Extensions.smartbutton", "Settings.smartbutton"} <= names
    assert "Update.smartbutton" in names


@pytest.mark.parametrize(
    "script", _selfinit_scripts(), ids=lambda path: path.parent.name
)
def test_selfinit_script_does_not_import_heavy_modules_at_load(script):
    found = _heavy_imports(script, _search_dirs(script), set())
    assert not found, found


WINDOW_MODULES = (
    ROOT
    / "extensions/pyRevitCore.extension/pyRevit.tab/pyRevit.panel"
    / "Settings.smartbutton/settings_ui.py",
    ROOT
    / "extensions/pyRevitCore.extension/pyRevit.tab/pyRevit.panel"
    / "Extensions.smartbutton/extensions_ui.py",
)


@pytest.mark.parametrize("module", WINDOW_MODULES, ids=lambda path: path.name)
def test_window_module_compiles(module):
    compile(module.read_text(encoding="utf-8-sig"), str(module), "exec")


@pytest.mark.level("Integration")
@pytest.mark.parametrize("module", WINDOW_MODULES, ids=lambda path: path.name)
def test_window_module_has_no_undefined_names(module):
    result = subprocess.run(
        [
            sys.executable,
            "-m",
            "ruff",
            "check",
            "--select",
            "F821",
            "--no-cache",
            str(module),
        ],
        capture_output=True,
        text=True,
        timeout=30,
    )
    assert result.returncode == 0, result.stdout + result.stderr


def _imports(source):
    return list(_module_level_imports(ast.parse(source)))


def test_submodule_imports_of_forms_are_heavy():
    names = _imports(
        "import pyrevit.forms.dockable\nfrom pyrevit.forms.base import X\n"
    )
    assert all(_is_heavy(name) for name in names)
    assert not _is_heavy("pyrevit.formsx")


def test_imports_inside_selfinit_count_but_other_functions_do_not():
    source = (
        "def helper():\n    from pyrevit import forms\n"
        "def __selfinit__(a, b, c):\n    from pyrevit import forms\n"
    )
    assert _imports(source) == ["pyrevit", "pyrevit.forms"]
    assert _imports("def helper():\n    from pyrevit import forms\n") == []
