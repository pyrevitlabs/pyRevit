# -*- coding: utf-8 -*-
"""Hosted regression test for the post-reload garbage collection (#4094).

Reloading pyRevit must end with a blocking full collection, so memory held by
the previous session is released instead of accumulating across reloads.
Reloads the live session, so run it alone from DevTools, not in a
multi-document workflow.
"""

TEST_ENVIRONMENT = "Revit"
TEST_LEVEL = "Integration"


import unittest

from pyrevit.framework import System
from pyrevit.loader import sessioninfo, sessionmgr


class ReloadGarbageCollectionTests(unittest.TestCase):
    """Regression tests for #4094."""

    def test_reload_runs_a_full_collection_and_starts_a_new_session(self):
        """A reload raises the gen 2 collection count and changes the session id."""
        collections_before = System.GC.CollectionCount(2)
        session_before = sessioninfo.get_session_uuid()
        session_after = sessionmgr.reload_pyrevit()
        self.assertGreaterEqual(System.GC.CollectionCount(2), collections_before + 1)
        self.assertNotEqual(session_after, session_before)
