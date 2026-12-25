"""Exercise hosted runner failure contracts without importing the Revit host."""

import ast
import io
import json
import os
from pathlib import Path
import sys
import tempfile
from types import ModuleType, SimpleNamespace
import unittest
from unittest.mock import Mock, patch
import pytest
from xml.etree import ElementTree

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

REPO = Path(__file__).resolve().parents[4]
RUNNER = REPO / "pyrevitlib/pyrevit/unittests/runner.py"
JUNIT = REPO / "pyrevitlib/pyrevit/unittests/junit.py"
SUMMARY = REPO / "pyrevitlib/pyrevit/unittests/summary.py"
RUN_ALL_SCRIPT = (
    REPO
    / "extensions/pyRevitDevTools.extension/pyRevitDev.tab/Debug.panel"
    / "Unit Tests.pulldown/Run All Tests.pushbutton/script.py"
)


def _load_function(name, namespace):
    tree = ast.parse(RUNNER.read_text(encoding="utf-8"))
    function = next(
        node
        for node in ast.walk(tree)
        if isinstance(node, ast.FunctionDef) and node.name == name
    )
    exec(
        compile(ast.Module(body=[function], type_ignores=[]), str(RUNNER), "exec"),
        namespace,
    )
    return namespace[name]


@pytest.mark.regression
class RunnerFailureTests(unittest.TestCase):
    """A displayed success cannot hide an unexpected success or lost report."""

    def test_legacy_success_does_not_hide_unexpected_success(self):
        """IronPython's legacy wasSuccessful ignores unexpected successes."""
        result = SimpleNamespace(
            wasSuccessful=lambda: True,
            unexpectedSuccesses=["case"],
            failures=[],
            errors=[],
        )
        namespace = {"run_module_tests": lambda module: result}
        _load_function("was_successful", namespace)
        assertion = _load_function("assert_module_tests_successful", namespace)
        with self.assertRaisesRegex(AssertionError, "unexpected successes=1"):
            assertion(SimpleNamespace(__name__="fixture"))

    def _run_button(
        self, temp_dir, hosted_dir, write_error=None, junit_path=None, bad_import=False
    ):
        result = SimpleNamespace(
            wasSuccessful=lambda: True,
            unexpectedSuccesses=["case"],
            failures=[],
            errors=[],
            skipped=[],
            testsRun=1,
        )
        runner = ModuleType("pyrevit.unittests.runner")

        def run_module_tests(module):
            if write_error is not None:
                write_error.result = result
                raise write_error
            return result

        runner.run_module_tests = run_module_tests
        _load_function("was_successful", runner.__dict__)
        Path(hosted_dir, "test_fixture.py").write_text(
            'raise ImportError("boom")' if bad_import else "", encoding="utf-8"
        )
        package = ModuleType("pyrevit.unittests")
        package.__path__ = [hosted_dir]
        package.runner = runner
        coreutils = ModuleType("pyrevit.coreutils")
        coreutils.get_exception_message = str
        modules = {
            "pyrevit": ModuleType("pyrevit"),
            "pyrevit.coreutils": coreutils,
            "pyrevit.unittests": package,
            "pyrevit.unittests.runner": runner,
        }
        if not bad_import:
            modules["pyrevit.unittests.test_fixture"] = ModuleType(
                "pyrevit.unittests.test_fixture"
            )
        modules["pyrevit"].unittests = package
        for name, path in (("junit", JUNIT), ("summary", SUMMARY)):
            module = ModuleType("pyrevit.unittests." + name)
            modules[module.__name__] = module
            setattr(package, name, module)
        for name, path in (("junit", JUNIT), ("summary", SUMMARY)):
            module = modules["pyrevit.unittests." + name]
            module.__file__ = str(path)
            with io.open(str(path), encoding="utf-8") as source:
                with patch.dict(sys.modules, modules):
                    exec(compile(source.read(), str(path), "exec"), module.__dict__)
        stdout = io.StringIO()
        with (
            patch.dict(sys.modules, modules),
            patch.dict(os.environ),
            patch.object(tempfile, "tempdir", temp_dir),
            patch.object(sys, "stdout", stdout),
        ):
            os.environ.pop("PYREVIT_TEST_JUNIT_PATH", None)
            if junit_path is not None:
                os.environ["PYREVIT_TEST_JUNIT_PATH"] = junit_path
            with self.assertRaisesRegex(AssertionError, "test_fixture") as raised:
                exec(
                    compile(
                        RUN_ALL_SCRIPT.read_text(encoding="utf-8"),
                        str(RUN_ALL_SCRIPT),
                        "exec",
                    ),
                    {"__name__": "__main__"},
                )
            self.junit_path_after = os.environ.get("PYREVIT_TEST_JUNIT_PATH")
            self.error_message = str(raised.exception)
        return stdout.getvalue()

    def test_run_all_button_fails_on_unexpected_success(self):
        """The Run All Tests button judges a module like the assertion does."""
        with tempfile.TemporaryDirectory() as hosted_dir:
            stale_summary = Path(hosted_dir, "pyrevit-unit-tests-summary.json")
            stale_summary.write_text('{"passed": true}', encoding="utf-8")
            stale_report = Path(hosted_dir, "pyrevit-unit-tests.xml")
            stale_report.write_text("stale", encoding="utf-8")
            output = self._run_button(hosted_dir, hosted_dir)
            summary = json.loads(stale_summary.read_text(encoding="utf-8"))
            self.assertFalse(summary["passed"])
            self.assertEqual(
                summary["failed_modules"], ["pyrevit.unittests.test_fixture"]
            )
            self.assertEqual(summary["tests"], 1)
            self.assertIn("finished_at", summary)
            self.assertFalse(stale_report.exists())
            self.assertIn("UNIT TESTS FAILED tests=1", output)
            self.assertEqual(summary["failures"], 0)
            self.assertEqual(summary["unexpected_successes"], 1)
            self.assertIn("failures=0 errors=0 unexpected=1", output)

    @pytest.mark.regression
    def test_run_all_button_restores_an_unset_junit_path(self):
        """Regression for #4334, review of #4533: later runs must not write into the Run All report."""
        with tempfile.TemporaryDirectory() as hosted_dir:
            self._run_button(hosted_dir, hosted_dir)
        self.assertIsNone(self.junit_path_after)

    @pytest.mark.regression
    def test_run_all_button_restores_an_explicit_junit_path(self):
        """Regression for #4334, review of #4533: an explicit path is honoured and still set afterwards."""
        with tempfile.TemporaryDirectory() as hosted_dir:
            chosen = os.path.join(hosted_dir, "chosen.xml")
            self._run_button(hosted_dir, hosted_dir, junit_path=chosen)
        self.assertEqual(self.junit_path_after, chosen)

    @pytest.mark.regression
    def test_run_all_button_restores_the_junit_path_when_a_module_fails(self):
        """Regression for #4334, review of #4533: a module error must not leave the variable behind."""
        with tempfile.TemporaryDirectory() as hosted_dir:
            self._run_button(hosted_dir, hosted_dir, write_error=OSError("x"))
        self.assertIsNone(self.junit_path_after)

    @pytest.mark.regression
    def test_run_all_button_error_carries_counts_and_summary_path(self):
        """Regression for #4334, review of #4533: the inline failure message of an agent run holds the verdict."""
        with tempfile.TemporaryDirectory() as hosted_dir:
            self._run_button(hosted_dir, hosted_dir)
        self.assertIn("tests=1 failures=0 errors=0 unexpected=1", self.error_message)
        self.assertIn("pyrevit-unit-tests-summary.json", self.error_message)

    @pytest.mark.regression
    def test_run_all_button_records_a_module_that_fails_to_import(self):
        """Regression for #4334, review of #4533: the XML must not read all green when a module cannot import."""
        with tempfile.TemporaryDirectory() as hosted_dir:
            self._run_button(hosted_dir, hosted_dir, bad_import=True)
            suite = ElementTree.parse(
                Path(hosted_dir, "pyrevit-unit-tests.xml")
            ).getroot()
        self.assertEqual(suite.get("name"), "pyrevit.unittests.test_fixture")
        self.assertEqual(suite.get("errors"), "1")

    def test_run_all_button_keeps_the_verdict_when_summary_is_unwritable(self):
        """A temp folder that rejects the summary must not hide the failure."""
        with tempfile.TemporaryDirectory() as hosted_dir:
            missing_dir = str(Path(hosted_dir, "missing"))
            output = self._run_button(missing_dir, hosted_dir)
            self.assertIn("UNIT TESTS FAILED tests=1", output)
            self.assertIn("Could not write the summary", output)

    def test_run_all_button_keeps_counts_when_the_report_write_fails(self):
        """A module that ran keeps its counts when only its report failed."""
        with tempfile.TemporaryDirectory() as hosted_dir:
            output = self._run_button(
                hosted_dir, hosted_dir, write_error=OSError("cannot write")
            )
            summary = json.loads(
                Path(hosted_dir, "pyrevit-unit-tests-summary.json").read_text(
                    encoding="utf-8"
                )
            )
        self.assertEqual(summary["tests"], 1)
        self.assertEqual(summary["unexpected_successes"], 1)
        self.assertEqual(summary["errors"], 1)
        self.assertEqual(summary["failed_modules"], ["pyrevit.unittests.test_fixture"])
        self.assertIn("cannot write", output)

    def test_report_write_failure_is_propagated(self):
        """An explicitly requested report is required evidence."""
        namespace = {"mlogger": Mock()}
        stop = _load_function("stopTestRun", namespace)
        result_type = type(
            "PyRevitTestResult", (unittest.TestResult,), {"stopTestRun": stop}
        )
        namespace["PyRevitTestResult"] = result_type
        result = result_type()
        result._junit = SimpleNamespace(write=Mock(side_effect=OSError("cannot write")))
        with self.assertRaisesRegex(OSError, "cannot write"):
            result.stopTestRun()


def _expected_outcomes_case():
    class ExpectedOutcomes(unittest.TestCase):
        @unittest.expectedFailure
        def test_fails_as_expected(self):
            self.fail("known bug")

        @unittest.expectedFailure
        def test_passes_unexpectedly(self):
            pass

    return ExpectedOutcomes


def _run_with_report(path):
    junit = ModuleType("pyrevit.unittests.junit")
    junit.__file__ = str(JUNIT)
    with io.open(str(JUNIT), encoding="utf-8") as source:
        exec(compile(source.read(), str(JUNIT), "exec"), junit.__dict__)
    package = ModuleType("pyrevit.unittests")
    package.junit = junit
    logger = ModuleType("pyrevit.coreutils.logger")
    logger.get_logger = lambda name: Mock()
    output = ModuleType("pyrevit.output")
    output.get_output = lambda: Mock()
    modules = {
        "pyrevit": ModuleType("pyrevit"),
        "pyrevit.coreutils": ModuleType("pyrevit.coreutils"),
        "pyrevit.coreutils.logger": logger,
        "pyrevit.output": output,
        "pyrevit.unittests": package,
        "pyrevit.unittests.junit": junit,
    }
    runner = ModuleType("pyrevit.unittests.runner")
    with patch.dict(sys.modules, modules):
        with patch.dict(os.environ, {junit.PATH_ENV_VAR: path}):
            exec(
                compile(RUNNER.read_text(encoding="utf-8"), str(RUNNER), "exec"),
                runner.__dict__,
            )
            suite = unittest.TestLoader().loadTestsFromTestCase(
                _expected_outcomes_case()
            )
            result = runner.PyRevitTestRunner(suite_name="expected").run(suite)
    return runner, result


@pytest.mark.regression
class ExpectedOutcomeReportTests(unittest.TestCase):
    """The JUnit report agrees with was_successful on expected-failure outcomes."""

    def test_report_records_unexpected_success_as_failure(self):
        """An unexpected success is a failure element; an expected failure is skipped."""
        with tempfile.TemporaryDirectory() as folder:
            path = os.path.join(folder, "report.xml")
            runner, result = _run_with_report(path)
            suite = ElementTree.parse(path).getroot().find("testsuite")
            if suite is None:
                suite = ElementTree.parse(path).getroot()
        cases = {case.get("name"): case for case in suite.iter("testcase")}
        unexpected = next(c for n, c in cases.items() if "passes_unexpectedly" in n)
        expected = next(c for n, c in cases.items() if "fails_as_expected" in n)
        self.assertIsNotNone(unexpected.find("failure"))
        self.assertIsNotNone(expected.find("skipped"))
        self.assertFalse(runner.was_successful(result))
        self.assertEqual(suite.get("failures"), "1")
        self.assertEqual(suite.get("skipped"), "1")


@pytest.mark.regression
class ReportWriteFailureTests(unittest.TestCase):
    """A report that cannot be written still hands back the executed results."""

    def test_write_failure_carries_the_completed_result(self):
        """The raised error exposes the result so its counts are not lost."""
        with tempfile.TemporaryDirectory() as folder:
            runner, _ = _run_with_report(os.path.join(folder, "report.xml"))
            suite = unittest.TestLoader().loadTestsFromTestCase(
                _expected_outcomes_case()
            )
            with patch.object(
                runner.junit.JUnitReport, "write", side_effect=OSError("cannot write")
            ):
                with self.assertRaisesRegex(OSError, "cannot write") as raised:
                    runner.PyRevitTestRunner(suite_name="expected").run(suite)
        self.assertEqual(raised.exception.result.testsRun, 2)
        self.assertEqual(len(raised.exception.result.unexpectedSuccesses), 1)
