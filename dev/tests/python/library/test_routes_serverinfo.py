"""Regression for #4545: isolated sessions registered the same Routes port."""

import importlib.util
import os
import os.path as op
from pathlib import Path
import sys
import tempfile
import types
import unittest
from unittest import mock

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

PYREVITLIB = Path(__file__).resolve().parents[4] / "pyrevitlib/pyrevit"
REVIT_YEAR = "2026"
FIRST_PORT = 48884


def _module(name, **attributes):
    module = types.ModuleType(name)
    module.__dict__.update(attributes)
    return module


def _load(name, path):
    spec = importlib.util.spec_from_file_location(name, str(path))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


class _Session(object):
    """``routes.server.serverinfo`` as one Revit process loads it."""

    def __init__(self, process_id, app_dir, registry_dir, running):
        os.makedirs(op.join(app_dir, REVIT_YEAR))
        pyrevit = _module(
            "pyrevit",
            HOST_APP=types.SimpleNamespace(
                proc_id=process_id,
                version=REVIT_YEAR,
                pretty_name="Autodesk Revit",
            ),
            PYREVIT_APP_DIR=app_dir,
            PYREVIT_VERSION_APP_DIR=op.join(app_dir, REVIT_YEAR),
            PYREVIT_FILE_PREFIX="pyRevit_{}".format(REVIT_YEAR),
            PYREVIT_FILE_PREFIX_STAMPED="pyRevit_{}_{}_".format(REVIT_YEAR, process_id),
            PYREVIT_FILE_PREFIX_STAMPED_USER_REGEX=(
                r"^pyRevit_(?P<version>\d{4})_(?P<user>.+)_(?P<pid>\d+)_(?P<fname>.+)"
            ),
            PYREVIT_FILE_PREFIX_STAMPED_REGEX=(
                r"^pyRevit_(?P<version>\d{4})_(?P<pid>\d+)_(?P<fname>.+)"
            ),
        )
        logger = _module("pyrevit.coreutils.logger", get_logger=mock.MagicMock())
        coreutils = _module(
            "pyrevit.coreutils", cleanup_filename=lambda name: name, logger=logger
        )
        controller = types.SimpleNamespace(
            ListRunningRevits=lambda: [
                types.SimpleNamespace(ProcessId=pid) for pid in running
            ]
        )
        labs = _module(
            "pyrevit.labs",
            Common=types.SimpleNamespace(
                PyRevitLabsConsts=types.SimpleNamespace(RoutesRegistryPath=registry_dir)
            ),
            TargetApps=types.SimpleNamespace(
                Revit=types.SimpleNamespace(RevitController=controller)
            ),
        )
        userconfig = _module(
            "pyrevit.userconfig",
            user_config=types.SimpleNamespace(
                routes_port=FIRST_PORT, routes_host="127.0.0.1"
            ),
        )
        pyrevit.coreutils = coreutils
        self._modules = {
            "pyrevit": pyrevit,
            "pyrevit.coreutils": coreutils,
            "pyrevit.coreutils.logger": logger,
            "pyrevit.labs": labs,
            "pyrevit.userconfig": userconfig,
        }
        with mock.patch.dict(sys.modules, self._modules):
            coreutils.appdata = _load(
                "pyrevit.coreutils.appdata", PYREVITLIB / "coreutils/appdata.py"
            )
            self._serverinfo = _load(
                "serverinfo_under_test", PYREVITLIB / "routes/server/serverinfo.py"
            )

    def register(self):
        with mock.patch.dict(sys.modules, self._modules):
            sys.modules["serverinfo_under_test"] = self._serverinfo
            return self._serverinfo.register()

    def registered_ports(self):
        with mock.patch.dict(sys.modules, self._modules):
            sys.modules["serverinfo_under_test"] = self._serverinfo
            return sorted(
                x.server_port for x in self._serverinfo.get_registered_servers()
            )


@pytest.mark.regression
class SharedServerRegistryTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.registry = op.join(folder.name, "shared")
        self.first = _Session(
            101, op.join(folder.name, "first"), self.registry, [101, 202]
        )
        self.second = _Session(
            202, op.join(folder.name, "second"), self.registry, [101, 202]
        )

    def test_a_session_with_its_own_app_folder_takes_the_next_port(self):
        self.assertEqual(FIRST_PORT, self.first.register().server_port)

        self.assertEqual(FIRST_PORT + 1, self.second.register().server_port)

    def test_a_registry_folder_another_session_just_created_is_used(self):
        def lose_the_race(path):
            Path(path).mkdir(parents=True)
            raise FileExistsError(path)

        with mock.patch.object(os, "makedirs", lose_the_race):
            self.assertEqual(FIRST_PORT, self.first.register().server_port)

    def test_every_session_lists_the_others(self):
        self.first.register()
        self.second.register()

        self.assertEqual([FIRST_PORT, FIRST_PORT + 1], self.first.registered_ports())


if __name__ == "__main__":
    unittest.main()
