"""Agent-run detection helpers used by the hosted pyrevit.unittests modules."""

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

import importlib.util
import sys
import unittest
from pathlib import Path
from types import ModuleType
from unittest import mock

ENVIRONMENT = (
    Path(__file__).resolve().parents[4]
    / "pyrevitlib"
    / "pyrevit"
    / "unittests"
    / "environment.py"
)


def _load_environment():
    spec = importlib.util.spec_from_file_location("unittests_environment", ENVIRONMENT)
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
        self.environment = _load_environment()

    def test_true_while_agent_run_is_active(self):
        with _fake_pyrevit(lambda: True):
            self.assertTrue(self.environment.in_agent_run())

    def test_false_when_no_agent_run_is_active(self):
        with _fake_pyrevit(lambda: False):
            self.assertFalse(self.environment.in_agent_run())

    def test_false_when_agent_package_is_missing(self):
        with _fake_pyrevit(None):
            self.assertFalse(self.environment.in_agent_run())


class SkipInAgentRunTests(unittest.TestCase):
    def setUp(self):
        self.environment = _load_environment()

    def test_decorated_test_is_skipped_during_agent_run(self):
        with _fake_pyrevit(lambda: True):

            @self.environment.skip_in_agent_run("headless stand-in")
            class Sample(unittest.TestCase):
                def test_something(self):
                    pass

        result = unittest.TestResult()
        unittest.defaultTestLoader.loadTestsFromTestCase(Sample).run(result)
        self.assertEqual(
            [reason for _, reason in result.skipped], ["headless stand-in"]
        )

    def test_decorated_test_runs_outside_agent_run(self):
        with _fake_pyrevit(lambda: False):

            @self.environment.skip_in_agent_run("headless stand-in")
            class Sample(unittest.TestCase):
                def test_something(self):
                    pass

        result = unittest.TestResult()
        unittest.defaultTestLoader.loadTestsFromTestCase(Sample).run(result)
        self.assertEqual(result.skipped, [])
        self.assertEqual(result.testsRun, 1)


if __name__ == "__main__":
    unittest.main()
