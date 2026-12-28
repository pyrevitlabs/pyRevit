"""Check coreutils.fuzzy_search_ratio exclusion terms without Revit (PR #4582)."""

import ast
import re
from pathlib import Path
import unittest

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

COREUTILS = (
    Path(__file__).resolve().parents[4] / "pyrevitlib/pyrevit/coreutils/__init__.py"
)


def _load_fuzzy_search_ratio():
    tree = ast.parse(COREUTILS.read_text(encoding="utf-8"))
    nodes = [
        n
        for n in tree.body
        if isinstance(n, ast.FunctionDef) and n.name == "fuzzy_search_ratio"
    ]
    namespace = {"re": re}
    exec(
        compile(ast.Module(body=nodes, type_ignores=[]), str(COREUTILS), "exec"),
        namespace,
    )
    return namespace["fuzzy_search_ratio"]


@pytest.mark.regression
class FuzzySearchRatioExclusionTests(unittest.TestCase):
    def setUp(self):
        self.ratio = _load_fuzzy_search_ratio()

    def test_single_exclusion_keeps_matching_name(self):
        self.assertEqual(self.ratio("Wall Panel", "wall !door"), 87)

    def test_repeated_exclusion_keeps_matching_name(self):
        self.assertEqual(self.ratio("Wall Panel", "!door wall !door"), 87)

    def test_repeated_exclusion_ignores_case(self):
        self.assertEqual(self.ratio("Wall Panel", "!Door wall !door"), 87)

    def test_repeated_bare_exclamation_mark_keeps_matching_name(self):
        self.assertEqual(self.ratio("Wall Panel", "! wall !"), 87)

    def test_repeated_exclusion_still_excludes(self):
        self.assertEqual(self.ratio("Wall Door", "!door wall !door"), 0)

    def test_repeated_exclusion_still_requires_search_term(self):
        self.assertEqual(self.ratio("Floor Panel", "!door wall !door"), 0)


if __name__ == "__main__":
    unittest.main()
