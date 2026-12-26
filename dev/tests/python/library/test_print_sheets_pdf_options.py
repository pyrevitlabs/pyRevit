"""Check that Print Sheets carries the print setup's options into the PDF export."""

import ast
from pathlib import Path
from types import SimpleNamespace
import unittest
from unittest.mock import Mock

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

SCRIPT = (
    Path(__file__).resolve().parents[4]
    / "extensions/pyRevitTools.extension/pyRevit.tab"
    / "Drawing Set.panel/Print Sheets.pushbutton/script.py"
)

PARAM_BY_OPTION = {
    "HideCropBoundaries": "HideCropBoundaries",
    "HideScopeBoxes": "HideScopeBoxes",
    "HideReferencePlane": "HideReforWorkPlanes",
    "HideUnreferencedViewTags": "HideUnreferencedViewTags",
    "MaskCoincidentLines": "MaskCoincidentLines",
    "ViewLinksInBlue": "ViewLinksinBlue",
    "ReplaceHalftoneWithThinLines": "ReplaceHalftoneWithThinLines",
}
ON_WITHOUT_A_PRINT_SETUP = (
    "HideCropBoundaries",
    "HideScopeBoxes",
    "HideReferencePlane",
    "HideUnreferencedViewTags",
    "MaskCoincidentLines",
)


class _PrintParameters(object):
    """Has only the checkboxes of the print setup; reading any other setting fails."""

    def __init__(self, **values):
        for param_name in PARAM_BY_OPTION.values():
            setattr(self, param_name, values.get(param_name, False))


def _load_print_utils():
    tree = ast.parse(SCRIPT.read_text(encoding="utf-8"))
    tree.body = [
        node
        for node in tree.body
        if getattr(node, "name", "") == "PrintUtils"
        or (
            isinstance(node, ast.Assign)
            and getattr(node.targets[0], "id", "") == "PRINT_PARAMETER_BY_PDF_OPTION"
        )
    ]
    database = Mock()
    database.PDFExportOptions = SimpleNamespace
    namespace = {"DB": database, "logger": Mock()}
    exec(compile(tree, str(SCRIPT), "exec"), namespace)
    return namespace["PrintUtils"]


@pytest.mark.regression
class PdfVisibilityOptionTests(unittest.TestCase):
    """Regression for #4588: the checkboxes of the print setup were ignored."""

    def setUp(self):
        """Load the real option builder against a stand-in for the Revit API."""
        self.print_utils = _load_print_utils()

    def _exported(self, print_params):
        options = self.print_utils.pdf_opts(print_params=print_params)
        return {name: getattr(options, name) for name in PARAM_BY_OPTION}

    def test_options_turned_off_in_the_print_setup_are_off(self):
        """Every option that the print setup has off is off in the PDF export."""
        self.assertEqual(
            dict.fromkeys(PARAM_BY_OPTION, False), self._exported(_PrintParameters())
        )

    def test_each_option_follows_its_own_setting(self):
        """Turning one setting on turns on only the option that belongs to it."""
        for option_name, param_name in PARAM_BY_OPTION.items():
            with self.subTest(option=option_name):
                expected = dict.fromkeys(PARAM_BY_OPTION, False)
                expected[option_name] = True

                self.assertEqual(
                    expected, self._exported(_PrintParameters(**{param_name: True}))
                )

    def test_options_stay_on_without_a_print_setup(self):
        """With no print setup to read, everything is hidden and masked as before."""
        options = self.print_utils.pdf_opts()

        for option_name in ON_WITHOUT_A_PRINT_SETUP:
            with self.subTest(option=option_name):
                self.assertTrue(getattr(options, option_name))


if __name__ == "__main__":
    unittest.main()
