"""A session with its own pyRevit folder imports nothing from the user's (#4427).

Runs the part of ``pyrevit/__init__.py`` that sets up the appdata folders, which
needs the Revit host to import as a whole.
"""

import ast
import os
import pathlib
import tempfile
import types
import unittest
from unittest import mock

import pytest

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

PYREVIT_INIT = (
    pathlib.Path(__file__).resolve().parents[4] / "pyrevitlib/pyrevit/__init__.py"
)


def _folder_setup():
    """Return the statements from the first path constant to the loop that registers them."""
    body = ast.parse(PYREVIT_INIT.read_text(encoding="utf-8")).body
    first = next(
        index
        for index, node in enumerate(body)
        if isinstance(node, ast.Assign) and node.targets[0].id == "ALLUSER_PROGRAMDATA"
    )
    last = next(
        index
        for index, node in enumerate(body)
        if index > first and isinstance(node, ast.For)
    )
    return ast.Module(body=body[first : last + 1], type_ignores=[])


class AppFolderTests(unittest.TestCase):
    def registered(self, override):
        """Run the setup with this override and return the folders added to ``sys.path``."""
        registered = []
        environment = {
            "appdata": os.path.join(self.root, "Roaming"),
            "programdata": os.path.join(self.root, "ProgramData"),
            "PYREVIT_PATH_OVERRIDE": override,
        }
        namespace = {
            "HOME_DIR": self.root,
            "HOST_APP": types.SimpleNamespace(version="2026"),
            "PYREVIT_ADDON_NAME": "pyRevit",
            "PyRevitException": Exception,
            "add_to_sys_path": registered.append,
            "op": os.path,
            "os": os,
        }
        with mock.patch.dict(os.environ, environment):
            exec(compile(_folder_setup(), str(PYREVIT_INIT), "exec"), namespace)
        return registered

    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = temporary.name
        os.mkdir(os.path.join(self.root, "Roaming"))

    @pytest.mark.regression
    def test_an_isolated_session_uses_only_its_own_folder(self):
        own = os.path.join(self.root, "launch", "pyRevit")

        self.assertEqual(
            self.registered(own),
            [own, os.path.join(own, "2026"), os.path.join(own, "Extensions")],
        )
        self.assertEqual(os.listdir(os.path.join(self.root, "Roaming")), [])

    def test_a_folder_that_another_session_just_made_is_used(self):
        def lose_the_race(path):
            pathlib.Path(path).mkdir(parents=True)
            raise OSError("exists")

        own = os.path.join(self.root, "launch", "pyRevit")
        with mock.patch.object(os, "makedirs", lose_the_race):
            self.assertEqual(3, len(self.registered(own)))

    def test_every_other_session_uses_the_users_folder(self):
        users = os.path.join(self.root, "Roaming", "pyRevit")

        for override in ("", " "):
            with self.subTest(override=override):
                self.assertEqual(
                    self.registered(override),
                    [
                        users,
                        os.path.join(users, "2026"),
                        os.path.join(users, "Extensions"),
                    ],
                )


if __name__ == "__main__":
    unittest.main()
