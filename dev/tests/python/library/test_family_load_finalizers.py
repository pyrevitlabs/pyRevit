"""Regression checks for #4391: finalizers are drained before a family load.

Runs the family load helpers from ``create.py`` with stubbed Revit objects.
"""

import ast
from pathlib import Path
from types import SimpleNamespace
import unittest

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

SOURCE = Path(__file__).resolve().parents[4] / "pyrevitlib/pyrevit/revit/db/create.py"

FUNCTIONS = (
    "_drain_finalizers_before_family_load",
    "load_family_with_result",
    "load_family_symbol",
    "load_family_document",
)


def _run(year, call):
    events = []

    def load(result):
        def record(*args):
            events.append("load")
            return result

        return record

    family = SimpleNamespace(GetFamilySymbolIds=lambda: [], Name="Box")
    project = SimpleNamespace(
        IsModifiable=False,
        LoadFamily=load((True, family)),
        LoadFamilySymbol=load((True, None)),
    )
    family_doc = SimpleNamespace(
        IsFamilyDocument=True, Title="Box", LoadFamily=load(family)
    )
    gc = SimpleNamespace(
        Collect=lambda: events.append("collect"),
        WaitForPendingFinalizers=lambda: events.append("wait"),
    )
    namespace = {
        "HOST_APP": SimpleNamespace(is_older_than=lambda version: year < version),
        "DOCS": SimpleNamespace(doc=project),
        "IRONPY": False,
        "framework": SimpleNamespace(System=SimpleNamespace(GC=gc)),
        "mlogger": SimpleNamespace(debug=lambda *args: None),
        "FamilyLoaderOptionsHandler": object,
    }
    tree = ast.parse(SOURCE.read_text(encoding="utf-8"))
    tree.body = [node for node in tree.body if getattr(node, "name", "") in FUNCTIONS]
    exec(compile(tree, str(SOURCE), "exec"), namespace)
    call(namespace, project, family_doc)
    return events


CALLS = {
    "load_family_with_result": lambda ns, project, family_doc: ns[
        "load_family_with_result"
    ]("box.rfa"),
    "load_family_symbol": lambda ns, project, family_doc: ns["load_family_symbol"](
        "box.rfa", "Type 1"
    ),
    "load_family_document": lambda ns, project, family_doc: ns["load_family_document"](
        family_doc
    ),
}


@pytest.mark.regression
class FamilyLoadFinalizerTests(unittest.TestCase):
    """Revit 2024 and older drop finalizer calls posted during a load (#4391)."""

    def test_revit_2024_drains_finalizers_right_before_each_load(self):
        for name, call in CALLS.items():
            with self.subTest(function=name):
                self.assertEqual(["collect", "wait", "load"], _run(2024, call))

    def test_revit_2025_loads_without_draining(self):
        for name, call in CALLS.items():
            with self.subTest(function=name):
                self.assertEqual(["load"], _run(2025, call))


if __name__ == "__main__":
    unittest.main()
