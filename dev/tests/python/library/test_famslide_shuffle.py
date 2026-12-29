"""Keep FamSlide's shuffle away from parameters it can't safely change."""

import ast
from pathlib import Path
import random
import types
import unittest
from unittest import mock


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

ACTIONS = (
    Path(__file__).resolve().parents[4]
    / "extensions/pyRevitTools.extension/pyRevit.tab/Project.panel/ptools.stack"
    / "Family.pulldown/FamSlide.pushbutton/famslide_actions.py"
)


def _load_shuffle():
    tree = ast.parse(ACTIONS.read_text(encoding="utf-8"))
    tree.body = [
        node
        for node in tree.body
        if getattr(node, "name", None) == "shuffle_parameter_values"
    ]
    scope = {"random": random, "revit": mock.MagicMock(), "DB": mock.MagicMock()}
    exec(compile(tree, str(ACTIONS), "exec"), scope)
    return scope["shuffle_parameter_values"]


class ShuffleTests(unittest.TestCase):
    """Shuffle sets the editable parameters that are not locked."""

    def test_locked_and_read_only_parameters_keep_their_values(self):
        """One value Revit can't apply would roll back the whole shuffle."""
        rows = [
            types.SimpleNamespace(
                param=name, group="yesno", is_editable=editable, locked=locked
            )
            for name, editable, locked in (
                ("free", True, False),
                ("locked", True, True),
                ("formula", False, False),
            )
        ]
        family_manager = mock.MagicMock()

        _load_shuffle()(None, family_manager, rows, "Shuffle")

        changed = [call.args[0] for call in family_manager.Set.call_args_list]
        self.assertEqual(["free"], changed)
