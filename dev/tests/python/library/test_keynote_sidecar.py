"""Exercise plain keynote editing without loading the Revit API."""

import ast
import importlib.util
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import Mock, patch

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Integration"

MODULE = (
    Path(__file__).resolve().parents[4]
    / "extensions/pyRevitTools.extension/pyRevit.tab"
    / "Drawing Set.panel/Keynotes.pushbutton/keynotesidecar.py"
)
spec = importlib.util.spec_from_file_location("keynotesidecar", MODULE)
sc = importlib.util.module_from_spec(spec)
spec.loader.exec_module(sc)


class SidecarTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.folder = Path(directory.name)
        self.path = str(self.folder / "Keynotes.txt")
        self.file = Path(self.path)
        self.source = "# note\r\nA\tGroup\r\n1\tCaf\u00e9\tA\r\n\r\nB\tSecond"
        self.file.write_bytes(self.source.encode("utf-16"))
        self.connect = Mock()
        self.sidecar = sc.sidecar_path(self.path, str(self.folder))

    def open_file(self):
        return sc.PlainKeynotes(self.path, self.sidecar, self.connect)

    def test_default_is_private_and_path_specific(self):
        with patch.dict(os.environ, LOCALAPPDATA=str(self.folder)):
            first = Path(sc.sidecar_path(self.path))
            self.assertTrue(first.is_relative_to(self.folder / "pyRevit"))
            self.assertNotEqual(
                first, Path(sc.sidecar_path(str(self.folder / "other/Keynotes.txt")))
            )
            self.assertEqual(self.folder / "Keynotes.pyrevit", Path(self.sidecar))

    def test_open_cancel_and_dispose_leave_txt_untouched(self):
        original = self.file.read_bytes()
        conn = self.open_file()
        self.connect.assert_called_once_with(self.sidecar)
        conn.BEGIN("keynotesdb", "keynotes", "1")
        conn.DropRecord("keynotesdb", "keynotes", "1")
        conn.Dispose()
        self.assertEqual(original, self.file.read_bytes())
        self.connect.return_value.END.assert_called_once()

    def test_edit_preserves_comments_order_bom_and_line_endings(self):
        for encoding in ("utf-16", "utf-8-sig", "utf-8", "cp1252"):
            with self.subTest(encoding=encoding):
                self.file.write_bytes(self.source.encode(encoding))
                conn = self.open_file()
                conn.UpdateRecord("db", "keynotes", "1", {"keynote_text": "New"})
                self.assertEqual(
                    self.source.replace("Caf\u00e9", "New").encode(encoding),
                    self.file.read_bytes(),
                )
                self.assertFalse(sc.embedded(self.path))

    def test_second_writer_must_refresh(self):
        first, second = self.open_file(), self.open_file()
        first.UpdateRecord("db", "categories", "A", {"cat_title": "Office"})
        saved = self.file.read_bytes()
        with self.assertRaisesRegex(ValueError, "Refresh"):
            second.DropRecord("db", "keynotes", "1")
        self.assertEqual(saved, self.file.read_bytes())
        second.reload()
        second.DropRecord("db", "keynotes", "1")
        self.assertIn("Office", self.file.read_text(encoding="utf-16"))
        self.assertEqual([], second.ReadAllRecords("db", "keynotes"))

    def test_batch_is_published_only_on_end(self):
        conn = self.open_file()
        before = self.file.read_bytes()
        conn.BEGIN("db")
        conn.UpdateRecord("db", "categories", "A", {"cat_key": "X"})
        conn.UpdateRecord("db", "keynotes", "1", {"parent_key": "X"})
        conn.InsertRecord(
            "db", "keynotes", "2", {"parent_key": "X", "keynote_text": "New"}
        )
        self.assertEqual(before, self.file.read_bytes())
        conn.END()
        self.assertEqual(
            ["X", "X"], [r["parent_key"] for r in conn.ReadAllRecords("db", "keynotes")]
        )
        self.assertIn(
            "B\tSecond\r\n2\tNew\tX\r\n", self.file.read_bytes().decode("utf-16")
        )

    def test_rejected_replace_leaves_original_and_no_debris(self):
        before = self.file.read_bytes()
        conn = self.open_file()
        with patch.object(sc.os, "replace", side_effect=PermissionError):
            with self.assertRaises(PermissionError):
                conn.DropRecord("db", "keynotes", "1")
        self.assertEqual(before, self.file.read_bytes())
        self.assertEqual([self.file], list(self.folder.iterdir()))

    def test_malformed_input_never_reaches_database(self):
        for raw in ("A\tOne\nA\tTwo", "A\tB\tC\tD", "# @table(broken)"):
            self.file.write_bytes(raw.encode("utf-8"))
            with self.assertRaises(ValueError):
                self.open_file()
            self.connect.assert_not_called()
            self.assertEqual(raw.encode("utf-8"), self.file.read_bytes())

    def test_embedded_format_is_not_opened_as_plain(self):
        self.file.write_bytes('# @datastore("txt")\r\n'.encode("utf-16"))
        self.assertTrue(sc.embedded(self.path))
        with self.assertRaises(ValueError):
            self.open_file()

    def test_metadata_words_in_comments_and_text_round_trip(self):
        raw = "# Do not add @table(...) metadata\r\nA\tSee @table(details)\r\n"
        self.file.write_bytes(raw.encode())
        self.assertFalse(sc.embedded(self.path))
        conn = self.open_file()
        conn.UpdateRecord(
            "db", "categories", "A", {"cat_title": "See @datastore(notes)"}
        )
        conn.reload()
        self.assertEqual(
            raw.replace("@table(details)", "@datastore(notes)").encode(),
            self.file.read_bytes(),
        )

    def test_partial_schema_in_plain_file_is_rejected(self):
        self.file.write_bytes(b"A\tGroup\r# ----- @table(keynotes:...)\r")
        with self.assertRaises(ValueError):
            self.open_file()

    def test_unsupported_encoding_has_actionable_error(self):
        for raw in (
            b"\x81",
            b"\x8d",
            b"\x8f",
            b"\x90",
            b"\x9d",
            b"\xff\xfeA",
            b"\xef\xbb\xbf\xff",
        ):
            with self.subTest(raw=raw):
                self.file.write_bytes(raw)
                with self.assertRaisesRegex(ValueError, "Check the file"):
                    sc.embedded(self.path)
                with self.assertRaisesRegex(ValueError, "Check the file"):
                    self.open_file()
                self.connect.assert_not_called()

    def test_empty_file_is_utf16_on_first_write(self):
        self.file.write_bytes(b"")
        conn = self.open_file()
        conn.InsertRecord("db", "categories", "A", {"cat_title": "Title"})
        self.assertEqual("A\tTitle\r\n".encode("utf-16"), self.file.read_bytes())


class SidecarSettingsTests(unittest.TestCase):
    def setUp(self):
        script = MODULE.with_name("script.py")
        tree = ast.parse(script.read_text(encoding="utf-8"))
        window = next(
            node
            for node in tree.body
            if getattr(node, "name", None) == "KeynoteManagerWindow"
        )
        window.bases = []
        window.body = [
            method
            for method in window.body
            if getattr(method, "name", "")
            in (
                "_sidecar_path",
                "_set_sidecar_folder",
                "choose_sidecar",
                "release_stale_locks",
                "_preflight_kfile",
                "export_keynotes",
            )
        ]
        tree.body = [window]
        self.forms = Mock()
        self.forms.alert.return_value = "Choose Folder"
        self.forms.pick_folder.return_value = "server"
        self.settings = {}
        self.script = Mock()
        self.kdb = Mock()
        scope = dict(
            kdb=self.kdb,
            op=os.path,
            os=os,
            LOCK_ALERT_TITLE="Locks",
            KeynoteSetupError=RuntimeError,
            sidecars=sc,
            forms=self.forms,
            script=self.script,
            coreutils=Mock(),
        )
        scope["coreutils"].get_exception_message.side_effect = str
        exec(compile(tree, str(script), "exec"), scope)
        self.window = scope["KeynoteManagerWindow"]()
        self.window._config = Mock()
        self.window._config.get_option.side_effect = self.settings.get
        self.window._config.set_option.side_effect = self.settings.__setitem__
        self.window._kfile = "A.txt"
        self.original = Mock(sidecar="local")
        self.window._conn = self.original
        self.window._open_kfile = Mock(return_value=Mock(sidecar="server"))
        self.window._register_file = Mock()
        self.window._update_full_tree = Mock()
        self.window._update_status_bar = Mock()

    def test_choose_then_reset_keeps_other_file_setting(self):
        self.settings["sidecar_folders"] = {"other": "untouched"}
        self.window.choose_sidecar(None, None)
        self.original.Dispose.assert_called_once()
        self.script.save_config.assert_called_once()
        with patch.object(sc, "embedded", return_value=False):
            self.assertEqual(
                os.path.join("server", "A.pyrevit"), self.window._sidecar_path("A.txt")
            )
        self.forms.alert.return_value = "Use Local Default"
        self.window.choose_sidecar(None, None)
        self.assertEqual({"other": "untouched"}, self.settings["sidecar_folders"])

    def test_failed_reconnect_restores_previous_folder_and_connection(self):
        previous = {sc.source_id("A.txt"): "old"}
        self.settings["sidecar_folders"] = previous.copy()
        self.window._open_kfile.side_effect = IOError("offline")
        self.window.choose_sidecar(None, None)
        self.assertEqual(previous, self.settings["sidecar_folders"])
        self.assertIs(self.original, self.window._conn)
        self.original.Dispose.assert_not_called()

    def test_folder_picker_cancel_has_no_side_effects(self):
        self.forms.pick_folder.return_value = None
        self.window.choose_sidecar(None, None)
        self.script.save_config.assert_not_called()
        self.window._open_kfile.assert_not_called()

    def test_failed_bind_with_missing_txt_reports_lock_error(self):
        self.window._kfile = None
        self.window._binding = Mock(failed_kfile="lost.txt")
        self.window._conn = None
        for error in (FileNotFoundError("missing"), ValueError("encoding")):
            with patch.object(sc, "embedded", side_effect=error):
                self.window.release_stale_locks(None, None)
                self.assertIn("lost.txt", self.forms.alert.call_args.args[0])
                self.assertEqual(
                    str(error), self.forms.alert.call_args.kwargs["sub_msg"]
                )
                self.kdb.datastore_lock_stamp.assert_not_called()

    def test_preflight_probes_source_and_sidecar(self):
        with tempfile.TemporaryDirectory() as folder:
            source = Path(folder) / "Original.txt"
            source.touch()
            side = Path(folder) / "local" / "Original.pyrevit"
            side.parent.mkdir()
            self.window._sidecar_path = Mock(return_value=str(side))
            probe = self.window._probe_folder = Mock()
            self.window._preflight_kfile(str(source))
            self.assertEqual(
                [str(source), str(side)], [c.args[0] for c in probe.call_args_list]
            )
            probe.side_effect = PermissionError("no create access")
            with self.assertRaisesRegex(RuntimeError, "no create access"):
                self.window._preflight_kfile(str(source))

    def test_export_all_reads_disk_without_rebasing_open_edits(self):
        with tempfile.TemporaryDirectory() as folder:
            source = Path(folder) / "Original.txt"
            source.write_bytes(b"A\tGroup\n")
            self.window._kfile = str(source)
            conn = self.window._conn = sc.PlainKeynotes(str(source), "local", Mock())
            self.forms.save_file.return_value = str(Path(folder) / "Export.txt")
            source.write_bytes(b"A\tGroup\n1\tNew\tA\n")
            self.window.export_keynotes(None, None)
            snapshot = self.kdb.export_legacy_keynotes.call_args.args[0]
            self.assertEqual(
                "New", snapshot.ReadAllRecords("db", "keynotes")[0]["keynote_text"]
            )
            with self.assertRaisesRegex(ValueError, "Refresh"):
                conn.DropRecord("db", "categories", "A")
