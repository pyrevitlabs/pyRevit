"""Administrator pins in the machine config over the agent settings and the host.

The pins come from a scratch machine config swapped in by ``agent_harness.admin_pins``
through the internal path seam of ``AgentAdminPolicy``, so the real ``%ProgramData%``
config is never touched, and a lock deployed on the test machine can't change the results.
The seam is in-memory: these tests need the settings code and the agent host to share
one loaded ``pyRevitLabs.Configurations.Ini`` assembly, which is the case in a normal
Revit session. A test that fails on a precondition means the assembly is loaded twice.
"""

TEST_ENVIRONMENT = "Revit"
TEST_LEVEL = "Integration"

from pyrevit.labs import PyRevit

import agent_harness as harness
from agent_harness import AgentRequestError, TestCase, admin_pins, request

CONFIGS = PyRevit.PyRevitConfigs
CONSTS = PyRevit.PyRevitConsts


class SettingsLockTests(TestCase):
    """How a pin changes what the settings read and what they accept."""

    def setUp(self):
        """Remember the user's settings."""
        self.enabled = CONFIGS.GetAgentEnabled()
        self.policy = CONFIGS.GetAgentPolicy()
        self.engine = CONFIGS.GetAgentEngine()
        self.skills = CONFIGS.GetAgentUserSkillsEnabled()
        self.reckless = CONFIGS.GetAgentReckless()
        self.session_start = CONFIGS.GetAgentSessionStart()
        self.recording_start = CONFIGS.GetAgentRecordingStart()

    def tearDown(self):
        """Put the user's settings back."""
        CONFIGS.SetAgentEnabled(self.enabled)
        CONFIGS.SetAgentPolicy(self.policy)
        CONFIGS.SetAgentEngine(self.engine)
        CONFIGS.SetAgentUserSkillsEnabled(self.skills)
        CONFIGS.SetAgentReckless(self.reckless)
        CONFIGS.SetAgentSessionStart(self.session_start)
        CONFIGS.SetAgentRecordingStart(self.recording_start)

    def test_pinned_values_win_over_the_user_config_and_stop_when_unpinned(self):
        """Each pinned setting reads as the pin, and the user's value returns after."""
        CONFIGS.SetAgentEnabled(True)
        CONFIGS.SetAgentEngine("cpython")
        CONFIGS.SetAgentUserSkillsEnabled(True)
        CONFIGS.SetAgentReckless(True)
        with admin_pins(
            enabled="false", engine="ironpython", user_skills="false", reckless="false"
        ):
            self.assertTrue(CONFIGS.IsAgentKeyManaged(CONSTS.ConfigsAgentEnabledKey))
            self.assertTrue(CONFIGS.IsAgentKeyManaged(CONSTS.ConfigsAgentRecklessKey))
            self.assertFalse(CONFIGS.GetAgentEnabled())
            self.assertEqual("ironpython", CONFIGS.GetAgentEngine())
            self.assertFalse(CONFIGS.GetAgentUserSkillsEnabled())
            self.assertFalse(CONFIGS.GetAgentReckless())
        self.assertFalse(CONFIGS.IsAgentKeyManaged(CONSTS.ConfigsAgentEnabledKey))
        self.assertTrue(CONFIGS.GetAgentEnabled())
        self.assertEqual("cpython", CONFIGS.GetAgentEngine())
        self.assertTrue(CONFIGS.GetAgentUserSkillsEnabled())
        self.assertTrue(CONFIGS.GetAgentReckless())

    def test_setters_refuse_a_pinned_key_and_leave_the_user_value_alone(self):
        """Changing a pinned setting raises and does not touch the user's config."""
        CONFIGS.SetAgentEnabled(True)
        with admin_pins(
            enabled="false", engine="ironpython", user_skills="false", reckless="false"
        ):
            with self.assertRaises(Exception):
                CONFIGS.SetAgentEnabled(True)
            with self.assertRaises(Exception):
                CONFIGS.SetAgentEngine("cpython")
            with self.assertRaises(Exception):
                CONFIGS.SetAgentUserSkillsEnabled(True)
            with self.assertRaises(Exception):
                CONFIGS.SetAgentReckless(True)
        self.assertTrue(CONFIGS.GetAgentEnabled())
        self.assertEqual(self.engine, CONFIGS.GetAgentEngine())

    def test_a_policy_pin_is_a_ceiling_users_may_go_below(self):
        """A pinned policy caps a looser user policy and still accepts a stricter one."""
        CONFIGS.SetAgentPolicy("auto")
        with admin_pins(policy="ask"):
            self.assertEqual("ask", CONFIGS.GetAgentPolicyCeiling())
            self.assertEqual("ask", CONFIGS.GetAgentPolicy())
            with self.assertRaises(Exception):
                CONFIGS.SetAgentPolicy("auto")
            CONFIGS.SetAgentPolicy("readonly")
            self.assertEqual("readonly", CONFIGS.GetAgentPolicy())
        CONFIGS.SetAgentPolicy("auto")
        self.assertIsNone(CONFIGS.GetAgentPolicyCeiling())
        self.assertEqual("auto", CONFIGS.GetAgentPolicy())

    def test_a_malformed_pin_fails_closed(self):
        """A pin that is not a valid value reads as the strictest one."""
        CONFIGS.SetAgentEnabled(True)
        CONFIGS.SetAgentPolicy("auto")
        CONFIGS.SetAgentSessionStart("auto")
        CONFIGS.SetAgentRecordingStart("auto")
        with admin_pins(
            enabled="maybe",
            policy="whatever",
            session_start="soon",
            recording_start="soon",
        ):
            self.assertFalse(CONFIGS.GetAgentEnabled())
            self.assertEqual("readonly", CONFIGS.GetAgentPolicy())
            self.assertEqual("user", CONFIGS.GetAgentSessionStart())
            self.assertEqual("user", CONFIGS.GetAgentRecordingStart())

    def test_start_pins_win_over_the_user_config_and_refuse_changes(self):
        """Pinned start modes read as the pin, refuse changes, and lift when unpinned."""
        CONFIGS.SetAgentSessionStart("auto")
        CONFIGS.SetAgentRecordingStart("auto")
        with admin_pins(session_start="user", recording_start="user"):
            self.assertEqual("user", CONFIGS.GetAgentSessionStart())
            self.assertEqual("user", CONFIGS.GetAgentRecordingStart())
            with self.assertRaises(Exception):
                CONFIGS.SetAgentSessionStart("auto")
            with self.assertRaises(Exception):
                CONFIGS.SetAgentRecordingStart("auto")
        self.assertEqual("auto", CONFIGS.GetAgentSessionStart())
        self.assertEqual("auto", CONFIGS.GetAgentRecordingStart())


class HostLockTests(TestCase):
    """How a pin changes what the running host answers."""

    def test_a_host_pinned_off_refuses_requests_but_still_answers_ping(self):
        """Every request except ping fails with disabled_by_admin while the pin holds."""
        self.assertFalse(request("ping")["disabled_by_admin"])
        with admin_pins(enabled="false"):
            self.assertTrue(request("ping")["pong"])
            self.assertTrue(request("ping")["disabled_by_admin"])
            with self.assertRaises(AgentRequestError) as raised:
                request("get_context")
            self.assertEqual("disabled_by_admin", raised.exception.code)
            with self.assertRaises(AgentRequestError) as raised:
                harness.run("result = 1")
            self.assertEqual("disabled_by_admin", raised.exception.code)
        self.assertIn("document", request("get_context"))

    def test_a_pinned_engine_refuses_runs_that_name_another(self):
        """With the engine locked, a run naming the other engine fails with engine_locked."""
        with admin_pins(engine="ironpython"):
            for other in ("cpython", "CPython"):
                with self.assertRaises(AgentRequestError) as raised:
                    harness.run("result = 1", engine=other)
                self.assertEqual("engine_locked", raised.exception.code)
            with self.assertRaises(AgentRequestError) as raised:
                harness.run("result = 1", engine="lua")
            self.assertEqual("invalid_params", raised.exception.code)
            scripting = request("get_context")["scripting"]
            self.assertEqual("ironpython", scripting["default_engine"])

    def test_a_reckless_pin_of_false_keeps_runs_checked(self):
        """With reckless pinned off, the host reports no reckless runs whatever the user set."""
        reckless_before = CONFIGS.GetAgentReckless()
        CONFIGS.SetAgentReckless(True)
        try:
            with admin_pins(reckless="false"):
                self.assertNotIn("reckless", request("get_context")["agent"])
        finally:
            CONFIGS.SetAgentReckless(reckless_before)

    def test_a_user_pin_applies_on_the_next_request_without_a_reload(self):
        """Pinning the start modes to user moves a running host back to the panel."""
        harness.set_session_start("auto")
        harness.set_recording_start("auto")
        try:
            self.assertEqual("auto", harness.session_start())
            self.assertEqual("auto", request("recording_status")["start"])
            with admin_pins(session_start="user", recording_start="user"):
                request("ping")
                self.assertEqual("user", harness.session_start())
                self.assertEqual("user", request("recording_status")["start"])
        finally:
            harness.set_recording_start("user")
            harness.restore_session()

    def test_an_unreadable_machine_config_tightens_the_start_modes(self):
        """A machine config that can't be read moves the host back to the panel."""
        harness.set_session_start("auto")
        harness.set_recording_start("auto")
        try:
            self.assertEqual("auto", harness.session_start())
            self.assertEqual("auto", request("recording_status")["start"])
            with admin_pins(), harness.unreadable_machine_config():
                request("ping")
                self.assertEqual("user", harness.session_start())
            self.assertEqual("user", request("recording_status")["start"])
        finally:
            harness.set_recording_start("user")
            harness.restore_session()

    def test_a_host_pinned_on_does_not_refuse(self):
        """Pinning enabled to true does not trigger the refusal."""
        with admin_pins(enabled="true"):
            self.assertIn("document", request("get_context"))

    def test_context_reports_whether_the_policy_is_managed(self):
        """get_context names the capped policy and that an administrator set it.

        The cap is ``readonly`` because the reported policy is the one in force,
        which an earlier test may have tightened and only a confirmed modify run
        loosens; a ``readonly`` cap is in force whatever came before.
        """
        self.assertFalse(request("get_context")["agent"]["policy_managed"])
        with admin_pins(policy="readonly"):
            agent = request("get_context")["agent"]
        self.assertTrue(agent["policy_managed"])
        self.assertEqual("readonly", agent["policy"])

    def test_a_readonly_ceiling_refuses_modify_runs_and_names_the_administrator(self):
        """With the policy capped at readonly a modify run is refused as admin-set."""
        with admin_pins(policy="readonly"):
            with self.assertRaises(AgentRequestError) as raised:
                harness.run("result = 1", mode="modify")
        self.assertEqual("policy_readonly", raised.exception.code)
        self.assertIn("administrator", raised.exception.message)
