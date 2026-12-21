"""Machine-readable result of a Run All Tests pass.

Free of pyrevit imports apart from `junit`, so a plain CPython test can load it.
Targets IronPython 2.7 as well as CPython 3.
"""

import json
import os
import tempfile
import time

from pyrevit.unittests.junit import _replace

SUMMARY_FILE_NAME = "pyrevit-unit-tests-summary.json"


def summary_path():
    """The summary file location in the temp folder.

    Returns:
        str: absolute path of the summary JSON.
    """
    return os.path.join(tempfile.gettempdir(), SUMMARY_FILE_NAME)


def clear_summary():
    """Removes a summary left by an earlier run so it cannot pass for this one.

    Raises:
        OSError: when the stale file exists and cannot be removed.
    """
    path = summary_path()
    if os.path.exists(path):
        os.remove(path)


def build_summary(module_count, failed_modules, totals):
    """Builds the summary dict for a finished run.

    Args:
        module_count (int): number of modules the run attempted.
        failed_modules (list): qualified names of the modules that failed.
        totals (dict): `tests`, `failures`, `errors`, `unexpected_successes` and
            `skipped` counts.

    Returns:
        dict: the summary, stamped with `finished_at` and `passed`.
    """
    summary = dict(totals)
    summary["modules"] = module_count
    summary["failed_modules"] = list(failed_modules)
    summary["passed"] = not failed_modules
    summary["finished_at"] = time.strftime("%Y-%m-%dT%H:%M:%S")
    return summary


def write_summary(summary):
    """Writes the summary atomically to `summary_path`.

    Args:
        summary (dict): value from `build_summary`.

    Returns:
        str: the path written.

    Raises:
        OSError: when the temp folder is not writable.
    """
    path = summary_path()
    partial_path = path + ".part"
    with open(partial_path, "w") as partial_file:
        json.dump(summary, partial_file)
    _replace(partial_path, path)
    return path
