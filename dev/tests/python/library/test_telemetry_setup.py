"""Regression for #4545: loading pyRevit rewrote the config file it had read."""

import ast
from pathlib import Path
import unittest
from unittest import mock

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

TELEMETRY = (
    Path(__file__).resolve().parents[4] / "pyrevitlib/pyrevit/telemetry/__init__.py"
)


def _run_setup_telemetry(user_config):
    tree = ast.parse(TELEMETRY.read_text(encoding="utf-8"))
    tree.body = [node for node in tree.body if isinstance(node, ast.FunctionDef)]
    namespace = {
        name: mock.MagicMock()
        for name in (
            "HOST_APP",
            "EventTelemetry",
            "coreutils",
            "envvars",
            "op",
            "mlogger",
            "sessioninfo",
            "telemetry_events",
        )
    }
    namespace["user_config"] = user_config
    namespace["FILE_LOG_EXT"] = "json"
    namespace["FILE_LOG_FILENAME_TEMPLATE"] = "{}_{}_telemetry.{}"
    namespace["PYREVIT_FILE_PREFIX"] = "pyRevit"
    exec(compile(tree, str(TELEMETRY), "exec"), namespace)
    namespace["coreutils"].is_blank.return_value = True
    namespace["coreutils"].hex2int_long.return_value = 0
    namespace["setup_telemetry"]("session-id")


@pytest.mark.regression
class SetupTelemetryTests(unittest.TestCase):
    def test_setup_leaves_the_config_file_alone(self):
        user_config = mock.MagicMock()

        _run_setup_telemetry(user_config)

        user_config.save_changes.assert_not_called()


if __name__ == "__main__":
    unittest.main()
