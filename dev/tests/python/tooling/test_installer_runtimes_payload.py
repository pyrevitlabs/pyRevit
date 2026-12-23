r"""Host-free contract for the runtime-specific files the installers ship.

``pyrevit.deps.json`` resolves ``System.Management`` and libgit2 under
``bin\runtimes``. An installer that copies only the top level of ``bin``
installs a CLI that cannot load them (issue #4399).
"""

import os
import re
import unittest
from pathlib import Path

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Integration"
REPO_ROOT = str(Path(__file__).resolve().parents[4])
RELEASE_DIR = os.path.join(REPO_ROOT, "release")
INSTALLERS = (
    "pyrevit.iss",
    "pyrevit-admin.iss",
    "pyrevit-cli.iss",
    "pyrevit-cli-admin.iss",
)
FILE_ENTRY = re.compile(
    r'^Source:\s*"(?P<source>[^"]+)"\s*;\s*DestDir:\s*"(?P<dest>[^"]+)"\s*;'
    r"\s*Flags:\s*(?P<flags>[^;\r\n]+)",
    re.IGNORECASE | re.MULTILINE,
)
RUNTIMES_ENTRIES = frozenset(
    {
        (r"..\bin\*", r"{app}\bin"),
        (r"..\bin\runtimes\*", r"{app}\bin\runtimes"),
    }
)


def _recursive_entries(script):
    with open(os.path.join(RELEASE_DIR, script), encoding="utf-8-sig") as handle:
        text = handle.read()
    return {
        (match.group("source").lower(), match.group("dest").lower())
        for match in FILE_ENTRY.finditer(text)
        if "recursesubdirs" in match.group("flags").lower().split()
    }


@pytest.mark.regression
class RuntimesPayloadTests(unittest.TestCase):
    r"""Every installer copies ``bin\runtimes`` into the install folder."""

    def test_every_installer_ships_the_runtimes_folder(self):
        for script in INSTALLERS:
            with self.subTest(script=script):
                self.assertTrue(
                    _recursive_entries(script) & RUNTIMES_ENTRIES,
                    "%s must copy ..\\bin\\runtimes with recursesubdirs" % script,
                )
