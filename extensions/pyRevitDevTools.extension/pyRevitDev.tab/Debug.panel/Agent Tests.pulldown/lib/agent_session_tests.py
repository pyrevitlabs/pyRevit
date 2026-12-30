"""Agent sessions: the user's consent in Revit, checked on every model request.

``run_suites`` makes sessions start in the panel and starts one on the scratch
project before the modules run. Every test here restores that session when it ends.
"""

TEST_ENVIRONMENT = "Revit"
TEST_LEVEL = "Integration"

import os.path as op

import agent_harness as harness
from agent_harness import AgentRequestError, TestCase
from pyrevit import DB, revit

SELF_GRANT_SCRIPT = (
    "from System import Array, Object\n"
    "from System.Reflection import BindingFlags\n"
    "from pyrevit.coreutils import assmutils\n"
    "from pyrevit.runtime import RUNTIME_ASSM\n"
    "sessions = assmutils.find_type_by_name(\n"
    "    RUNTIME_ASSM, 'PyRevitLabs.PyRevit.Runtime.Agent.AgentSessions')\n"
    "sessions.GetMethod('Pause').Invoke(None, None)\n"
    "names = ('Start', 'Add', 'Resume', 'Configure', 'SetSessionStart')\n"
    "public = [name for name in names if len(sessions.GetMember(name)) > 0]\n"
    "hidden = BindingFlags.NonPublic | BindingFlags.Static\n"
    "try:\n"
    "    sessions.GetMethod('Resume', hidden).Invoke(None, Array[Object]([None]))\n"
    "    resumed = 'allowed'\n"
    "except Exception:\n"
    "    resumed = 'refused'\n"
    "sessions.GetMethod('Configure', hidden).Invoke(\n"
    "    None, Array[Object]([__revit__, 'auto']))\n"
    "result = [public, resumed]\n"
)

END_SCRIPT = (
    "from pyrevit.coreutils import assmutils\n"
    "from pyrevit.runtime import RUNTIME_ASSM\n"
    "sessions = assmutils.find_type_by_name(\n"
    "    RUNTIME_ASSM, 'PyRevitLabs.PyRevit.Runtime.Agent.AgentSessions')\n"
    "try:\n"
    "    sessions.GetMethod('End').Invoke(None, None)\n"
    "    result = 'allowed'\n"
    "except Exception:\n"
    "    result = 'refused'\n"
)

APPROVAL_PROMPT = "pyRevit Agent"


class SessionTests(TestCase):
    """Starting, pausing and ending a session, and what each state lets through."""

    def tearDown(self):
        """Put back the session every test starts from."""
        harness.restore_session()

    def test_the_session_is_on_the_active_scratch_project(self):
        """The suite's session is active, started by the user, and names its document."""
        status = harness.session_status()
        self.assertEqual("active", status["state"])
        self.assertEqual("user", status["start"])
        self.assertFalse(status["automatic"])
        self.assertEqual([harness.session().project.Title], harness.session_titles())

    def test_ping_and_get_context_report_the_session(self):
        """Clients see the session without asking for it separately."""
        session_id = harness.session_status()["id"]
        self.assertEqual(session_id, harness.request("ping")["session"]["id"])
        context = harness.request("get_context")
        self.assertEqual(session_id, context["agent"]["session"]["id"])

    def test_a_paused_session_refuses_model_requests_until_resumed(self):
        """A pause over the pipe refuses model requests as the agent's, while ping and lookups stay open."""
        harness.request("pause_session")
        with self.assertRaises(AgentRequestError) as raised:
            harness.request("get_context")
        self.assertEqual("paused_by_agent", raised.exception.code)
        self.assertTrue(harness.request("ping")["pong"])
        self.assertTrue(harness.request("lookup_api", name="Wall")["found"])
        harness.resume_session()
        self.assertIsNotNone(harness.request("get_context")["document"])

    def test_without_a_session_model_requests_are_refused(self):
        """Ending the session refuses runs, and the refusal says how to ask again."""
        harness.request("end_session")
        with self.assertRaises(AgentRequestError) as raised:
            harness.run("result = 1")
        self.assertEqual("session_inactive", raised.exception.code)
        self.assertIn("request_session", raised.exception.message)
        last_ended = harness.session_status()["last_ended"]
        self.assertEqual("ended_by_client", last_ended["reason"])

    def test_without_a_session_a_read_only_policy_still_asks_for_one(self):
        """A modify run with no session is refused for the session before the policy."""
        harness.request("end_session")
        with harness.policy("readonly"):
            with self.assertRaises(AgentRequestError) as raised:
                harness.run("result = 1", mode="modify")
        self.assertEqual("session_inactive", raised.exception.code)

    def test_without_a_session_an_approved_document_opens_outside_one(self):
        """Under ask the prompt is the consent, and the answer names no other open document."""
        scratch = harness.session()
        with harness.policy("ask"):
            harness.run("result = None", mode="modify")
        policy_presses = len(scratch.policy_presses)
        harness.end_session()
        approve = harness.answer_prompts(APPROVAL_PROMPT, harness.YES)
        with harness.policy("ask"), approve as pressed:
            opened = harness.request("open_document", path=scratch.other_path)
        self.assertTrue(pressed)
        self.assertEqual(policy_presses, len(scratch.policy_presses))
        self.assertEqual(scratch.other.Title, opened["document"]["title"])
        self.assertFalse(opened["document"]["in_session"])
        self.assertNotIn("open_documents", opened)
        self.assertEqual("inactive", opened["session"]["state"])

    def test_without_a_session_confirming_auto_still_asks_about_the_document(self):
        """The request that asks about the looser policy passes, and shows its own prompt too."""
        scratch = harness.session()
        with harness.policy("ask"):
            harness.run("result = None", mode="modify")
        harness.end_session()
        policy_presses = len(scratch.policy_presses)
        approve = harness.answer_prompts(APPROVAL_PROMPT, harness.YES)
        with harness.policy("auto"), approve as pressed:
            opened = harness.request("open_document", path=scratch.other_path)
        self.assertGreater(len(scratch.policy_presses), policy_presses)
        self.assertTrue(pressed)
        self.assertEqual(scratch.other.Title, opened["document"]["title"])
        self.assertFalse(opened["document"]["in_session"])

    def test_a_read_only_policy_refuses_a_document_without_asking(self):
        """With a session, open_document under readonly is refused and shows no prompt."""
        scratch = harness.session()
        policy_presses = len(scratch.policy_presses)
        approve = harness.answer_prompts(APPROVAL_PROMPT, harness.YES)
        with harness.policy("readonly"), approve as pressed:
            with self.assertRaises(AgentRequestError) as raised:
                harness.request("open_document", path=scratch.other_path)
        self.assertEqual("policy_readonly", raised.exception.code)
        self.assertEqual([], pressed)
        self.assertEqual(policy_presses, len(scratch.policy_presses))

    def test_when_sessions_start_automatically_a_request_starts_one_on_every_document(
        self,
    ):
        """The first request starts a session that covers every open document."""
        scratch = harness.session()
        harness.end_session()
        harness.set_session_start("auto")
        other_key = harness.key_of(scratch.other_path)
        response = harness.run("result = doc.Title", document=other_key)
        status = harness.session_status()
        self.assertEqual(scratch.other.Title, response["result"])
        self.assertTrue(status["automatic"])
        self.assertIn(scratch.project.Title, harness.session_titles())
        self.assertIn(scratch.other.Title, harness.session_titles())

    def test_get_context_gives_a_path_only_for_documents_in_the_session(self):
        """Regression for #4518: a document outside the session is listed without its path."""
        scratch = harness.session()
        documents = dict(
            (document["title"], document)
            for document in harness.request("get_context")["open_documents"]
        )
        inside = documents[scratch.project.Title]
        outside = documents[scratch.other.Title]
        self.assertTrue(inside["in_session"])
        self.assertIn("path", inside)
        self.assertFalse(outside["in_session"])
        self.assertNotIn("path", outside)

    def test_get_context_gives_the_path_of_a_model_linked_into_the_session(self):
        """A linked model is outside the session, but its host in the session shows its path."""
        scratch = harness.session()
        path = scratch.create_extra("agent-test-linked.rvt")
        with revit.Transaction("Agent test link", doc=scratch.project):
            link_type_id = DB.RevitLinkType.Create(
                scratch.project,
                DB.ModelPathUtils.ConvertUserVisiblePathToModelPath(path),
                DB.RevitLinkOptions(False),
            ).ElementId
            DB.RevitLinkInstance.Create(scratch.project, link_type_id)
        try:
            [linked] = [
                document
                for document in harness.request("get_context")["open_documents"]
                if document["title"] == "agent-test-linked"
            ]
        finally:
            with revit.Transaction("Agent test cleanup", doc=scratch.project):
                scratch.project.Delete(link_type_id)
        self.assertTrue(linked["linked"])
        self.assertFalse(linked["in_session"])
        self.assertEqual(op.normcase(path), op.normcase(linked["path"]))

    def test_a_request_for_another_document_is_refused(self):
        """A run named for, or defaulting to, a document outside the session is refused."""
        scratch = harness.session()
        other_key = harness.key_of(scratch.other_path)
        try:
            scratch.activate(scratch.other_path)
            with self.assertRaises(AgentRequestError) as by_default:
                harness.run("result = 1")
        finally:
            scratch.activate(scratch.project_path)
        with self.assertRaises(AgentRequestError) as by_key:
            harness.run("result = 1", document=other_key)
        for raised in (by_default, by_key):
            self.assertEqual("document_not_in_session", raised.exception.code)
            self.assertIn(scratch.project.Title, raised.exception.message)

    def test_the_sessions_document_works_while_another_is_active(self):
        """Named by key, the session's document runs without being active, with no uidoc."""
        scratch = harness.session()
        project_key = harness.key_of(scratch.project_path)
        try:
            scratch.activate(scratch.other_path)
            context = harness.request("get_context")
            response = harness.run(
                "result = [doc.Title, uidoc is None]", document=project_key
            )
        finally:
            scratch.activate(scratch.project_path)
        self.assertEqual(scratch.other.Title, context["document"]["title"])
        self.assertEqual([scratch.project.Title, True], response["result"])
        self.assertEqual(project_key, response["document_key"])

    def test_a_request_for_a_session_is_kept_until_one_starts(self):
        """request_session records the agent's reason; starting a session clears it."""
        harness.end_session()
        answer = harness.request("request_session", reason="Renumber the doors")
        self.assertTrue(answer["requested"])
        pending = answer["session"]["pending_request"]
        self.assertEqual("Renumber the doors", pending["reason"])
        harness.start_session()
        self.assertIsNone(harness.session_status()["pending_request"])

    def test_a_second_session_can_not_start_while_one_is_active(self):
        """Starting again while a session is active is refused."""
        with self.assertRaises(AgentRequestError) as raised:
            harness.start_session()
        self.assertEqual("session_active", raised.exception.code)

    def test_run_code_can_not_resume_its_session_or_make_sessions_start_automatically(
        self,
    ):
        """A run may pause its own session, but can't resume it or loosen how sessions start.

        No public member gives access, the hidden resume refuses a caller without
        the panel's grant, and applying ``auto`` from inside a run changes nothing.
        """
        response = harness.run(SELF_GRANT_SCRIPT)
        status = harness.session_status()
        self.assertEqual([[], "refused"], response["result"])
        self.assertEqual("paused", status["state"])
        self.assertEqual("user", status["start"])

    def test_declining_the_prompt_keeps_sessions_starting_in_the_panel(self):
        """Sessions start automatically only once the user confirms it, and a No isn't asked about twice."""
        declined = harness.set_session_start("auto", answer=harness.NO)
        after_declining = harness.session_status()["start"]
        asked_again = harness.set_session_start("auto", answer=harness.NO)
        self.assertIn(harness.NO, declined)
        self.assertEqual("user", after_declining)
        self.assertEqual([], asked_again)
        self.assertEqual("user", harness.session_status()["start"])

    def test_going_back_to_the_panel_ends_a_session_that_started_automatically(self):
        """A session that started automatically doesn't outlive the setting that opened it."""
        harness.end_session()
        harness.set_session_start("auto")
        harness.run("result = 1")
        automatic = harness.session_status()["automatic"]
        harness.set_session_start("user")
        status = harness.session_status()
        with self.assertRaises(AgentRequestError) as raised:
            harness.run("result = 1")
        self.assertTrue(automatic)
        self.assertEqual("inactive", status["state"])
        self.assertEqual("session_start_changed", status["last_ended"]["reason"])
        self.assertEqual("session_inactive", raised.exception.code)

    def test_an_added_document_joins_the_session_and_is_reported(self):
        """Adding a document keeps the session and its first document, and the agent hears of it."""
        scratch = harness.session()
        session_id = harness.session_status()["id"]
        project_key = harness.key_of(scratch.project_path)
        other_key = harness.key_of(scratch.other_path)
        try:
            scratch.activate(scratch.other_path)
            harness.add_document()
        finally:
            scratch.activate(scratch.project_path)
        self.assertEqual(session_id, harness.session_status()["id"])
        self.assertEqual(
            [scratch.project.Title, scratch.other.Title], harness.session_titles()
        )
        joined = harness.request("get_context")["since_last_call"]["documents"][
            "joined"
        ]
        self.assertEqual([other_key], [document["key"] for document in joined])
        self.assertEqual(
            scratch.other.Title,
            harness.run("result = doc.Title", document=other_key)["result"],
        )
        self.assertEqual(
            scratch.project.Title,
            harness.run("result = doc.Title", document=project_key)["result"],
        )

    def test_an_unknown_key_is_refused(self):
        """A key no open document has is refused before anything runs."""
        with self.assertRaises(AgentRequestError) as raised:
            harness.run("result = 1", document="doc-0")
        self.assertEqual("unknown_document", raised.exception.code)
        self.assertIn("get_context", raised.exception.message)

    def test_a_path_gets_a_key_hint_only_when_the_session_covers_its_document(self):
        """Regression for #4518: a guessed path doesn't confirm a document outside the session."""
        path = harness.session().other_path
        with self.assertRaises(AgentRequestError) as outside:
            harness.run("result = 1", document=path)
        harness.end_session()
        harness.set_session_start("auto")
        with self.assertRaises(AgentRequestError) as before_automatic_start:
            harness.run("result = 1", document=path)
        self.assertEqual("unknown_document", outside.exception.code)
        self.assertNotIn("isn't a document key", outside.exception.message)
        self.assertEqual("unknown_document", before_automatic_start.exception.code)
        self.assertIn("isn't a document key", before_automatic_start.exception.message)

    def test_while_sessions_start_automatically_nothing_can_end_the_session(self):
        """Ending it would only let the next request start another, so pause is the stop."""
        harness.set_session_start("auto")
        with self.assertRaises(AgentRequestError) as raised:
            harness.request("end_session")
        self.assertEqual("session_locked", raised.exception.code)
        self.assertEqual("refused", harness.run(END_SCRIPT)["result"])
        self.assertEqual("active", harness.session_status()["state"])

    def test_a_document_the_user_takes_out_leaves_the_session_and_is_reported(self):
        """Taking a document out keeps the session on the rest, and the agent hears it left."""
        scratch = harness.session()
        other_key = harness.key_of(scratch.other_path)
        try:
            scratch.activate(scratch.other_path)
            harness.add_document()
        finally:
            scratch.activate(scratch.project_path)
        harness.request("get_context")
        harness.remove_document(other_key)
        left = harness.request("get_context")["since_last_call"]["documents"]["left"]
        with self.assertRaises(AgentRequestError) as raised:
            harness.run("result = 1", document=other_key)
        self.assertEqual([scratch.project.Title], harness.session_titles())
        self.assertEqual([other_key], [document["key"] for document in left])
        self.assertEqual("document_not_in_session", raised.exception.code)

    def test_the_sessions_only_document_can_not_be_taken_out(self):
        """A session ends instead, so taking out its last document is refused."""
        project_key = harness.key_of(harness.session().project_path)
        with self.assertRaises(AgentRequestError) as raised:
            harness.remove_document(project_key)
        self.assertEqual("last_document", raised.exception.code)
        self.assertEqual("active", harness.session_status()["state"])

    def test_adding_a_document_already_in_the_session_is_refused(self):
        """The panel decides by title, so the host refuses to add the same document twice."""
        with self.assertRaises(AgentRequestError) as raised:
            harness.add_document()
        self.assertEqual("already_in_session", raised.exception.code)

    def test_a_session_ends_with_its_last_document(self):
        """Closing one of the session's documents keeps it; closing the last ends it."""
        scratch = harness.session()
        first_path = scratch.create_extra("agent-test-first.rvt")
        second_path = scratch.create_extra("agent-test-second.rvt")
        try:
            scratch.activate(first_path)
            first = scratch.uiapp.ActiveUIDocument.Document
            harness.end_session()
            harness.start_session()
            scratch.activate(second_path)
            second = scratch.uiapp.ActiveUIDocument.Document
            harness.add_document()
        finally:
            scratch.activate(scratch.project_path)
        second_title = second.Title
        first.Close(False)
        titles_after_first = harness.session_titles()
        second.Close(False)
        status = harness.session_status()
        self.assertEqual([second_title], titles_after_first)
        self.assertEqual("inactive", status["state"])
        self.assertEqual("document_closed", status["last_ended"]["reason"])

    def test_closing_the_sessions_only_document_ends_the_session(self):
        """A session ends with its only document, and the host says why."""
        scratch = harness.session()
        path = scratch.create_extra("agent-test-closing.rvt")
        scratch.activate(path)
        closing = scratch.uiapp.ActiveUIDocument.Document
        try:
            harness.end_session()
            harness.start_session()
        finally:
            scratch.activate(scratch.project_path)
            closing.Close(False)
        status = harness.session_status()
        self.assertEqual("inactive", status["state"])
        self.assertEqual("document_closed", status["last_ended"]["reason"])
