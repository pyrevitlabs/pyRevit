"""Check the shipped Revit API catalog marks 2026.5 additions as partial without loading Revit."""

import json
from pathlib import Path
import unittest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

CATALOG = (
    Path(__file__).resolve().parents[4]
    / "pyrevitlib/pyrevit/agent/revit_api_catalog.json"
)


class CatalogDataTests(unittest.TestCase):
    """Data pinned by the Revit API Catalog Tests run on 2026.5."""

    def test_region_code_check_is_partial_in_2026(self):
        """The 2026.5 update added the method; earlier 2026 updates lack it."""
        catalog = json.loads(CATALOG.read_text(encoding="utf-8"))
        entry = catalog["types"]["Autodesk.Revit.DB.ParameterUtils"]["members"][
            "IsValidRegionCode"
        ]
        self.assertIn([2026, 2026], entry["partial"])
