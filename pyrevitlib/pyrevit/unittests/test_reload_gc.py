# -*- coding: utf-8 -*-
"""Hosted regression test for the post-reload garbage collection (#4094).

Reloading pyRevit must end with a blocking full collection, so memory held by
the previous session is released instead of accumulating across reloads. The
loader reports that collection with a "Post-reload GC took" debug line in the
runtime log, which only the fix writes, so the test reads it back from the log.

Opt-in: it reloads the live session, which unregisters handlers, loads a new
session and can close the output window of a suite running it. Run it alone
from DevTools "Reload GC Tests"; "Run All Tests" skips it.
"""

TEST_ENVIRONMENT = "Revit"
TEST_LEVEL = "Integration"


import os.path as op
import unittest

from pyrevit.coreutils import logger
from pyrevit.loader import sessionmgr
from pyrevit.userconfig import user_config

GC_LOG_MARKER = "Post-reload GC took"


def _log_size(path):
    return op.getsize(path) if op.exists(path) else 0


def _log_text_since(path, offset):
    with open(path, "rb") as log_file:
        log_file.seek(offset)
        return log_file.read().decode("utf-8", "replace")


class ReloadGarbageCollectionTests(unittest.TestCase):
    """Regression tests for #4094."""

    def setUp(self):
        """Enable the runtime log file, which is off by default, until cleanup.

        Skips on a read-only admin config, where the setting cannot be saved
        and the reload would re-read it from disk and switch the log off.
        """
        if user_config.is_readonly:
            self.skipTest(
                "the config is read-only (admin), so file logging would be "
                "switched off again by the reload"
            )
        file_logging_before = user_config.file_logging
        self.addCleanup(self._restore_file_logging, file_logging_before)
        self._set_file_logging(True)

    def _set_file_logging(self, state):
        user_config.file_logging = state
        user_config.save_changes()
        logger.set_file_logging(state)

    def _restore_file_logging(self, state):
        self._set_file_logging(bool(state))

    def test_reload_logs_the_post_reload_collection(self):
        """A reload writes the post-reload GC line to the runtime log."""
        log_path = logger.get_runtime_logfile_path()
        self.assertTrue(log_path, "the runtime log path could not be resolved")
        offset = _log_size(log_path)
        sessionmgr.reload_pyrevit()
        self.assertIn(GC_LOG_MARKER, _log_text_since(log_path, offset))
