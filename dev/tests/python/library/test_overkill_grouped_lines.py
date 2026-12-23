"""Regression for #4481: Overkill leaves lines that belong to groups untouched."""

import ast
from pathlib import Path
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

NEEDED = ("is_grouped", "build_report", "overkill_curves")

NO_GROUP = -1


def _run_overkill(curves, removed=0):
    tree = ast.parse(SCRIPT.read_text(encoding="utf-8"))
    tree.body = [node for node in tree.body if getattr(node, "name", "") in NEEDED]
    processed = []
    cgroup = SimpleNamespace(overkill=lambda doc=None: removed)

    class _Collection(object):
        def __init__(self, include_style=False):
            pass

        def __iter__(self):
            return iter([cgroup])

        def extend(self, curve):
            processed.append(curve)

    namespace = {
        "DB": SimpleNamespace(ElementId=SimpleNamespace(InvalidElementId=NO_GROUP)),
        "CurveGroupCollection": _Collection,
        "filter_curves": lambda elements, **_: elements,
        "revit": mock.MagicMock(),
        "forms": mock.Mock(),
    }
    exec(compile(tree, str(SCRIPT), "exec"), namespace)
    namespace["overkill_curves"](curves)
    return processed, namespace["forms"].alert.call_args[0][0]


@pytest.mark.regression
class OverkillGroupedLinesTests(unittest.TestCase):
    def test_grouped_lines_are_not_processed(self):
        loose = SimpleNamespace(GroupId=NO_GROUP)
        grouped = SimpleNamespace(GroupId=1234)

        processed, report = _run_overkill([grouped, loose, grouped], removed=1)

        self.assertEqual(processed, [loose])
        self.assertEqual(
            report, "1 lines were removed.\n\n2 lines in groups were skipped."
        )

    def test_report_omits_groups_when_there_are_none(self):
        _, report = _run_overkill([SimpleNamespace(GroupId=NO_GROUP)])

        self.assertEqual(report, "Pretty clean! No lines were removed.")


if __name__ == "__main__":
    unittest.main()
