"""Check get_elements_by_categories keeps built-in categories (regression for #4381)."""

import ast
from pathlib import Path
import types
import unittest

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

SCRIPT = Path(__file__).resolve().parents[4] / "pyrevitlib/pyrevit/revit/db/query.py"


class _BuiltInCategory:
    def __init__(self, value):
        self.value = value


_BuiltInCategory.OST_Constraints = _BuiltInCategory(-2000300)


class _ElementId:
    def __init__(self, value):
        self.value = getattr(value, "value", value)

    def __eq__(self, other):
        return self.value == other.value

    def __hash__(self):
        return hash(self.value)


def _element(category_value):
    return types.SimpleNamespace(
        Category=types.SimpleNamespace(Id=_ElementId(category_value))
    )


def _load_query(warnings):
    tree = ast.parse(SCRIPT.read_text(encoding="utf-8"))
    functions = [
        node
        for node in tree.body
        if isinstance(node, ast.FunctionDef)
        and node.name == "get_elements_by_categories"
    ]
    functions[0].decorator_list = []
    namespace = {
        "DB": types.SimpleNamespace(
            BuiltInCategory=_BuiltInCategory, ElementId=_ElementId
        ),
        "DOCS": types.SimpleNamespace(doc=object()),
        "get_category": lambda cat_input, doc=None: None,
        "get_elementid_value_func": lambda: lambda element_id: element_id.value,
        "mlogger": types.SimpleNamespace(
            warning=lambda message, *args: warnings.append(message % args)
        ),
    }
    exec(
        compile(ast.Module(body=functions, type_ignores=[]), str(SCRIPT), "exec"),
        namespace,
    )
    return namespace["get_elements_by_categories"]


@pytest.mark.regression
class CategoryFilterTests(unittest.TestCase):
    """Built-in categories match without a `DB.Category` object."""

    def setUp(self):
        """Create a constraint and a wall, in a document that resolves no category."""
        self.warnings = []
        self.query = _load_query(self.warnings)
        self.constraint = _element(-2000300)
        self.elements = [self.constraint, _element(-2000011)]

    def test_name_enum_and_id_of_a_category_without_an_object_match(self):
        """OST_Constraints is found however the category is passed."""
        for category in (
            "OST_Constraints",
            _BuiltInCategory.OST_Constraints,
            _ElementId(-2000300),
        ):
            found = self.query([category], elements=self.elements)

            self.assertEqual([self.constraint], found)
        self.assertEqual([], self.warnings)

    def test_an_unknown_category_is_skipped_with_a_warning(self):
        """A name the document does not know returns nothing and says why."""
        self.assertEqual([], self.query(["No Such Category"], elements=self.elements))
        self.assertEqual(["Skipping unknown category: No Such Category"], self.warnings)


if __name__ == "__main__":
    unittest.main()
