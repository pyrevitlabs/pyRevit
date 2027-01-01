"""Regression tests for #4650: the Grid serializer reads the grid's document.

The serializer is compiled out of its source and run against stubs, so no
pyRevit, Revit or ``clr`` is needed.
"""

import ast
import types
import unittest
from pathlib import Path

import pytest

ROOT_DIR = Path(__file__).resolve().parents[4]
PICKLING = ROOT_DIR / "pyrevitlib" / "pyrevit" / "revit" / "db" / "pickling.py"
TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"


def _compile(path, names, namespace):
    tree = ast.parse(path.read_bytes())
    nodes = [n for n in tree.body if getattr(n, "name", None) in names]
    code = ast.fix_missing_locations(ast.Module(body=nodes, type_ignores=[]))
    exec(compile(code, str(path), "exec"), namespace)
    return namespace


class _Point(object):
    def __init__(self, x):
        self.X = self.Y = self.Z = x


class _Curve(object):
    def GetEndPoint(self, index):
        return _Point(index)


class _Gridline(object):
    Name = "A"

    def __init__(self):
        self.Document = types.SimpleNamespace(ActiveView=object())
        self.views = []

    def _record(self, view, result):
        self.views.append(view)
        return result

    def GetCurvesInView(self, extent_type, view):
        return self._record(view, [_Curve()])

    def GetLeader(self, datum_end, view):
        return self._record(view, None)

    def HasBubbleInView(self, datum_end, view):
        return self._record(view, True)

    def IsBubbleVisibleInView(self, datum_end, view):
        return self._record(view, False)


@pytest.mark.regression
class GridSerializerTests(unittest.TestCase):
    """#4650: no document handle cached at import time is used."""

    def test_grid_is_read_in_the_active_view_of_its_own_document(self):
        """Every view-specific call gets the view of ``gridline.Document``."""
        db = types.SimpleNamespace(
            XYZ=None,
            Grid=_Gridline,
            Arc=type("Arc", (), {}),
            DatumExtentType=types.SimpleNamespace(ViewSpecific=0),
            DatumEnds=types.SimpleNamespace(End0=0, End1=1),
        )
        namespace = _compile(
            PICKLING, ("XYZ", "Grid"), {"Serializable": object, "DB": db}
        )
        gridline = _Gridline()

        namespace["Grid"](gridline)

        self.assertEqual({gridline.Document.ActiveView}, set(gridline.views))


if __name__ == "__main__":
    unittest.main()
