"""Check the shipped Revit API catalog marks 2025.5 and 2026.5 additions as partial without loading Revit (issue #4334)."""

import json
from pathlib import Path
import unittest

import pytest

from dev.checks import check_revit_api_compat as checker


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

CATALOG = (
    Path(__file__).resolve().parents[4]
    / "pyrevitlib/pyrevit/agent/revit_api_catalog.json"
)


def _covers(ranges, year):
    return any(start <= year <= end for start, end in ranges)


class CatalogDataTests(unittest.TestCase):
    """Data pinned by the Revit API Catalog Tests runs on 2025.5 and 2026.5."""

    @classmethod
    def setUpClass(cls):
        """Load the shipped catalog once."""
        cls.catalog = json.loads(CATALOG.read_text(encoding="utf-8"))

    def _members(self, type_name):
        return self.catalog["types"][type_name]["members"]

    @pytest.mark.regression
    def test_region_code_check_is_partial_in_2025(self):
        """The 2025.5 update added the method; earlier 2025 updates lack it."""
        entry = self._members("Autodesk.Revit.DB.ParameterUtils").get(
            "IsValidRegionCode"
        )
        self.assertIsNotNone(entry, "ParameterUtils.IsValidRegionCode left the catalog")
        self.assertIn([2025, 2025], entry["partial"])

    @pytest.mark.regression
    def test_region_code_check_is_partial_in_2026(self):
        """The 2026.5 update added the method; earlier 2026 updates lack it."""
        entry = self._members("Autodesk.Revit.DB.ParameterUtils").get(
            "IsValidRegionCode"
        )
        self.assertIsNotNone(entry, "ParameterUtils.IsValidRegionCode left the catalog")
        self.assertIn([2026, 2026], entry["partial"])

    @pytest.mark.regression
    def test_members_added_in_2022_1_are_partial_in_2022(self):
        """The Nice3point package has no 2022.0 build; a real 2022.0 surface is sampled first."""
        for type_name, member in (
            ("Autodesk.Revit.DB.ViewSchedule", "Split"),
            ("Autodesk.Revit.DB.ViewSheet", "CanBeDuplicated"),
            ("Autodesk.Revit.DB.BoundingBoxXYZ", "IsSet"),
            ("Autodesk.Revit.DB.WorksetTable", "DeleteWorkset"),
            (
                "Autodesk.Revit.DB.BuiltInFailures.ImportFailures",
                "ImportedModelIsEmpty",
            ),
        ):
            entry = self._members(type_name).get(member)
            self.assertIsNotNone(entry, type_name + "." + member + " left the catalog")
            self.assertEqual([[2022, 2022]], entry["partial"], member)
            self.assertFalse(_covers(entry["avail"], 2022), member)
            self.assertTrue(_covers(entry["avail"], 2023), member)

    def test_2022_records_the_extra_sample(self):
        """The lowest 2022 build, 2022.0.0 (22.0.0.348), stays recorded for reproducibility."""
        extra = self.catalog["packages"]["2022"]["extra"]
        self.assertEqual("22.0.0.348", extra["RevitAPI"])
        self.assertEqual("22.0.0.348", extra["RevitAPIUI"])

    def test_partial_years_never_overlap_available_years(self):
        """A year cannot be both fully available and only partially available."""
        catalog = checker.Catalog(self.catalog)
        overlaps = [
            "instance member " + name
            for name, entry in catalog.instance_members.items()
            if catalog.partial(entry) & catalog.avail(entry)
        ]
        for type_name, type_entry in catalog.types.items():
            entries = {type_name: type_entry}
            for member, member_entry in type_entry.get("members", {}).items():
                entries["{}.{}".format(type_name, member)] = member_entry
            for name, entry in entries.items():
                if catalog.partial(entry) & catalog.avail(entry):
                    overlaps.append(name)
        self.assertEqual([], overlaps)
