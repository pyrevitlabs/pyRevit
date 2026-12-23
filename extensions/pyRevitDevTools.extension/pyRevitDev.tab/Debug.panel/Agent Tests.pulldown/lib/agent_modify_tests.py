"""Agent modify runs: decisions, change sets, rollback and the run guard's blocks."""

TEST_ENVIRONMENT = "Revit"
TEST_LEVEL = "Integration"


import os
import os.path as op
import shutil

from pyrevit import DB
from pyrevit.labs import PyRevit

import agent_harness as harness
from agent_harness import AgentRequestError, TestCase, run

OTHER_LEVEL_SCRIPT = (
    "other = [d for d in app.Documents if d.Title == inputs['title']][0]\n"
    "t = DB.Transaction(other, 'touch other')\nt.Start()\n"
    "DB.Level.Create(other, inputs['elevation'])\nt.Commit()\n"
)


def _modify(script, dry_run=False, **kwargs):
    return run(
        script, mode="dry_run" if dry_run else "modify", title="Agent test", **kwargs
    )


def _wall():
    return harness.session().wall_ids[0]


def _levels_at(document, elevation):
    return [
        level.Id
        for level in DB.FilteredElementCollector(document).OfClass(DB.Level)
        if abs(level.Elevation - elevation) < 1e-6
    ]


def _delete_levels_at(document, elevation):
    ids = _levels_at(document, elevation)
    if not ids:
        return
    transaction = DB.Transaction(document, "Agent test cleanup")
    transaction.Start()
    for element_id in ids:
        document.Delete(element_id)
    transaction.Commit()


class DecisionTests(TestCase):
    """Whether a modify run is committed or rolled back, by mode and policy."""

    def test_dry_run_reports_the_change_and_rolls_it_back(self):
        """A dry run reports the modified element and leaves the model unchanged."""
        before = harness.comment(_wall())
        response = _modify(
            harness.set_comment_script(),
            dry_run=True,
            inputs={"id": _wall(), "text": "agent-dry"},
        )
        self.assertEqual("rolled_back", response["decision"])
        self.assertEqual(1, response["changes"]["modified_count"])
        self.assertEqual(before, harness.comment(_wall()))

    def test_auto_policy_commits_the_change(self):
        """Under policy auto a modify run is committed."""
        response = _modify(
            harness.set_comment_script(), inputs={"id": _wall(), "text": "agent-auto"}
        )
        self.assertEqual("committed", response["decision"])
        self.assertEqual("agent-auto", harness.comment(_wall()))

    def test_change_set_records_added_and_deleted_elements(self):
        """The change set counts an added and then a deleted element."""
        added = _modify(
            "t = DB.Transaction(doc, 'add level')\nt.Start()\n"
            "level = DB.Level.Create(doc, 987.0)\nt.Commit()\nresult = level.Id.Value if hasattr(level.Id, 'Value') else level.Id.IntegerValue\n"
        )
        self.assertEqual(1, added["changes"]["added_count"])
        deleted = _modify(
            "t = DB.Transaction(doc, 'delete level')\nt.Start()\n"
            "doc.Delete({element})\nt.Commit()\n".format(
                element=harness.INPUT_ELEMENT_ID
            ),
            inputs={"id": added["result"]},
        )
        self.assertEqual(1, deleted["changes"]["deleted_count"])

    def test_readonly_policy_refuses_modify_runs_but_allows_dry_runs(self):
        """Policy readonly refuses a modify run and still allows a dry run."""
        before = harness.comment(_wall())
        with harness.policy("readonly"):
            with self.assertRaises(AgentRequestError) as raised:
                _modify(
                    harness.set_comment_script(),
                    inputs={"id": _wall(), "text": "agent-readonly"},
                )
            dry = _modify(
                harness.set_comment_script(),
                dry_run=True,
                inputs={"id": _wall(), "text": "agent-readonly"},
            )
        self.assertEqual("policy_readonly", raised.exception.code)
        self.assertEqual("ok", dry["status"])
        self.assertEqual(before, harness.comment(_wall()))


class PolicyTests(TestCase):
    """How the policy at the start and at the end of a run decides it."""

    def test_a_modify_run_with_nothing_to_change_reports_no_changes(self):
        """A modify run that changes nothing is reported as no_changes."""
        response = _modify("result = 'nothing to do'")
        self.assertEqual("ok", response["status"])
        self.assertEqual("no_changes", response["decision"])

    def test_auto_policy_reports_that_nobody_was_asked(self):
        """A committed run under policy auto says its approval was auto."""
        response = _modify(
            harness.set_comment_script(),
            inputs={"id": _wall(), "text": "agent-approval"},
        )
        self.assertEqual("committed", response["decision"])
        self.assertEqual("auto", response["approval"])

    def test_a_policy_switched_to_readonly_during_the_run_rolls_it_back(self):
        """The policy is read again before committing, so a run can't outlive a stricter policy."""
        before = harness.comment(_wall())
        try:
            response = _modify(
                "from pyrevit.labs import PyRevit\n"
                "PyRevit.PyRevitConfigs.SetAgentPolicy('readonly')\n"
                + harness.set_comment_script(),
                inputs={"id": _wall(), "text": "agent-too-late"},
            )
        finally:
            PyRevit.PyRevitConfigs.SetAgentPolicy("auto")
        self.assertEqual("rejected", response["status"])
        self.assertEqual("policy_readonly", response["error"]["type"])
        self.assertEqual("rolled_back", response["decision"])
        self.assertEqual(before, harness.comment(_wall()))

    def test_a_policy_changed_outside_revit_applies_to_the_next_request(self):
        """The command pyrevit configs agent policy takes effect without reloading pyRevit."""
        if not op.exists(harness.CLI):
            self.skipTest("bin/pyrevit.exe is not built.")
        before = harness.comment(_wall())
        try:
            harness.run_cli("configs", "agent", "policy", "readonly")
            with self.assertRaises(AgentRequestError) as raised:
                _modify(
                    harness.set_comment_script(),
                    inputs={"id": _wall(), "text": "agent-outside"},
                )
            unchanged = harness.comment(_wall())
        finally:
            harness.run_cli("configs", "agent", "policy", "auto")
        self.assertEqual("policy_readonly", raised.exception.code)
        self.assertEqual(before, unchanged)
        restored = _modify(
            harness.set_comment_script(),
            inputs={"id": _wall(), "text": "agent-restored"},
        )
        self.assertEqual("committed", restored["decision"])


class RollbackTests(TestCase):
    """Runs that fail must leave the model as it was."""

    def test_error_after_a_committed_transaction_rolls_back_the_run(self):
        """An error after a committed transaction rolls the whole run back."""
        before = harness.comment(_wall())
        response = _modify(
            harness.set_comment_script() + "raise ValueError('boom')\n",
            inputs={"id": _wall(), "text": "agent-half"},
        )
        self.assertEqual("error", response["status"])
        self.assertEqual(before, harness.comment(_wall()))

    def test_transaction_left_open_is_rolled_back_without_crashing(self):
        """A transaction the script leaves open is rolled back and reported, and Revit keeps working."""
        before = harness.comment(_wall())
        response = _modify(
            "t = DB.Transaction(doc, 'left open')\nt.Start()\n"
            "doc.GetElement({element}).get_Parameter({}).Set('agent-open')\n".format(
                harness.COMMENTS, element=harness.INPUT_ELEMENT_ID
            ),
            inputs={"id": _wall()},
        )
        self.assertEqual("transaction_left_open", response["error"]["type"])
        self.assertEqual(before, harness.comment(_wall()))
        self.assertFalse(harness.session().project.IsModifiable)

    def test_function_local_transaction_is_rolled_back_after_an_error(self):
        """An error cannot orphan a transaction that only a helper function can reach."""
        before = harness.comment(_wall())
        response = _modify(
            "def change():\n"
            "    transaction = DB.Transaction(doc, 'helper transaction')\n"
            "    transaction.Start()\n"
            "    doc.GetElement({element}).get_Parameter({}).Set('agent-local')\n"
            "    raise ValueError('boom')\n"
            "change()\n".format(harness.COMMENTS, element=harness.INPUT_ELEMENT_ID),
            inputs={"id": _wall()},
        )
        self.assertEqual("ValueError", response["error"]["type"])
        self.assertEqual(before, harness.comment(_wall()))
        self.assertFalse(harness.session().project.IsModifiable)

    def test_function_local_transaction_left_open_on_return_is_rolled_back(self):
        """A helper that returns with its transaction still open cannot orphan it."""
        before = harness.comment(_wall())
        response = _modify(
            "def change():\n"
            "    transaction = DB.Transaction(doc, 'helper transaction')\n"
            "    transaction.Start()\n"
            "    doc.GetElement({element}).get_Parameter({}).Set('agent-local')\n"
            "change()\n".format(harness.COMMENTS, element=harness.INPUT_ELEMENT_ID),
            inputs={"id": _wall()},
        )
        self.assertEqual("transaction_left_open", response["error"]["type"])
        self.assertEqual(before, harness.comment(_wall()))
        self.assertFalse(harness.session().project.IsModifiable)

    def test_timeout_in_a_helper_rolls_back_its_open_transaction(self):
        """A timeout inside a helper still finds the transaction only that helper holds."""
        before = harness.comment(_wall())
        response = _modify(
            "def change():\n"
            "    transaction = DB.Transaction(doc, 'helper transaction')\n"
            "    transaction.Start()\n"
            "    doc.GetElement({element}).get_Parameter({}).Set('agent-local')\n"
            "    while True:\n"
            "        pass\n"
            "change()\n".format(harness.COMMENTS, element=harness.INPUT_ELEMENT_ID),
            inputs={"id": _wall()},
            timeout=2,
        )
        self.assertEqual("timeout", response["error"]["type"])
        self.assertEqual(before, harness.comment(_wall()))
        self.assertFalse(harness.session().project.IsModifiable)

    def test_nonzero_system_exit_rolls_back_a_modify_run(self):
        """A failing explicit exit rolls the guarded run back."""
        before = harness.comment(_wall())
        response = _modify(
            harness.set_comment_script() + "raise SystemExit(1)\n",
            inputs={"id": _wall(), "text": "agent-exit"},
        )
        self.assertEqual("SystemExit", response["error"]["type"])
        self.assertEqual(before, harness.comment(_wall()))

    def test_timeout_rolls_back_a_modify_run(self):
        """A modify run past its timeout is stopped and rolled back."""
        response = _modify("while True:\n    pass\n", timeout=3)
        self.assertEqual("timeout", response["error"]["type"])


class SessionDocumentTests(TestCase):
    """A modify run may change the session's other documents; a query or dry run keeps nothing."""

    def setUp(self):
        """Add the scratch session's other project to the agent session."""
        scratch = harness.session()
        try:
            scratch.activate(scratch.other_path)
            harness.add_document()
        finally:
            scratch.activate(scratch.project_path)

    def tearDown(self):
        """Delete the levels a kept run left, and put back the session every test starts from."""
        scratch = harness.session()
        _delete_levels_at(scratch.other, 53.0)
        _delete_levels_at(scratch.project, 54.0)
        harness.restore_session()

    def test_a_run_keeps_its_changes_to_another_session_document(self):
        """The run's own document and the other session document both keep its changes."""
        scratch = harness.session()
        response = _modify(
            "t = DB.Transaction(doc, 'touch project')\nt.Start()\n"
            "DB.Level.Create(doc, 54.0)\nt.Commit()\n" + OTHER_LEVEL_SCRIPT,
            inputs={"title": scratch.other_title, "elevation": 53.0},
        )
        [other] = response["changes"]["other_documents"]
        self.assertEqual("committed", response["decision"])
        self.assertTrue(other["in_session"])
        self.assertTrue(other["kept"])
        self.assertEqual(1, len(_levels_at(scratch.other, 53.0)))
        self.assertEqual(1, len(_levels_at(scratch.project, 54.0)))
        self.assertEqual("active", harness.session_status()["state"])

    def test_a_run_may_change_only_another_session_document(self):
        """Changing nothing in its own document, the run still keeps what it changed elsewhere."""
        scratch = harness.session()
        response = _modify(
            OTHER_LEVEL_SCRIPT, inputs={"title": scratch.other_title, "elevation": 53.0}
        )
        self.assertEqual("committed", response["decision"])
        self.assertEqual(1, len(_levels_at(scratch.other, 53.0)))

    def test_a_dry_run_rolls_back_session_documents_too(self):
        """A dry run keeps nothing, in any document."""
        scratch = harness.session()
        response = _modify(
            OTHER_LEVEL_SCRIPT,
            dry_run=True,
            inputs={"title": scratch.other_title, "elevation": 53.0},
        )
        [other] = response["changes"]["other_documents"]
        self.assertFalse(other["kept"])
        self.assertTrue(other["rolled_back"])
        self.assertEqual([], _levels_at(scratch.other, 53.0))

    def test_a_query_that_changes_a_session_document_fails_without_pausing(self):
        """A query changes nothing, so it fails as one that changed the model, not another document."""
        scratch = harness.session()
        response = harness.run(
            OTHER_LEVEL_SCRIPT, inputs={"title": scratch.other_title, "elevation": 53.0}
        )
        self.assertEqual("query_modified_model", response["error"]["type"])
        self.assertEqual([], _levels_at(scratch.other, 53.0))
        self.assertEqual("active", harness.session_status()["state"])


class OpenedDocumentTests(TestCase):
    """Documents a run opens: kept in the session after a modify run that went through, closed otherwise."""

    def tearDown(self):
        """End the session that holds the opened documents, which closes them, and start over."""
        harness.restore_session()

    def _copy(self, name):
        copy = op.join(harness.session().folder, name + ".rvt")
        shutil.copyfile(harness.session().other_path, copy)
        return copy

    def _open_titles(self):
        return [document.Title for document in harness.session().app.Documents]

    def test_a_document_a_modify_run_opens_stays_open_in_the_session(self):
        """A modify run that changes nothing keeps what it opened, and later runs name it by key."""
        copy = self._copy("kept")
        response = _modify(
            "app.OpenDocumentFile(inputs['path'])\n", inputs={"path": copy}
        )
        self.assertEqual("no_changes", response["decision"])
        [opened] = response["opened_documents"]
        self.assertEqual("kept", opened["title"])
        entry = [
            document
            for document in harness.session_status()["documents"]
            if document["key"] == opened["key"]
        ][0]
        self.assertTrue(entry["opened_by_agent"])
        result = harness.run("result = doc.Title", document=opened["key"])["result"]
        self.assertEqual("kept", result)

    def test_ending_the_session_closes_the_documents_agents_opened(self):
        """Without a window the user could close it with, an agent's document closes with the session."""
        copy = self._copy("closed-at-end")
        _modify("app.OpenDocumentFile(inputs['path'])\n", inputs={"path": copy})
        kept = "closed-at-end" in self._open_titles()
        harness.end_session()
        self.assertTrue(kept)
        self.assertNotIn("closed-at-end", self._open_titles())

    def test_a_dry_run_closes_the_documents_it_opens(self):
        """A dry run leaves nothing behind, so what it opened closes when it ends."""
        copy = self._copy("dry")
        response = _modify(
            "app.OpenDocumentFile(inputs['path'])\n",
            dry_run=True,
            inputs={"path": copy},
        )
        self.assertEqual([], response["opened_documents"])
        self.assertEqual(["dry"], response["closed_documents"])
        self.assertNotIn("dry", self._open_titles())

    def test_a_query_closes_the_documents_it_opens(self):
        """A query changes nothing that lasts, so what it opened closes when it ends."""
        copy = self._copy("read")
        response = harness.run(
            "result = app.OpenDocumentFile(inputs['path']).Title", inputs={"path": copy}
        )
        self.assertEqual("read", response["result"])
        self.assertEqual(["read"], response["closed_documents"])
        self.assertNotIn("read", self._open_titles())


class BlockTests(TestCase):
    """Operations the run guard blocks or reports."""

    def tearDown(self):
        """Resume the session a run that changed another document paused."""
        harness.restore_session()

    def test_save_as_of_the_active_document_writes_no_file(self):
        """Save As of the active document writes no file."""
        target = op.join(harness.session().folder, "save-as.rvt")
        response = _modify(
            "options = DB.SaveAsOptions()\noptions.OverwriteExistingFile = True\ndoc.SaveAs(inputs['path'], options)\n",
            inputs={"path": target},
        )
        self.assertNotEqual("ok", response["status"])
        self.assertFalse(op.exists(target))

    def test_file_export_is_blocked(self):
        """A DWG export is blocked and writes nothing."""
        folder = op.join(harness.session().folder, "export")
        os.makedirs(folder)
        response = _modify(
            "from System.Collections.Generic import List\nviews = List[DB.ElementId]()\n"
            "views.Add(doc.ActiveView.Id)\ndoc.Export(inputs['folder'], 'agent', views, DB.DWGExportOptions())\n",
            inputs={"folder": folder},
        )
        blocked = [
            entry
            for entry in response["blocked"]
            if entry["operation"] == "file_export"
        ]
        self.assertTrue(blocked)
        self.assertTrue(op.normcase(blocked[0]["path"]).startswith(op.normcase(folder)))
        self.assertEqual([], os.listdir(folder))

    def test_export_into_export_dir_is_allowed_and_listed(self):
        """An image export with FilePath = export_dir is written inside it and listed."""
        response = _modify(
            "import os\nfrom System.Collections.Generic import List\n"
            "views = List[DB.ElementId]()\nviews.Add(doc.ActiveView.Id)\n"
            "options = DB.ImageExportOptions()\n"
            "options.ExportRange = DB.ExportRange.SetOfViews\n"
            "options.SetViewsAndSheets(views)\n"
            "options.FilePath = export_dir\n"
            "options.HLRandWFViewsFileType = DB.ImageFileType.PNG\n"
            "options.ZoomType = DB.ZoomFitType.FitToPage\n"
            "options.PixelSize = 256\n"
            "doc.ExportImage(options)\n"
            "result = export_dir.endswith(os.sep)\n",
        )
        self.assertEqual("ok", response["status"])
        self.assertTrue(response["result"])
        self.assertFalse(response.get("blocked"))
        exports = response["exports"]
        self.assertTrue(exports)
        folder = op.normcase(op.join(response["run_dir"], "exports"))
        for path in exports:
            self.assertTrue(op.isfile(path))
            self.assertTrue(op.normcase(path).startswith(folder))

    def test_background_export_is_blocked_into_export_dir_too(self):
        """A background PDF export is cancelled as background_export and writes nothing."""
        response = _modify(
            "from System.Collections.Generic import List\n"
            "if not hasattr(DB, 'PDFExportOptions') or not hasattr(DB.PDFExportOptions, 'SetExportInBackground'):\n"
            "    result = 'unsupported'\n"
            "else:\n"
            "    views = List[DB.ElementId]()\n    views.Add(doc.ActiveView.Id)\n"
            "    options = DB.PDFExportOptions()\n    options.Combine = False\n"
            "    options.SetExportInBackground(True)\n"
            "    doc.Export(export_dir, views, options)\n"
            "    result = 'exported'\n",
        )
        if response.get("result") == "unsupported":
            self.skipTest("Background export needs Revit 2025 or later.")
        blocked = [
            entry
            for entry in response.get("blocked", [])
            if entry["operation"] == "background_export"
        ]
        self.assertEqual(1, len(blocked))
        self.assertTrue(blocked[0]["path"])
        self.assertFalse(response.get("exports"))

    def test_document_opened_in_the_background_cannot_be_saved_and_is_closed(self):
        """A document the run opens can't be saved, and it is closed after the run."""
        copy = op.join(harness.session().folder, "background.rvt")
        shutil.copyfile(harness.session().other_path, copy)
        stamp = os.path.getmtime(copy)
        response = _modify(
            "other = app.OpenDocumentFile(inputs['path'])\n"
            "t = DB.Transaction(other, 'touch')\nt.Start()\nDB.Level.Create(other, 50.0)\nt.Commit()\nother.Save()\n",
            inputs={"path": copy},
        )
        self.assertIn("save", [entry["operation"] for entry in response["blocked"]])
        self.assertEqual(stamp, os.path.getmtime(copy))
        harness.restore_session()
        titles = [
            document["title"]
            for document in harness.request("get_context")["open_documents"]
        ]
        self.assertNotIn("background", titles)

    def test_document_created_by_a_run_cannot_be_saved(self):
        """A document the run creates can't be saved."""
        target = op.join(harness.session().folder, "created.rvt")
        response = _modify(
            "created = app.NewProjectDocument(DB.UnitSystem.Metric)\n"
            "options = DB.SaveAsOptions()\noptions.OverwriteExistingFile = True\n"
            "created.SaveAs(inputs['path'], options)\n",
            inputs={"path": target},
        )
        self.assertIn("save_as", [entry["operation"] for entry in response["blocked"]])
        self.assertFalse(op.exists(target))

    def test_change_to_another_open_document_fails_rolls_back_and_pauses(self):
        """Changing an open document outside the session fails the run, rolls it back and pauses the session."""
        title = harness.session().other_title
        levels = "result = DB.FilteredElementCollector([d for d in app.Documents if d.Title == inputs['title']][0]).OfClass(DB.Level).GetElementCount()"
        before = harness.run(levels, inputs={"title": title})["result"]
        response = _modify(
            "other = [d for d in app.Documents if d.Title == inputs['title']][0]\n"
            "t = DB.Transaction(other, 'touch other')\nt.Start()\nDB.Level.Create(other, 50.0)\nt.Commit()\n",
            inputs={"title": title},
        )
        self.assertEqual("other_document_modified", response["error"]["type"])
        outcome = response["changes"]["other_documents"][0]
        self.assertEqual(title, outcome["document"])
        self.assertTrue(outcome["rolled_back"])
        with self.assertRaises(AgentRequestError) as raised:
            harness.request("get_context")
        self.assertEqual("paused_by_host", raised.exception.code)
        self.assertIn(title, raised.exception.message)
        self.assertIn(title, harness.session_status()["paused_reason"])
        harness.resume_session()
        self.assertEqual(before, harness.run(levels, inputs={"title": title})["result"])

    def test_a_failing_run_that_changed_another_document_still_pauses(self):
        """A script that changes a document outside the session and then raises still pauses the session."""
        title = harness.session().other_title
        response = _modify(
            "other = [d for d in app.Documents if d.Title == inputs['title']][0]\n"
            "t = DB.Transaction(other, 'touch other')\nt.Start()\nDB.Level.Create(other, 51.0)\nt.Commit()\n"
            "raise ValueError('after touching the other document')\n",
            inputs={"title": title},
        )
        self.assertEqual("ValueError", response["error"]["type"])
        self.assertTrue(response["changes"]["other_documents"][0]["rolled_back"])
        self.assertTrue(any("paused" in warning for warning in response["warnings"]))
        with self.assertRaises(AgentRequestError) as raised:
            harness.request("get_context")
        self.assertEqual("paused_by_host", raised.exception.code)

    def test_in_an_automatic_session_a_run_keeps_changes_to_any_open_document(self):
        """Every open document is in a session that started automatically, so the change is kept."""
        harness.end_session()
        harness.set_session_start("auto")
        scratch = harness.session()
        try:
            response = _modify(
                OTHER_LEVEL_SCRIPT,
                inputs={"title": scratch.other_title, "elevation": 52.0},
            )
            [other] = response["changes"]["other_documents"]
            self.assertEqual("committed", response["decision"])
            self.assertTrue(other["kept"])
            self.assertEqual(1, len(_levels_at(scratch.other, 52.0)))
            self.assertEqual("active", harness.session_status()["state"])
        finally:
            _delete_levels_at(scratch.other, 52.0)

    def test_warnings_are_reported(self):
        """Revit warnings raised during a run are reported as failures."""
        response = _modify(
            "level = DB.FilteredElementCollector(doc).OfClass(DB.Level).FirstElement()\n"
            "line = DB.Line.CreateBound(DB.XYZ(500, 500, 0), DB.XYZ(520, 500, 0))\n"
            "t = DB.Transaction(doc, 'walls')\nt.Start()\n"
            "DB.Wall.Create(doc, line, level.Id, False)\nDB.Wall.Create(doc, line, level.Id, False)\nt.Commit()\n",
            dry_run=True,
        )
        self.assertIn(
            "Warning", [failure["severity"] for failure in response["failures"]]
        )
