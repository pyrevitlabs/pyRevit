"""Check how FamSlide commits typed values (regression for #4381)."""

import ast
from pathlib import Path
import types
import unittest

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

SCRIPT = (
    Path(__file__).resolve().parents[4]
    / "extensions/pyRevitTools.extension/pyRevit.tab/Project.panel/ptools.stack"
    / "Family.pulldown/FamSlide.pushbutton/script.py"
)


class _Transaction:
    committed = True
    commit_status = "Committed"

    def __init__(self, name, **kwargs):
        pass

    def __enter__(self):
        return self

    def __exit__(self, *args):
        return False


class _RolledBack(_Transaction):
    committed = False
    commit_status = "RolledBack"


class _CommitFailed(_Transaction):
    committed = False
    commit_status = None


def _load_window(namespace):
    tree = ast.parse(SCRIPT.read_text(encoding="utf-8"))
    window = next(
        node
        for node in tree.body
        if isinstance(node, ast.ClassDef) and node.name == "FamSlideWindow"
    )
    window.bases = []
    window.body = [
        node
        for node in window.body
        if isinstance(node, ast.FunctionDef)
        and node.name in ("_submit_value_box", "_commit_text", "_commit_value")
    ]
    exec(
        compile(ast.Module(body=[window], type_ignores=[]), str(SCRIPT), "exec"),
        namespace,
    )
    return namespace["FamSlideWindow"]


@pytest.mark.regression
class FamSlideCommitTests(unittest.TestCase):
    """A value Revit does not keep is taken back out of the row."""

    def setUp(self):
        """Load the two methods with a transaction that can be swapped."""
        self.scheduled = []
        self.raised = True
        self.reverted = []
        self.reported = []

        def execute_in_revit_context(func, *args):
            self.scheduled.append(args)
            return self.raised

        self.namespace = {
            "_t": lambda key: key,
            "events": types.SimpleNamespace(
                execute_in_revit_context=execute_in_revit_context
            ),
            "revit": types.SimpleNamespace(Transaction=_Transaction, doc=None),
        }
        self.window = _load_window(self.namespace)()
        self.window._report_refused_value = lambda row, error: self.reported.append(
            error
        )
        self.row = types.SimpleNamespace(name="Width", is_editable=True, shown_text="1")
        self.box = types.SimpleNamespace(Tag=self.row, Text="2")

    def commit(self, transaction):
        """Run one commit with the given transaction behaviour."""
        self.namespace["revit"].Transaction = transaction
        self.window._commit_value(
            self.row, lambda: None, lambda: self.reverted.append(True)
        )

    def test_the_text_typed_at_submit_is_scheduled(self):
        """Later typing does not change what the callback commits."""
        self.window._submit_value_box(self.box)

        self.assertEqual([(self.row, "2")], self.scheduled)
        self.assertEqual("2", self.row.shown_text)

    def test_a_refused_schedule_can_be_submitted_again(self):
        """The row keeps its old value when no callback will run."""
        self.raised = False

        self.window._submit_value_box(self.box)

        self.assertEqual("1", self.row.shown_text)

    def test_a_failure_shows_the_value_the_family_holds(self):
        """An earlier submission that was never accepted is not restored."""
        self.row.storage_type = "String"
        self.row.value_cell = self.box
        self.row.param = "Width"
        written = []
        self.namespace["DB"] = types.SimpleNamespace(
            StorageType=types.SimpleNamespace(
                Integer="Integer", Double="Double", String="String"
            )
        )
        self.namespace["revit"].doc = types.SimpleNamespace(
            IsFamilyDocument=True,
            FamilyManager=types.SimpleNamespace(
                Set=lambda param, value: written.append((param, value))
            ),
        )
        self.namespace["revit"].Transaction = _RolledBack
        self.window._build_input = lambda fm, row: (None, "held")

        self.window._commit_text(self.row, "3")

        self.assertEqual([("Width", "3")], written)
        self.assertEqual(("held", "held"), (self.box.Text, self.row.shown_text))
        self.assertEqual([], self.reported)

    def test_a_committed_value_stays(self):
        """Nothing is reverted or reported after a commit."""
        self.commit(_Transaction)

        self.assertEqual(([], []), (self.reverted, self.reported))

    def test_a_rollback_in_revits_dialog_reverts_quietly(self):
        """Revit already told the user, so there is no second alert."""
        self.commit(_RolledBack)

        self.assertEqual(([True], []), (self.reverted, self.reported))

    def test_a_failed_commit_reverts_and_reports(self):
        """A commit the context manager swallows is still reported."""
        self.commit(_CommitFailed)

        self.assertEqual(([True], [""]), (self.reverted, self.reported))


if __name__ == "__main__":
    unittest.main()
