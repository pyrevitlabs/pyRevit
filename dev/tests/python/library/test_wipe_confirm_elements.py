"""Check Wipe Model Components deletes only checked names (regression for #4381)."""

import ast
from pathlib import Path
import types
import unittest

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

SCRIPT = (
    Path(__file__).resolve().parents[4]
    / "extensions/pyRevitTools.extension/pyRevit.tab/Project.panel/Wipe.pulldown"
    / "Wipe Model Components.pushbutton/script.py"
)


class _ListItem:
    def __init__(self, item, checked=False, name_attr=None):
        self.item = item
        self.state = checked
        self.name = getattr(item, name_attr)


def _load_confirm_elements(show):
    tree = ast.parse(SCRIPT.read_text(encoding="utf-8"))
    functions = [
        node
        for node in tree.body
        if isinstance(node, ast.FunctionDef) and node.name == "confirm_elements"
    ]
    namespace = {
        "_t": lambda key: key,
        "forms": types.SimpleNamespace(
            TemplateListItem=_ListItem,
            SelectFromList=types.SimpleNamespace(show=show),
        ),
    }
    exec(
        compile(ast.Module(body=functions, type_ignores=[]), str(SCRIPT), "exec"),
        namespace,
    )
    return namespace["confirm_elements"]


@pytest.mark.regression
class ConfirmElementsTests(unittest.TestCase):
    """The checkboxes decide which elements are returned."""

    def setUp(self):
        """Create two materials, listed by name."""
        self.poche = types.SimpleNamespace(Name="Poche")
        self.concrete = types.SimpleNamespace(Name="concrete")
        self.elements = [self.poche, self.concrete]

    def test_a_highlighted_unchecked_row_is_kept(self):
        """A row the list returns for being highlighted is not deleted."""

        def show(items, **kwargs):
            items[0].state = False
            return [item.item for item in items]

        self.assertEqual([self.poche], _load_confirm_elements(show)("t", self.elements))

    def test_cancelling_returns_none(self):
        """Closing the list is told apart from unchecking everything."""
        confirm = _load_confirm_elements(lambda items, **kwargs: None)

        self.assertIsNone(confirm("t", self.elements))


if __name__ == "__main__":
    unittest.main()
