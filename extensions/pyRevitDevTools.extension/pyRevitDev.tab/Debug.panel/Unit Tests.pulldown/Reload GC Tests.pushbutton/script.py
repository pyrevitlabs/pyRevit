"""Run reload garbage collection tests from pyrevit.unittests."""

from pyrevit.unittests import test_reload_gc
from pyrevit.unittests.runner import assert_module_tests_successful

assert_module_tests_successful(test_reload_gc)
