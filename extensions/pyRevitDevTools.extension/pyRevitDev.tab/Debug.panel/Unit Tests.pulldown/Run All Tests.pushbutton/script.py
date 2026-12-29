"""Run all hosted test modules from pyrevit.unittests at any level, except the opt-in modules."""

import os
import pkgutil
import sys
import tempfile
import traceback
import unittest

import pyrevit.unittests as tests_pkg
from pyrevit.coreutils import get_exception_message
from pyrevit.unittests.junit import PATH_ENV_VAR, JUnitReport
from pyrevit.unittests.runner import run_module_tests, was_successful
from pyrevit.unittests.summary import (
    build_summary,
    clear_summary,
    summary_path,
    write_summary,
)

TEST_MODULE_PREFIX = "test_"
JUNIT_FILE_NAME = "pyrevit-unit-tests.xml"
JUNIT_PATH_BEFORE_RUN = [None]
OPT_IN_MODULES = frozenset(
    [
        "test_config_roundtrip",
        "test_create_view_helpers",
        "test_dynamo_execution",
        "test_forms_parity",
        "test_reload_gc",
        "test_revit_api_catalog",
        "test_ribbon_control_ids",
    ]
)


def _discover_test_modules():
    module_names = []
    for _, module_name, is_package in pkgutil.iter_modules(tests_pkg.__path__):
        if (
            not is_package
            and module_name.startswith(TEST_MODULE_PREFIX)
            and module_name not in OPT_IN_MODULES
        ):
            module_names.append(module_name)
    return sorted(module_names)


def _format_exception_info(exc_info):
    try:
        return "".join(
            traceback.format_exception(exc_info[0], exc_info[1], exc_info[2])
        )
    except Exception:
        return str(exc_info)


def _print_result_details(module_name, result):
    skipped = len(getattr(result, "skipped", []))
    if skipped:
        print("{}: {} test(s) skipped".format(module_name, skipped))

    for label, issues in (("ERROR", result.errors), ("FAILURE", result.failures)):
        if not issues:
            continue

        print("\n{} details for {}:".format(label, module_name))
        for test_obj, exc_info in issues:
            print(" - {} {}".format(label, test_obj))
            print(_format_exception_info(exc_info))


def _prepare_junit_path():
    """Points the JUnit report at the temp folder unless the caller chose a path."""
    junit_path = os.path.join(tempfile.gettempdir(), JUNIT_FILE_NAME)
    previous_path = os.environ.get(PATH_ENV_VAR)
    JUNIT_PATH_BEFORE_RUN[:] = [previous_path]
    chosen_path = previous_path or junit_path
    if os.path.normcase(chosen_path) == os.path.normcase(junit_path):
        try:
            if os.path.exists(junit_path):
                os.remove(junit_path)
        except OSError as remove_err:
            print(
                "Could not remove the stale report {}: {}".format(
                    junit_path, remove_err
                )
            )
        os.environ[PATH_ENV_VAR] = junit_path


def _restore_junit_path():
    previous_path = JUNIT_PATH_BEFORE_RUN[0]
    if previous_path is None:
        os.environ.pop(PATH_ENV_VAR, None)
    else:
        os.environ[PATH_ENV_VAR] = previous_path


def _record_import_failure(qualified_name, error):
    report = JUnitReport(name=qualified_name)
    report.add_error(
        "import",
        get_exception_message(error),
        _format_exception_info(sys.exc_info()),
        classname=qualified_name,
    )
    try:
        report.write()
    except (IOError, OSError, ValueError) as write_err:
        print("Could not record the import failure: {}".format(write_err))


def _report_summary(module_count, failed_modules, totals, result):
    summary = build_summary(module_count, failed_modules, totals)
    print(
        "UNIT TESTS {} tests={} failures={} errors={} unexpected={} skipped={} summary={}".format(
            "PASSED" if summary["passed"] else "FAILED",
            summary["tests"],
            summary["failures"],
            summary["errors"],
            summary["unexpected_successes"],
            summary["skipped"],
            summary_path(),
        )
    )
    try:
        write_summary(summary)
    except (IOError, OSError) as write_err:
        print("Could not write the summary: {}".format(write_err))
    result.update(summary)


test_modules = _discover_test_modules()
if not test_modules:
    raise RuntimeError(
        "No unit test modules found with prefix '{}' in {}".format(
            TEST_MODULE_PREFIX,
            tests_pkg.__name__,
        )
    )

print("Running all pyRevit unit tests:")
for module_name in test_modules:
    print(" - {}".format(module_name))

_prepare_junit_path()
try:
    clear_summary()
except OSError as clear_err:
    print("Could not remove the stale summary: {}".format(clear_err))
result = {}
failures = []
totals = {
    "tests": 0,
    "failures": 0,
    "errors": 0,
    "unexpected_successes": 0,
    "skipped": 0,
}
try:
    for module_name in test_modules:
        qualified_name = "{}.{}".format(tests_pkg.__name__, module_name)
        print("\nRunning {}".format(qualified_name))
        module_result = None
        try:
            try:
                module = __import__(qualified_name, fromlist=["*"])
            except unittest.SkipTest:
                raise
            except Exception as import_err:
                _record_import_failure(qualified_name, import_err)
                raise
            module_result = run_module_tests(module)
        except unittest.SkipTest as skip_err:
            print("{}: SKIPPED ({})".format(qualified_name, skip_err))
        except Exception as exec_err:
            print(
                "\nERROR running {}: {}".format(
                    qualified_name, get_exception_message(exec_err)
                )
            )
            totals["errors"] += 1
            failures.append((qualified_name, None))
            module_result = getattr(exec_err, "result", None)
        if module_result is not None:
            totals["tests"] += module_result.testsRun
            totals["failures"] += len(module_result.failures)
            totals["errors"] += len(module_result.errors)
            totals["unexpected_successes"] += len(module_result.unexpectedSuccesses)
            totals["skipped"] += len(getattr(module_result, "skipped", []))
            _print_result_details(qualified_name, module_result)
            if not was_successful(module_result) and qualified_name not in [
                name for name, _ in failures
            ]:
                failures.append((qualified_name, module_result))
finally:
    _restore_junit_path()

print("\n" + "=" * 40)
failed_names = [name for name, _ in failures]
_report_summary(len(test_modules), failed_names, totals, result)
if failures:
    raise AssertionError(
        "Unit test failures: {} (tests={} failures={} errors={} unexpected={} skipped={} summary={})".format(
            ", ".join(failed_names),
            result["tests"],
            result["failures"],
            result["errors"],
            result["unexpected_successes"],
            result["skipped"],
            summary_path(),
        )
    )

print("All {} unit test modules passed.".format(len(test_modules)))
