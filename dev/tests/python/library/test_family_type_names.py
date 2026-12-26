"""Check Import Family Config translates type and group names (regression for #4381)."""

import importlib.util
from pathlib import Path
import unittest

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

SCRIPT = (
    Path(__file__).resolve().parents[4]
    / "extensions/pyRevitTools.extension/pyRevit.tab/Project.panel/ptools.stack"
    / "Family.pulldown/Import Family Config.pushbutton/type_names.py"
)
SPEC_IDS = {
    "length": "autodesk.spec.aec:length-2.0.1",
    "airflow": "autodesk.spec.aec.hvac:airFlow-2.0.0",
    "yesno": "autodesk.spec:spec.bool-1.0.0",
}
GROUP_IDS = {
    "geometry": "autodesk.parameter.group:dimensions-1.0.0",
    "curtaingridn1": "autodesk.parameter.group:curtainGrid1-1.0.0",
    "identitydata": "autodesk.parameter.group:identityData-1.0.0",
}


def _load_type_names():
    spec = importlib.util.spec_from_file_location("_family_type_names", str(SCRIPT))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


@pytest.mark.regression
class FamilyTypeNameTests(unittest.TestCase):
    """Names from Revit 2022 and ids from Revit 2023+ translate both ways."""

    def setUp(self):
        """Load the bundle module."""
        self.names = _load_type_names()

    def test_legacy_names_become_ids(self):
        """Matching names, renamed names and aliases resolve."""
        self.assertEqual(SPEC_IDS["length"], self.names.spec_id("Length", SPEC_IDS))
        self.assertEqual(SPEC_IDS["yesno"], self.names.spec_id("YesNo", SPEC_IDS))
        self.assertEqual(
            SPEC_IDS["airflow"], self.names.spec_id("HVACAirflow", SPEC_IDS)
        )
        for legacy, member in (
            ("PG_GEOMETRY", "geometry"),
            ("PG_IDENTITY_DATA", "identitydata"),
            ("PG_CURTAIN_GRID_1", "curtaingridn1"),
        ):
            self.assertEqual(GROUP_IDS[member], self.names.group_id(legacy, GROUP_IDS))
        self.assertIsNone(self.names.spec_id("FixtureUnit", SPEC_IDS))

    def test_ids_become_legacy_names_whatever_their_version(self):
        """The version suffix of an id does not matter."""
        self.assertEqual(
            "HVACAirflow",
            self.names.legacy_name(
                "autodesk.spec.aec.hvac:airFlow-1.0.0",
                ["Length", "HVACAirflow"],
                SPEC_IDS,
                self.names.spec_id,
            ),
        )
        self.assertEqual(
            "PG_GEOMETRY",
            self.names.legacy_name(
                GROUP_IDS["geometry"],
                ["PG_DATA", "PG_GEOMETRY"],
                GROUP_IDS,
                self.names.group_id,
            ),
        )
        self.assertIsNone(
            self.names.legacy_name(
                "autodesk.spec.aec:mass-1.0.0",
                ["Length"],
                SPEC_IDS,
                self.names.spec_id,
            )
        )

    def test_ids_become_legacy_names_without_revit_members(self):
        """Revit 2021 lists no `GroupTypeId` or text and yes/no spec members."""
        groups = ["PG_CONSTRUCTION", "PG_CURTAIN_GRID_1", "PG_GEOMETRY"]
        groups += ["PG_IDENTITY_DATA", "PG_TERMINTATION"]
        for type_id, legacy in (
            ("autodesk.parameter.group:dimensions-1.0.0", "PG_GEOMETRY"),
            ("autodesk.parameter.group:identityData-1.0.0", "PG_IDENTITY_DATA"),
            ("autodesk.revit.group:curtainGridn1-1.0.0", "PG_CURTAIN_GRID_1"),
            ("autodesk.revit.group:termination-1.0.0", "PG_TERMINTATION"),
            ("autodesk.parameter.group:visibility-1.0.0", None),
        ):
            self.assertEqual(
                legacy,
                self.names.legacy_name(type_id, groups, {}, self.names.group_id),
            )
        types = ["Integer", "Material", "Text", "URL", "YesNo"]
        for type_id, legacy in (
            ("autodesk.spec:spec.string-2.0.0", "Text"),
            ("autodesk.spec:spec.int64-2.0.0", "Integer"),
            ("autodesk.spec:spec.bool-1.0.0", "YesNo"),
            ("autodesk.spec.string:url-2.0.0", "URL"),
            ("autodesk.spec.aec:material-1.0.0", "Material"),
        ):
            self.assertEqual(
                legacy,
                self.names.legacy_name(type_id, types, {}, self.names.spec_id),
            )

    def test_forge_ids_are_told_from_legacy_names(self):
        """Only ForgeTypeId strings hold a colon."""
        self.assertTrue(self.names.is_forge_id(SPEC_IDS["length"]))
        self.assertFalse(self.names.is_forge_id("PG_GEOMETRY"))


if __name__ == "__main__":
    unittest.main()
