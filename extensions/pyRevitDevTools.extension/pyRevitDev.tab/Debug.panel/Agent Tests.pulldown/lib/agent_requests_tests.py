"""Agent host requests other than runs: context, inspection, presentation and capture."""

TEST_ENVIRONMENT = "Revit"
TEST_LEVEL = "Integration"


import os.path as op
import shutil
from unittest import skipUnless

import agent_harness as harness
from agent_harness import AgentRequestError, TestCase, request
from pyrevit import UI
from pyrevit.loader import sessionmgr

APPROVAL_PROMPT = "pyRevit Agent"
PNG_SIGNATURE = b"\x89PNG"


class ContextTests(TestCase):
    """The get_context request and request-level errors."""

    def test_context_names_the_scratch_documents(self):
        """get_context reports the active and the other open scratch document."""
        context = request("get_context")
        titles = [document["title"] for document in context["open_documents"]]
        self.assertEqual(harness.session().project_title, context["document"]["title"])
        self.assertIn(harness.session().other_title, titles)

    def test_context_gives_each_open_document_a_lasting_key(self):
        """Every open document has its own key, the active one's matches, and keys stay put."""
        first = request("get_context")
        keys = [document["key"] for document in first["open_documents"]]
        self.assertEqual(len(keys), len(set(keys)))
        active = [doc for doc in first["open_documents"] if doc["active"]]
        self.assertEqual(active[0]["key"], first["document"]["key"])
        second = request("get_context")
        self.assertEqual(keys, [doc["key"] for doc in second["open_documents"]])

    def test_a_reopened_document_gets_a_new_key(self):
        """A closed document's key names nothing, and reopening the file gives a new one."""
        scratch = harness.session()
        path = scratch.create_extra("agent-test-keys.rvt")
        opened = scratch.uiapp.Application.OpenDocumentFile(path)
        try:
            first = harness.key_of(path)
        finally:
            opened.Close(False)
        open_keys = [doc["key"] for doc in request("get_context")["open_documents"]]
        self.assertNotIn(first, open_keys)
        reopened = scratch.uiapp.Application.OpenDocumentFile(path)
        try:
            self.assertNotEqual(first, harness.key_of(path))
        finally:
            reopened.Close(False)

    def test_create_project_saves_and_activates_a_new_document(self):
        """create_project writes the file, opens it and makes it the active document."""
        scratch = harness.session()
        template = scratch.app.DefaultProjectTemplate
        if not (template and op.exists(template)):
            self.skipTest("this Revit has no default project template")
        path = op.join(scratch.folder, "agent-test-created.rvt")
        scratch.extra_paths.append(path)
        try:
            approve = harness.answer_prompts(APPROVAL_PROMPT, harness.YES)
            with harness.policy("ask"), approve as pressed:
                context = request("create_project", path=path)
            self.assertTrue(pressed)
            self.assertTrue(op.exists(path))
            self.assertEqual("agent-test-created", context["document"]["title"])
            self.assertEqual(
                "agent-test-created", request("get_context")["document"]["title"]
            )
        finally:
            scratch.activate(scratch.project_path)
            for document in list(scratch.app.Documents):
                if op.normcase(str(document.PathName)) == op.normcase(path):
                    document.Close(False)

    def test_create_project_refuses_an_existing_file(self):
        """create_project never overwrites: an existing path is invalid_params."""
        scratch = harness.session()
        template = scratch.app.DefaultProjectTemplate
        if not (template and op.exists(template)):
            self.skipTest("this Revit has no default project template")
        approve = harness.answer_prompts(APPROVAL_PROMPT, harness.YES)
        with harness.policy("ask"), approve as pressed:
            with self.assertRaises(AgentRequestError) as refused:
                request("create_project", path=scratch.other_path)
        self.assertTrue(pressed)
        self.assertEqual("invalid_params", refused.exception.code)
        self.assertEqual(
            scratch.project_title, request("get_context")["document"]["title"]
        )

    def test_open_document_shows_an_open_file_without_adding_it(self):
        """open_document activates a file that is already open and leaves it out of the session."""
        scratch = harness.session()
        try:
            approve = harness.answer_prompts(APPROVAL_PROMPT, harness.YES)
            with harness.policy("ask"), approve as pressed:
                context = request("open_document", path=scratch.other_path)
            self.assertTrue(pressed)
            self.assertEqual(scratch.other.Title, context["document"]["title"])
            self.assertFalse(context["document"]["in_session"])
            self.assertEqual([scratch.project.Title], harness.session_titles())
        finally:
            scratch.activate(scratch.project_path)

    def test_open_document_declined_opens_nothing(self):
        """No on the open_document prompt is declined, and the file stays closed."""
        scratch = harness.session()
        path = op.join(scratch.folder, "agent-test-declined.rvt")
        shutil.copyfile(scratch.other_path, path)
        scratch.extra_paths.append(path)
        try:
            decline = harness.answer_prompts(APPROVAL_PROMPT, harness.NO)
            with harness.policy("ask"), decline as pressed:
                with self.assertRaises(AgentRequestError) as refused:
                    request("open_document", path=path)
            self.assertTrue(pressed)
            self.assertEqual("declined", refused.exception.code)
            open_paths = [
                op.normcase(str(doc.PathName)) for doc in scratch.app.Documents
            ]
            self.assertNotIn(op.normcase(path), open_paths)
        finally:
            scratch.activate(scratch.project_path)
            for document in list(scratch.app.Documents):
                if op.normcase(str(document.PathName)) == op.normcase(path):
                    document.Close(False)

    def test_context_reports_both_engines(self):
        """get_context reports IronPython and CPython as available."""
        engines = request("get_context")["scripting"]["engines"]
        for engine in harness.ENGINES:
            self.assertTrue(engines[engine]["available"], engine)

    @skipUnless(harness.CPYTHON_HOST, "only a CPython command can nest a CPython run")
    def test_cpython_run_from_a_cpython_command_is_refused(self):
        """A CPython run requested from a CPython command is refused instead of crashing Revit."""
        with self.assertRaises(AgentRequestError) as raised:
            harness.run("result = 1", engine="cpython")
        self.assertEqual("nested_cpython", raised.exception.code)

    @skipUnless(
        harness.CPYTHON_HOST, "only a CPython command can nest a CPython command"
    )
    def test_cpython_command_started_from_a_cpython_command_fails_cleanly(self):
        """A CPython command started from a CPython command fails instead of crashing Revit."""
        command = sessionmgr.find_pyrevitcmd(
            "pyrevitdevtools_pyrevitdev_debug_enginetests_testcpythonengine"
        )
        self.assertIsNotNone(command)
        result, _message = sessionmgr.execute_command_cls(command, exec_from_ui=False)
        self.assertEqual(UI.Result.Cancelled, result)

    def test_unknown_method_is_rejected(self):
        """An unknown method comes back as method_not_found."""
        with self.assertRaises(AgentRequestError) as raised:
            request("no_such_method")
        self.assertEqual("method_not_found", raised.exception.code)


class InspectTests(TestCase):
    """The inspect_elements request."""

    def test_inspect_describes_elements_and_missing_ids(self):
        """inspect_elements returns parameters, and found=false for a bad id."""
        wall = harness.session().wall_ids[0]
        elements = request("inspect_elements", ids=[wall, 999999999])["elements"]
        self.assertEqual("Wall", elements[0]["class"])
        self.assertTrue(elements[0]["parameters"])
        self.assertFalse(elements[1]["found"])

    def test_inspect_can_skip_parameters(self):
        """inspect_elements with parameters=false leaves the parameters out."""
        wall = harness.session().wall_ids[0]
        element = request("inspect_elements", ids=[wall], parameters=False)["elements"][
            0
        ]
        self.assertNotIn("parameters", element)

    def test_inspect_reads_the_named_document_while_another_is_active(self):
        """inspect_elements reads the document it names, whether or not it is active."""
        scratch = harness.session()
        key = harness.key_of(scratch.project_path)
        try:
            scratch.activate(scratch.other_path)
            response = request(
                "inspect_elements", ids=scratch.wall_ids[:1], document=key
            )
        finally:
            scratch.activate(scratch.project_path)
        self.assertTrue(response["elements"][0]["found"])
        self.assertEqual(key, response["document"]["key"])


class ShowTests(TestCase):
    """The show request."""

    def test_show_selects_isolates_hides_and_resets(self):
        """The show request runs every action, and a selection is visible in the context."""
        ids = harness.session().wall_ids[:1]
        self.assertEqual(1, request("show", action="select", ids=ids)["count"])
        self.assertIn(ids[0], request("get_context")["selection"]["ids"])
        for action in ("isolate", "hide"):
            request("show", action=action, ids=ids, zoom=False)
        self.assertTrue(request("show", action="reset")["reset"])

    def test_show_by_category(self):
        """The show request can isolate a whole category."""
        result = request("show", action="isolate", categories=["OST_Walls"])
        self.assertGreater(result["count"], 0)
        request("show", action="reset")

    def test_show_needs_its_document_to_be_active(self):
        """The show request works in the active view, so it refuses an inactive document."""
        scratch = harness.session()
        key = harness.key_of(scratch.project_path)
        try:
            scratch.activate(scratch.other_path)
            with self.assertRaises(AgentRequestError) as raised:
                request("show", action="select", ids=scratch.wall_ids[:1], document=key)
        finally:
            scratch.activate(scratch.project_path)
        self.assertEqual("wrong_document", raised.exception.code)

    def test_show_does_not_confirm_the_path_of_a_document_outside_the_session(self):
        """Regression for #4518: a link with a right or a wrong path gets the same refusal."""
        scratch = harness.session()
        key = harness.key_of(scratch.project_path)
        refusals = []
        try:
            scratch.activate(scratch.other_path)
            for path in (scratch.other_path, scratch.other_path + ".wrong"):
                with self.assertRaises(AgentRequestError) as raised:
                    request(
                        "show",
                        action="select",
                        ids=scratch.wall_ids[:1],
                        document=key,
                        link_document={"path": path},
                    )
                refusals.append((raised.exception.code, raised.exception.message))
        finally:
            scratch.activate(scratch.project_path)
        self.assertEqual("wrong_document", refusals[0][0])
        self.assertEqual(refusals[0], refusals[1])

    def test_show_refuses_a_link_that_does_not_match_its_document(self):
        """A link whose path isn't the active document's is refused as stale."""
        scratch = harness.session()
        with self.assertRaises(AgentRequestError) as raised:
            request(
                "show",
                action="select",
                ids=scratch.wall_ids[:1],
                document=harness.key_of(scratch.project_path),
                link_document={"path": scratch.project_path + ".wrong"},
            )
        self.assertEqual("stale_link", raised.exception.code)


class CaptureTests(TestCase):
    """The capture request."""

    def test_capture_modes_write_pngs(self):
        """The capture request writes a PNG in export and viewport mode."""
        for mode in ("export", "viewport"):
            result = request("capture", mode=mode, width=400)
            with open(result["path"], "rb") as handle:
                self.assertEqual(PNG_SIGNATURE, handle.read(4), mode)

    def test_framed_capture_leaves_no_view_behind(self):
        """A framed 3D capture uses a temporary view and removes it."""
        count = "result = DB.FilteredElementCollector(doc).OfClass(DB.View3D).GetElementCount()"
        before = harness.run(count)["result"]
        result = request(
            "capture",
            view="3d",
            direction="northwest",
            elements=harness.session().wall_ids,
            width=320,
        )
        self.assertTrue(op.exists(result["path"]))
        self.assertEqual(before, harness.run(count)["result"])

    def test_a_capture_refuses_a_document_that_isnt_active(self):
        """Revit switches to any document it renders, so even an export needs the document active."""
        scratch = harness.session()
        key = harness.key_of(scratch.project_path)
        codes = []
        try:
            scratch.activate(scratch.other_path)
            for params in (dict(view="3d"), dict(mode="viewport")):
                with self.assertRaises(AgentRequestError) as raised:
                    request("capture", width=320, document=key, **params)
                codes.append(raised.exception.code)
            still_active = scratch.uiapp.ActiveUIDocument.Document.Title
        finally:
            scratch.activate(scratch.project_path)
        self.assertEqual(["wrong_document", "wrong_document"], codes)
        self.assertEqual(scratch.other.Title, still_active)

    def test_unknown_view_is_reported(self):
        """The capture request for a missing view comes back as view_not_found."""
        with self.assertRaises(AgentRequestError) as raised:
            request("capture", view="No Such View")
        self.assertEqual("view_not_found", raised.exception.code)


class ApiLookupTests(TestCase):
    """The lookup_api request, which needs no Revit API thread."""

    def test_lookup_finds_nested_classes(self):
        """lookup_api resolves Room to DB.Architecture.Room."""
        found = request("lookup_api", name="Room")
        self.assertEqual("Autodesk.Revit.DB.Architecture.Room", found["full_name"])
