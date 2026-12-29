"""Overkill never deletes a line of a kind that wasn't picked, or for another kind."""

import enum
from pathlib import Path
import sys
import unittest
from types import SimpleNamespace
from unittest import mock

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

SCRIPT = (
    Path(__file__).resolve().parents[4]
    / "extensions/pyRevitTools.extension/pyRevit.tab"
    / "Modify.panel/edit1.stack/Overkill.pushbutton/script.py"
)

NO_GROUP = -1


class _BuiltInCategory(enum.Enum):
    OST_RoomSeparationLines = -2000066
    OST_Lines = -2000051


class _ElementId(object):
    """Like Revit's, never equal to the BuiltInCategory it was made from."""

    def __init__(self, value):
        self.value = getattr(value, "value", value)

    def __eq__(self, other):
        return isinstance(other, _ElementId) and self.value == other.value

    def __hash__(self):
        return hash(self.value)


_ElementId.InvalidElementId = _ElementId(NO_GROUP)


class _Line(object):
    def __init__(self, start, end):
        self._ends = (start, end)
        self.Direction = SimpleNamespace(X=1.0, Y=0.0)

    def GetEndPoint(self, index):
        return self._ends[index]

    @staticmethod
    def CreateBound(start, end):
        return _Line(start, end)


def _point(x, y, z=0.0):
    return SimpleNamespace(X=x, Y=y, Z=z)


def _overlapping_pair(first_id, curve_type, category, view_specific, offset):
    return [
        SimpleNamespace(
            Id=_ElementId(first_id + index),
            GeometryCurve=_Line(_point(start, offset), _point(start + 10.0, offset)),
            Category=SimpleNamespace(Id=_ElementId(category)),
            CurveElementType=curve_type,
            ViewSpecific=view_specific,
            GroupId=_ElementId(NO_GROUP),
            LineStyle=mock.MagicMock(),
            SetGeometryCurve=mock.Mock(),
        )
        for index, start in enumerate((0.0, 5.0))
    ]


def _kinds_deleted_by(option, offsets=(1.0, 2.0, 3.0, 4.0)):
    """Run Overkill with nothing selected and return the kind of each deleted line."""
    detail, model, symbolic, separator = offsets
    lines = _BuiltInCategory.OST_Lines
    separation = _BuiltInCategory.OST_RoomSeparationLines
    curves = {
        "detail": _overlapping_pair(10, "DetailCurve", lines, True, detail),
        "model": _overlapping_pair(20, "ModelCurve", lines, False, model),
        "symbolic": _overlapping_pair(30, "SymbolicCurve", lines, False, symbolic),
        "separator": _overlapping_pair(
            40, "RoomSeparation", separation, False, separator
        ),
    }
    in_view = [curve for pair in curves.values() for curve in pair]
    kind_by_id = {
        curve.Id.value: kind for kind, pair in curves.items() for curve in pair
    }
    by_id = {curve.Id.value: curve for curve in in_view}
    deleted = []

    revit = mock.MagicMock()
    revit.get_selection.return_value = []
    revit.query.get_elements_by_class.return_value = in_view
    revit.doc.GetElement.side_effect = lambda element_id: by_id[element_id.value]
    revit.doc.Delete.side_effect = deleted.extend

    forms = mock.MagicMock()
    forms.CommandSwitchWindow.show.return_value = (
        option,
        {"Consider Line Weights": False},
    )
    db = SimpleNamespace(
        BuiltInCategory=_BuiltInCategory,
        CurveElement=object,
        ElementId=_ElementId,
        Line=_Line,
        XYZ=_point,
    )
    modules = {
        "pyrevit": SimpleNamespace(
            DB=db, forms=forms, revit=revit, script=mock.MagicMock()
        ),
        "pyrevit.framework": SimpleNamespace(List={_ElementId: list}),
        "pyrevit.coreutils": SimpleNamespace(get_exception_message=str),
        "pyrevit.compat": SimpleNamespace(
            get_elementid_value_func=lambda: lambda element_id: element_id.value
        ),
    }
    with mock.patch.dict(sys.modules, modules):
        exec(compile(SCRIPT.read_text(encoding="utf-8"), str(SCRIPT), "exec"), {})
    return sorted(kind_by_id[element_id.value] for element_id in deleted)


@pytest.mark.regression
class OverkillRoomSeparatorTests(unittest.TestCase):
    """Regression for #4402: the option worked on every model line in the view."""

    def test_room_separators_option_only_cleans_room_separators(self):
        self.assertEqual(["separator"], _kinds_deleted_by("Room Separators"))

    def test_other_options_clean_the_same_lines_as_before(self):
        for option, kinds in (
            ("All Lines", ["detail", "model", "separator", "symbolic"]),
            ("Detail Lines", ["detail"]),
            ("Model Lines", ["model", "separator", "symbolic"]),
        ):
            with self.subTest(option=option):
                self.assertEqual(kinds, _kinds_deleted_by(option))


@pytest.mark.regression
class OverkillMixedKindsTests(unittest.TestCase):
    """Regression for #4601: a model line could replace a room separator."""

    def test_overlapping_lines_of_different_kinds_are_not_merged(self):
        for option, kinds in (
            ("All Lines", ["detail", "model", "separator", "symbolic"]),
            ("Model Lines", ["model", "separator", "symbolic"]),
        ):
            with self.subTest(option=option):
                self.assertEqual(kinds, _kinds_deleted_by(option, (1.0, 1.0, 1.0, 1.0)))


if __name__ == "__main__":
    unittest.main()
