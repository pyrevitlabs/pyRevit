"""Check the Audit All CSV export without Revit (regression for #4396)."""

import csv
import importlib.util
from pathlib import Path
import sys
import tempfile
import types
import unittest
from unittest.mock import MagicMock, patch

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

SCRIPT = (
    Path(__file__).resolve().parents[4]
    / "extensions/pyRevitTools.extension/checks/audit_all_check.py"
)
HEADERS = ["user", "date", "doc_clean_name", "warnings_count"]


def _module(name, **attributes):
    module = types.ModuleType(name)
    module.__dict__.update(attributes)
    return module


def _load_check():
    pyrevit = _module("pyrevit", HOST_APP=MagicMock(), DB=MagicMock())
    modules = {
        "System": _module("System"),
        "System.Collections": _module("System.Collections"),
        "System.Collections.Generic": _module(
            "System.Collections.Generic", HashSet=MagicMock()
        ),
        "pyrevit": pyrevit,
        "pyrevit.coreutils": _module(
            "pyrevit.coreutils",
            Timer=MagicMock(),
            applocales=types.SimpleNamespace(
                get_locale_string_from_xaml=lambda _, key: key
            ),
        ),
        "pyrevit.compat": _module(
            "pyrevit.compat", get_elementid_value_func=lambda: int
        ),
        "pyrevit.script": _module(
            "pyrevit.script",
            get_config=lambda: types.SimpleNamespace(get_option=lambda _: None),
            get_logger=MagicMock,
        ),
        "pyrevit.forms": _module(
            "pyrevit.forms", alert=MagicMock(), show_balloon=MagicMock()
        ),
        "pyrevit.output": _module("pyrevit.output"),
        "pyrevit.output.cards": _module(
            "pyrevit.output.cards", card_builder=MagicMock(), create_frame=MagicMock()
        ),
        "pyrevit.preflight": _module("pyrevit.preflight", PreflightTestCase=object),
        "pyrevit.revit": _module("pyrevit.revit"),
        "pyrevit.revit.db": _module("pyrevit.revit.db", ProjectInfo=MagicMock()),
        "pyrevit.revit.db.query": _module("pyrevit.revit.db.query"),
        "pyrevit.revit.db.count": _module("pyrevit.revit.db.count"),
    }
    with patch.dict(sys.modules, modules):
        spec = importlib.util.spec_from_file_location("_audit_all_check", str(SCRIPT))
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
    return module


def _report(check, date="07-12-2026", name="Model", warnings="3"):
    report = object.__new__(check.ReportData)
    report.metadata = types.SimpleNamespace(user="jane", date=date)
    report.document_info = types.SimpleNamespace(clean_name=name)
    report.to_list = lambda: ["jane", date, name, warnings]
    return report


@pytest.mark.regression
class AuditAllCsvExportTests(unittest.TestCase):
    """The export writes text rows and adds one row per document and day."""

    def setUp(self):
        self.check = _load_check()
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.path = str(Path(folder.name) / "audit.csv")

    def _export(self, report):
        report.export_to_csv(export_file_path=self.path, headers=HEADERS)

    def _rows(self):
        with open(self.path, newline="", encoding="utf-8-sig") as csv_file:
            return list(csv.reader(csv_file))

    def test_new_file_gets_the_headers_and_the_row(self):
        self._export(_report(self.check))

        self.assertEqual([HEADERS, ["jane", "07-12-2026", "Model", "3"]], self._rows())

    def test_an_empty_file_from_a_failed_export_gets_the_headers(self):
        Path(self.path).write_bytes(b"")

        self._export(_report(self.check))

        self.assertEqual([HEADERS, ["jane", "07-12-2026", "Model", "3"]], self._rows())

    def test_only_a_new_file_starts_with_a_bom(self):
        self._export(_report(self.check))
        self._export(_report(self.check, date="08-12-2026"))

        written = Path(self.path).read_bytes()
        self.assertTrue(written.startswith(b"\xef\xbb\xbf"))
        self.assertEqual(1, written.count(b"\xef\xbb\xbf"))

    def test_same_document_on_the_same_day_is_added_once(self):
        self._export(_report(self.check))
        self._export(_report(self.check, warnings="5"))

        self.assertEqual(2, len(self._rows()))

    def test_a_name_written_with_html_escapes_is_added_once(self):
        report = _report(self.check, name="O'Brien")
        report.to_list = lambda: ["jane", "07-12-2026", "O&#39;Brien", "3"]

        self._export(report)
        self._export(report)

        self.assertEqual(2, len(self._rows()))

    def test_another_day_or_document_is_appended(self):
        self._export(_report(self.check))
        self._export(_report(self.check, date="08-12-2026"))
        self._export(_report(self.check, name="Other"))

        self.assertEqual(
            [
                ["jane", "07-12-2026", "Model", "3"],
                ["jane", "08-12-2026", "Model", "3"],
                ["jane", "07-12-2026", "Other", "3"],
            ],
            self._rows()[1:],
        )

    def test_rows_end_with_a_single_line_feed(self):
        self._export(_report(self.check))

        self.assertNotIn(b"\r", Path(self.path).read_bytes())

    def test_non_ascii_document_names_are_kept(self):
        name = "Wärmepumpe 建筑"

        self._export(_report(self.check, name=name))
        self._export(_report(self.check, name=name))

        self.assertEqual([HEADERS, ["jane", "07-12-2026", name, "3"]], self._rows())

    def test_a_log_with_latin_1_rows_from_an_earlier_export_keeps_working(self):
        legacy = b"user,date,doc_clean_name,warnings_count\njane,07-12-2026,W\xe4rmepumpe,3\n"
        Path(self.path).write_bytes(legacy)

        self._export(_report(self.check, name="Wärmepumpe"))
        self._export(_report(self.check, date="08-12-2026", name="Wärmepumpe"))

        written = Path(self.path).read_bytes()
        self.assertTrue(written.startswith(legacy))
        self.assertEqual(
            "jane,08-12-2026,Wärmepumpe,3\n".encode("utf-8"), written[len(legacy) :]
        )

    def test_a_log_with_latin_1_and_utf_8_rows_matches_each_row_by_name(self):
        legacy = b"user,date,doc_clean_name,warnings_count\njane,07-12-2026,W\xe4rmepumpe,3\n"
        Path(self.path).write_bytes(legacy)
        self._export(_report(self.check, name="建筑"))

        self._export(_report(self.check, name="建筑"))
        self._export(_report(self.check, name="Wärmepumpe"))

        self.assertEqual(3, Path(self.path).read_bytes().count(b"\n"))


if __name__ == "__main__":
    unittest.main()
