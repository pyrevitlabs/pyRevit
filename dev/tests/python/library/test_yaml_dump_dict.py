"""Check yaml.dump_dict hands YamlDotNet .NET values.

Regression for #4398 (CPython objects) and #4381 (IronPython key order).
"""

import importlib.util
from collections import OrderedDict
from pathlib import Path
import sys
import tempfile
import types
import unittest
from unittest.mock import patch

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

SCRIPT = Path(__file__).resolve().parents[4] / "pyrevitlib/pyrevit/coreutils/yaml.py"


class _Dictionary(dict):
    pass


class _List(list):
    def Add(self, value):
        self.append(value)


class _Int64(int):
    pass


class _Generic:
    def __init__(self, collection):
        self.collection = collection

    def __getitem__(self, _):
        return self.collection


class _Serializer:
    def __init__(self, serialized):
        self.serialized = serialized

    def Serialize(self, graph):
        self.serialized.append(graph)
        return "parameters:\r\n  Width: 600\r\n"


def _module(name, **attributes):
    module = types.ModuleType(name)
    module.__dict__.update(attributes)
    return module


def _load_yaml(*, ironpython, serialized):
    builder = types.SimpleNamespace(Build=lambda: _Serializer(serialized))
    libyaml = types.SimpleNamespace(
        Serialization=types.SimpleNamespace(SerializerBuilder=lambda: builder)
    )
    modules = {
        "pyrevit": _module("pyrevit"),
        "pyrevit.framework": _module(
            "pyrevit.framework",
            StringReader=object,
            KeyValuePair=object,
            List=_Generic(_List),
            Dictionary=_Generic(_Dictionary),
            System=types.SimpleNamespace(Object=object, Int64=_Int64),
        ),
        "pyrevit.labs": _module("pyrevit.labs", libyaml=libyaml),
        "pyrevit.compat": _module(
            "pyrevit.compat", PY2=False, PY3=True, IRONPY=ironpython
        ),
    }
    with patch.dict(sys.modules, modules):
        spec = importlib.util.spec_from_file_location("_pyrevit_yaml", str(SCRIPT))
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
    return module


def _config():
    width = OrderedDict(
        [("type", "Length"), ("instance", True), ("formula", None), ("default", 600)]
    )
    return OrderedDict(
        [
            ("parameters", OrderedDict([("Width", width), ("Wärme 建筑", {})])),
            ("types", {"600 x 600": {"Width": 600, "ratio": 0.5}}),
            ("tags", ["a", ("b", 2)]),
            ("levels", {1: "ground"}),
        ]
    )


@pytest.mark.regression
class YamlDumpDictTests(unittest.TestCase):
    """dump_dict passes .NET collections to YamlDotNet on both engines."""

    def setUp(self):
        """Give each test its own output file."""
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.path = str(Path(folder.name) / "family.yaml")
        self.serialized = []

    def _dump(self, *, ironpython):
        yaml = _load_yaml(ironpython=ironpython, serialized=self.serialized)
        yaml.dump_dict(_config(), self.path)
        return self.serialized[0]

    def test_on_cpython_dicts_and_lists_become_dotnet_collections_in_order(self):
        """Nested dicts, lists and tuples reach YamlDotNet as .NET collections."""
        graph = self._dump(ironpython=False)

        self.assertIsInstance(graph, _Dictionary)
        self.assertEqual(["parameters", "types", "tags", "levels"], list(graph))
        self.assertEqual(["Width", "Wärme 建筑"], list(graph["parameters"]))
        self.assertIsInstance(graph["parameters"]["Width"], _Dictionary)
        self.assertIsInstance(graph["tags"], _List)
        self.assertIsInstance(graph["tags"][1], _List)

    def test_on_cpython_ints_become_int64_and_other_scalars_stay(self):
        """Ints, as keys or values, become Int64; booleans, None, floats and text stay."""
        graph = self._dump(ironpython=False)

        width = graph["parameters"]["Width"]
        self.assertIs(type(width["default"]), _Int64)
        self.assertIs(type(graph["types"]["600 x 600"]["Width"]), _Int64)
        self.assertIs(type(graph["tags"][1][1]), _Int64)
        self.assertEqual([_Int64], [type(key) for key in graph["levels"]])
        self.assertIs(width["instance"], True)
        self.assertIsNone(width["formula"])
        self.assertEqual(0.5, graph["types"]["600 x 600"]["ratio"])
        self.assertEqual("Length", width["type"])

    def test_on_ironpython_mappings_keep_their_key_order(self):
        """IronPython dicts lose their order in .NET, so they are converted too."""
        graph = self._dump(ironpython=True)

        self.assertIsInstance(graph, _Dictionary)
        self.assertEqual(["parameters", "types", "tags", "levels"], list(graph))
        self.assertIsInstance(graph["parameters"]["Width"], _Dictionary)

    def test_the_file_is_written_with_line_feeds(self):
        """The YAML file ends each line with a single line feed."""
        self._dump(ironpython=False)

        self.assertEqual(b"parameters:\n  Width: 600\n", Path(self.path).read_bytes())


if __name__ == "__main__":
    unittest.main()
