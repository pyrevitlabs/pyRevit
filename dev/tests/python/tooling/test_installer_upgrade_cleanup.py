"""Host-free contract for what the pyRevit and CLI installers delete before an upgrade.

Since 6.0 the installers keep one AppId, so a new release installs over the
previous one in place. Inno Setup only overwrites files, so a bundle or binary
that the new release removed or renamed stayed in the install folder and kept
loading. Each folder the installer copies into must therefore be listed in
``[InstallDelete]``, or lie inside a listed one, and nothing the installer does
not copy into may be listed. ``USER_CONTENT_DIRS`` are the
exception: the clone root and its ``extensions`` folder can hold the user's own
files, so they are never deleted.

``[InstallDelete]`` also runs on a first install, and ``/DIR=`` can point that
at a folder that already holds unrelated files. Every entry therefore carries
``Check: IsUpgradeOfThisInstall``, which is true only when this AppId's
uninstall key points at the install folder.

A folder that a release stops shipping, such as a bundled extension that is
dropped, keeps its ``[InstallDelete]`` entry so that upgrades from older
releases still remove it, and goes into ``RETIRED_SHIPPED_DIRS``.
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
USER_CONTENT_DIRS = frozenset({"{app}", r"{app}\extensions"})
RETIRED_SHIPPED_DIRS = frozenset()
SECTION = re.compile(r"^\[(?P<name>[^\]]+)\]\s*$", re.MULTILINE)
DEST_DIR = re.compile(r'DestDir:\s*"(?P<dir>[^"]+)"', re.IGNORECASE)
UPGRADE_CHECK = "IsUpgradeOfThisInstall"
DELETE_NAME = re.compile(
    r'^Type:\s*filesandordirs;\s*Name:\s*"(?P<dir>[^"]+)"\s*;\s*Check:\s*'
    + UPGRADE_CHECK
    + r"\s*$",
    re.IGNORECASE,
)
CHECK_FUNCTION = re.compile(
    r"^function\s+" + UPGRADE_CHECK + r"\s*:\s*Boolean;", re.IGNORECASE | re.MULTILINE
)


def _read(script):
    with open(os.path.join(RELEASE_DIR, script), encoding="utf-8-sig") as handle:
        return handle.read()


def _sections(script):
    text = _read(script)
    matches = list(SECTION.finditer(text))
    sections = {}
    for index, match in enumerate(matches):
        end = matches[index + 1].start() if index + 1 < len(matches) else len(text)
        sections[match.group("name")] = text[match.end() : end].splitlines()
    return sections


def _shipped_dirs(sections):
    user_content = {folder.lower() for folder in USER_CONTENT_DIRS}
    dest_dirs = set()
    for line in sections.get("Files", []):
        match = DEST_DIR.search(line)
        if match and match.group("dir").lower() not in user_content:
            dest_dirs.add(match.group("dir").lower())
    return dest_dirs


def _is_covered(folder, deleted):
    return any(folder == root or folder.startswith(root + "\\") for root in deleted)


def _install_delete_entries(sections):
    return [
        line.strip()
        for line in sections.get("InstallDelete", [])
        if line.strip() and not line.strip().startswith(";")
    ]


def _deleted_dirs(sections):
    deleted = set()
    for entry in _install_delete_entries(sections):
        match = DELETE_NAME.match(entry)
        if match:
            deleted.add(match.group("dir").lower())
    return deleted


@pytest.mark.regression
class InstallDeleteTests(unittest.TestCase):
    """Installing over an older release leaves no removed or renamed file behind."""

    def test_every_shipped_folder_is_cleaned(self):
        for script in INSTALLERS:
            with self.subTest(script=script):
                sections = _sections(script)
                deleted = _deleted_dirs(sections)
                missing = {
                    folder
                    for folder in _shipped_dirs(sections)
                    if not _is_covered(folder, deleted)
                }
                self.assertFalse(
                    missing, "add these folders to [InstallDelete]: %s" % missing
                )

    def test_every_entry_deletes_one_whole_folder_of_an_upgraded_install(self):
        for script in INSTALLERS:
            with self.subTest(script=script):
                unchecked = [
                    entry
                    for entry in _install_delete_entries(_sections(script))
                    if not DELETE_NAME.match(entry)
                ]
                self.assertFalse(
                    unchecked,
                    "[InstallDelete] entries must be one whole folder with "
                    "Check: %s: %s" % (UPGRADE_CHECK, unchecked),
                )

    def test_the_upgrade_check_is_defined(self):
        for script in INSTALLERS:
            with self.subTest(script=script):
                self.assertTrue(
                    CHECK_FUNCTION.search(_read(script)),
                    "%s must define function %s: Boolean" % (script, UPGRADE_CHECK),
                )

    def test_only_shipped_folders_are_deleted(self):
        for script in INSTALLERS:
            with self.subTest(script=script):
                sections = _sections(script)
                extra = (
                    _deleted_dirs(sections)
                    - _shipped_dirs(sections)
                    - {retired.lower() for retired in RETIRED_SHIPPED_DIRS}
                )
                self.assertFalse(
                    extra,
                    "[InstallDelete] removes folders it does not ship; add a folder "
                    "a release stopped shipping to RETIRED_SHIPPED_DIRS: %s" % extra,
                )
