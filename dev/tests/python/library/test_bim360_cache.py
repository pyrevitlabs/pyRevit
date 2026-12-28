"""Check clear_model_cache reports what it could not delete (regression for #4381)."""

import ast
import os
import os.path as op
from pathlib import Path
import shutil
import tempfile
import types
import unittest

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

SCRIPT = Path(__file__).resolve().parents[4] / "pyrevitlib/pyrevit/revit/bim360.py"


class _CacheModel:
    def __init__(self, folder):
        self.model_path = op.join(folder, "model.rvt")
        self.model_backup_path = op.join(folder, "backup")
        self.central_cache_model_path = op.join(folder, "central.rvt")


def _load_bim360(remove):
    tree = ast.parse(SCRIPT.read_text(encoding="utf-8"))
    functions = [
        node
        for node in tree.body
        if isinstance(node, ast.FunctionDef)
        and node.name in ("_remove_cache_part", "clear_model_cache")
    ]
    namespace = {
        "CollabCacheModel": _CacheModel,
        "coreutils": types.SimpleNamespace(fully_remove_dir=shutil.rmtree),
        "mlogger": types.SimpleNamespace(
            debug=lambda *args: None, error=lambda *args: None
        ),
        "op": op,
        "os": types.SimpleNamespace(remove=remove),
    }
    exec(
        compile(ast.Module(body=functions, type_ignores=[]), str(SCRIPT), "exec"),
        namespace,
    )
    return namespace["clear_model_cache"]


@pytest.mark.regression
class ClearModelCacheTests(unittest.TestCase):
    """The returned paths are the parts that are still on disk."""

    def setUp(self):
        """Create the three parts of one model cache."""
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.model = _CacheModel(folder.name)
        os.mkdir(self.model.model_backup_path)
        for path in (self.model.model_path, self.model.central_cache_model_path):
            Path(path).write_text("cache")

    def test_a_cleared_cache_returns_no_paths(self):
        """Every part is deleted, also when one of them never existed."""
        os.remove(self.model.central_cache_model_path)

        self.assertEqual([], _load_bim360(os.remove)(self.model))
        self.assertFalse(op.exists(self.model.model_path))

    def test_a_locked_part_is_returned_and_the_others_are_deleted(self):
        """A file that cannot be deleted is reported, not raised."""

        def remove(path):
            if path == self.model.model_path:
                raise OSError("in use")
            os.remove(path)

        self.assertEqual([self.model.model_path], _load_bim360(remove)(self.model))
        self.assertFalse(op.exists(self.model.model_backup_path))
        self.assertFalse(op.exists(self.model.central_cache_model_path))


if __name__ == "__main__":
    unittest.main()
