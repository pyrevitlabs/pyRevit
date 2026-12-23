"""Regression tests for separators and slide-outs in ``GenericUIContainer.__iter__``.

A marker followed only by components missing from the container must not be
emitted, and markers keep their place when an earlier layout entry is missing.
``__iter__`` is extracted by AST because ``genericcomps`` needs the Revit host to import.
"""

import ast
import logging
from pathlib import Path
import runpy
import types
import unittest

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

REPO_ROOT = Path(__file__).resolve().parents[4]
GENERICCOMPS = "pyrevitlib/pyrevit/extensions/genericcomps.py"
EXTENSIONS = runpy.run_path(
    str(REPO_ROOT / "pyrevitlib/pyrevit/extensions/__init__.py")
)
exts = types.SimpleNamespace(**EXTENSIONS)


class _Component(object):
    def __init__(self, name=None, type_id=None):
        self.name = name
        self.type_id = type_id


def _load_iter():
    tree = ast.parse((REPO_ROOT / GENERICCOMPS).read_text(encoding="utf-8"))
    container = next(
        n
        for n in tree.body
        if isinstance(n, ast.ClassDef) and n.name == "GenericUIContainer"
    )
    node = next(
        n
        for n in container.body
        if isinstance(n, ast.FunctionDef) and n.name == "__iter__"
    )
    namespace = {
        "exts": exts,
        "mlogger": logging.getLogger("layout-markers-test"),
        "GenericUIComponent": _Component,
    }
    exec(
        compile(ast.Module(body=[node], type_ignores=[]), GENERICCOMPS, "exec"),
        namespace,
    )
    return namespace["__iter__"]


_ITER = _load_iter()


class _Container(object):
    _apply_layout_directive = staticmethod(lambda directive, component: None)

    def __init__(self, layout, component_names):
        self.layout_items = [
            types.SimpleNamespace(name=name, directive=None) for name in layout
        ]
        self.components = [_Component(name) for name in component_names]


def _ordered(layout, component_names):
    container = _Container(layout, component_names)
    return [c.name or c.type_id for c in _ITER(container)]


class LayoutMarkerTests(unittest.TestCase):
    """Layout markers follow the entries that exist."""

    def test_markers_stay_between_present_entries(self):
        """Markers between present entries are kept in order."""
        self.assertEqual(
            _ordered(["A", "---", "B", ">>>", "C"], ["A", "B", "C"]),
            ["A", "---", "B", ">>>", "C"],
        )

    def test_marker_stays_in_place_when_an_earlier_entry_is_missing(self):
        """A missing earlier entry does not shift a marker."""
        self.assertEqual(
            _ordered(["A", "Missing", "---", "B"], ["A", "B"]), ["A", "---", "B"]
        )

    def test_separator_followed_only_by_missing_entries_is_dropped(self):
        """A trailing separator is dropped."""
        self.assertEqual(_ordered(["A", "---", "Missing"], ["A"]), ["A"])

    def test_slideout_followed_only_by_missing_entries_is_dropped(self):
        """A trailing slide-out is dropped."""
        self.assertEqual(_ordered(["A", ">>>", "Missing"], ["A"]), ["A"])

    def test_consecutive_trailing_markers_are_all_dropped(self):
        """Every trailing marker is dropped."""
        self.assertEqual(_ordered(["A", "---", ">>>", "Missing"], ["A"]), ["A"])

    def test_leading_separator_is_kept(self):
        """A separator before the first entry is kept."""
        self.assertEqual(_ordered(["---", "A"], ["A"]), ["---", "A"])

    def test_consecutive_separators_between_present_entries_are_kept(self):
        """Back to back separators between present entries are kept."""
        self.assertEqual(
            _ordered(["A", "---", "---", "B"], ["A", "B"]), ["A", "---", "---", "B"]
        )

    def test_all_entries_missing_leaves_nothing(self):
        """Markers around missing entries leave an empty list."""
        self.assertEqual(_ordered(["Missing", "---", "Gone"], ["A"]), [])

    def test_slideout_before_the_last_present_entry_is_kept(self):
        """A slide-out followed by the last present entry is kept."""
        self.assertEqual(_ordered(["A", ">>>", "B"], ["A", "B"]), ["A", ">>>", "B"])

    def test_separator_surrounded_by_missing_entries_is_dropped(self):
        """A separator with only missing entries around it is dropped."""
        self.assertEqual(_ordered(["A", "Missing", "---", "Gone"], ["A"]), ["A"])

    def test_empty_layout_keeps_every_component(self):
        """Without layout items the components come back unchanged."""
        container = _Container([], ["A", "B"])
        self.assertEqual([c.name for c in _ITER(container)], ["A", "B"])

    def test_real_component_with_a_marker_type_id_is_kept_last(self):
        """Only the markers the layout created are trimmed, not a component sharing their type id."""
        container = _Container(["A", "Real"], ["A"])
        container.components.append(_Component("Real", exts.SEPARATOR_IDENTIFIER))
        self.assertEqual([c.name for c in _ITER(container)], ["A", "Real"])


if __name__ == "__main__":
    unittest.main()
