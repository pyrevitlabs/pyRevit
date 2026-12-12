"""Host-free contract: every installer carries the stamped version as its Windows file version.

Inno Setup writes ``0.0.0.0`` into the installer's version resource unless
``VersionInfoVersion`` is set, so Explorer shows no version for the downloaded
installers. ``AppVersion`` only feeds the Add/Remove Programs entry.
"""

import re
import unittest
from pathlib import Path

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Integration"
RELEASE_DIR = Path(__file__).resolve().parents[4] / "release"
INSTALLER_SCRIPTS = (
    "pyrevit.iss",
    "pyrevit-admin.iss",
    "pyrevit-cli.iss",
    "pyrevit-cli-admin.iss",
)
VERSION_INFO_DIRECTIVE = re.compile(
    r"^VersionInfoVersion\s*=\s*(?P<value>.+?)\s*$", re.MULTILINE
)


@pytest.mark.regression
class InstallerFileVersionTests(unittest.TestCase):
    """Installer scripts set ``VersionInfoVersion`` from ``MyAppVersion``."""

    def test_installer_scripts_set_file_version_from_app_version(self):
        for name in INSTALLER_SCRIPTS:
            with self.subTest(script=name):
                text = (RELEASE_DIR / name).read_text(encoding="utf-8-sig")
                match = VERSION_INFO_DIRECTIVE.search(text)
                self.assertIsNotNone(match, "VersionInfoVersion is not set")
                self.assertEqual("{#MyAppVersion}", match.group("value"))


if __name__ == "__main__":
    unittest.main()
