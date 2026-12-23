"""Agent-run detection helpers used by the hosted pyrevit.unittests modules."""

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

import importlib.util
import sys
import unittest
from pathlib import Path
from types import ModuleType
from unittest import mock

AGENT_RUN = (
    Path(__file__).resolve().parents[4]
    / "pyrevitlib"
    / "pyrevit"
    / "unittests"
    / "agent_run.py"
)


def _load_agent_run():
    spec = importlib.util.spec_from_file_location("unittests_agent_run", AGENT_RUN)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def _fake_pyrevit(run_active=None):
    pyrevit = ModuleType("pyrevit")
    modules = {"pyrevit": pyrevit}
    if run_active is None:
        modules["pyrevit.agent"] = None
    else:
        agent = ModuleType("pyrevit.agent")
        agent.run_active = run_active
        pyrevit.agent = agent
        modules["pyrevit.agent"] = agent
    return mock.patch.dict(sys.modules, modules)


class InAgentRunTests(unittest.TestCase):
    def setUp(self):
        self.agent_run = _load_agent_run()

    def test_true_while_agent_run_is_active(self):
        with _fake_pyrevit(lambda: True):
            self.assertTrue(self.agent_run.in_agent_run())

    def test_false_when_no_agent_run_is_active(self):
        with _fake_pyrevit(lambda: False):
            self.assertFalse(self.agent_run.in_agent_run())

    def test_false_when_agent_package_is_missing(self):
        with _fake_pyrevit(None):
            self.assertFalse(self.agent_run.in_agent_run())


class SkipInAgentRunTests(unittest.TestCase):
    def setUp(self):
        self.agent_run = _load_agent_run()
        skip = self.agent_run.skip_in_agent_run("headless stand-in")

        @skip
        class DecoratedClass(unittest.TestCase):
            def test_something(self):
                pass

        class DecoratedMethod(unittest.TestCase):
            @skip
            def test_something(self):
                pass

            def test_other(self):
                pass

        self.decorated_class = DecoratedClass
        self.decorated_method = DecoratedMethod

    def _run(self, case):
        result = unittest.TestResult()
        unittest.defaultTestLoader.loadTestsFromTestCase(case).run(result)
        return result

    def test_class_is_skipped_during_agent_run(self):
        with _fake_pyrevit(lambda: True):
            result = self._run(self.decorated_class)
        self.assertEqual(
            [reason for _, reason in result.skipped], ["headless stand-in"]
        )

    def test_class_runs_outside_agent_run(self):
        with _fake_pyrevit(lambda: False):
            result = self._run(self.decorated_class)
        self.assertEqual(result.skipped, [])
        self.assertEqual(result.testsRun, 1)

    def test_only_decorated_method_is_skipped_during_agent_run(self):
        with _fake_pyrevit(lambda: True):
            result = self._run(self.decorated_method)
        self.assertEqual(len(result.skipped), 1)
        self.assertEqual(result.testsRun, 2)

    def test_decision_follows_the_run_state_not_the_import(self):
        with _fake_pyrevit(lambda: True):
            self.assertEqual(len(self._run(self.decorated_method).skipped), 1)
        with _fake_pyrevit(lambda: False):
            self.assertEqual(self._run(self.decorated_method).skipped, [])
        with _fake_pyrevit(lambda: True):
            self.assertEqual(len(self._run(self.decorated_class).skipped), 1)


if __name__ == "__main__":
    unittest.main()
