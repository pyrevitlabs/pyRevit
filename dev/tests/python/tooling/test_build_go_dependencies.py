"""Host-free contract: a build never changes the Go dependencies it compiles.

``go get`` in a build module resolves new versions from the module proxy, so two
builds of one commit can differ and a proxy fault fails the build. Dependencies
change only through commits to ``go.mod`` and ``go.sum``.
"""

import re
import unittest
from pathlib import Path

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"
MODULES_DIR = Path(__file__).resolve().parents[4] / "build" / "Modules"
GO_GET = re.compile(r'GenericCommandLineToolOptions\("go"\)\s*\{\s*Arguments = \["get"')


@pytest.mark.regression
class GoDependencyPinningTests(unittest.TestCase):
    """No build module runs ``go get``."""

    def test_no_build_module_runs_go_get(self):
        offenders = [
            module.name
            for module in sorted(MODULES_DIR.glob("*.cs"))
            if GO_GET.search(module.read_text(encoding="utf-8-sig"))
        ]

        self.assertEqual([], offenders)
