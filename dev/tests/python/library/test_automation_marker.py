"""Tests for the engine-neutral Python automation markers."""

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Integration"


import ast
import io
import os
import os.path as op
import re
import shutil
import sys
import tempfile
import unittest
from pathlib import Path


ROOT_DIR = str(Path(__file__).resolve().parents[4])
PYREVITLIB_DIR = op.join(ROOT_DIR, "pyrevitlib")
if PYREVITLIB_DIR not in sys.path:
    sys.path.insert(0, PYREVITLIB_DIR)

import pyrevit_automation as automation


class AutomationMarkerTests(unittest.TestCase):
    """Metadata markers preserve the original Python objects."""

    def test_operation_preserves_function_and_metadata(self):
        @automation.operation(
            "pyrevit.units.parse-length",
            PlainEnglish="Convert a written length to Revit internal feet.",
            mode="pure",
        )
        def parse_length(value):
            return value

        self.assertEqual(3, parse_length(3))
        self.assertEqual(
            {
                "id": "pyrevit.units.parse-length",
                "PlainEnglish": "Convert a written length to Revit internal feet.",
                "mode": "pure",
                "effects": (),
                "context": "document",
                "transaction": "none",
            },
            parse_length.__pyrevit_automation__,
        )

    def test_type_marks_class_without_marking_members(self):
        @automation.type(
            "rpw.types.element",
            PlainEnglish="Wrap a Revit element for access from Python.",
        )
        class Element(object):
            def name(self):
                return "Element"

        self.assertEqual("type", Element.__pyrevit_automation__["kind"])
        self.assertFalse(hasattr(Element.name, "__pyrevit_automation__"))

    def test_rejects_invalid_metadata(self):
        with self.assertRaises(ValueError):
            automation.operation("", PlainEnglish="Read an element.")
        with self.assertRaises(ValueError):
            automation.operation("pyrevit.elements.read", PlainEnglish="")
        with self.assertRaises(ValueError):
            automation.operation(
                "pyrevit.elements.read", PlainEnglish="Read an element.", effects=[]
            )


class AutomationInputTests(unittest.TestCase):
    """Declared inputs are parsed strictly and checked before any call."""

    SPECS = (
        "name: string",
        "count: integer?",
        "ratio: number?",
        "flag: boolean?",
        "element: element?",
        "value: scalar?",
    )

    def assertRejected(self, inputs):
        with self.assertRaises(automation.InputError):
            automation.validate_inputs(self.SPECS, inputs)

    def test_inputs_are_kept_in_the_metadata_only_when_declared(self):
        @automation.operation(
            "pyrevit.elements.name",
            PlainEnglish="Read an element name.",
            inputs=("element: element", "title_on_sheet: boolean?"),
        )
        def get_name(element, title_on_sheet=False):
            return element

        @automation.operation("pyrevit.revisions.list", PlainEnglish="List.", inputs=())
        def get_revisions(doc=None):
            return doc

        self.assertEqual(
            ("element: element", "title_on_sheet: boolean?"),
            get_name.__pyrevit_automation__["inputs"],
        )
        self.assertEqual((), get_revisions.__pyrevit_automation__["inputs"])

    def test_parse_reads_name_type_and_optional_marker(self):
        self.assertEqual(
            [
                {"name": "element", "type": "element", "required": True},
                {"name": "title_on_sheet", "type": "boolean", "required": False},
            ],
            automation.parse_inputs(
                ("element: element", " title_on_sheet :boolean ? ")
            ),
        )

    def test_parse_rejects_malformed_declarations(self):
        for specs in (
            ["name: string"],
            ("name string",),
            ("name: text",),
            ("1name: string",),
            ("name: string", "name: integer?"),
            ("",),
            ("name: string!",),
        ):
            with self.assertRaises(ValueError, msg=repr(specs)):
                automation.parse_inputs(specs)
        with self.assertRaises(ValueError):
            automation.operation("a.b", PlainEnglish="Bad.", inputs=("x: text",))

    def test_valid_inputs_pass_unchanged(self):
        inputs = {
            "name": "Level 1",
            "count": 3,
            "ratio": 1.5,
            "flag": False,
            "element": 316542,
            "value": "Concrete",
        }
        self.assertIs(inputs, automation.validate_inputs(self.SPECS, inputs))
        automation.validate_inputs(self.SPECS, {"name": "x" * 256})
        for scalar in (2, 2.5, "x"):
            automation.validate_inputs(self.SPECS, {"name": "a", "value": scalar})
        self.assertRejected({"name": "a", "value": True})

    def test_missing_unknown_and_null_inputs_are_rejected(self):
        self.assertRejected({})
        self.assertRejected({"name": "a", "extra": 1})
        self.assertRejected({"name": None})
        self.assertRejected({"name": "a", "count": None})
        with self.assertRaises(automation.InputError):
            automation.validate_inputs(self.SPECS, ["name"])
        with self.assertRaises(automation.InputError):
            automation.validate_inputs((), {"anything": 1})

    def test_wrong_types_are_rejected(self):
        for bad in (
            {"name": 1},
            {"name": ""},
            {"name": "   "},
            {"name": "x" * 257},
            {"name": "a", "count": 1.0},
            {"name": "a", "count": True},
            {"name": "a", "count": "3"},
            {"name": "a", "count": 2**63},
            {"name": "a", "ratio": float("inf")},
            {"name": "a", "ratio": float("nan")},
            {"name": "a", "ratio": "1.5"},
            {"name": "a", "ratio": False},
            {"name": "a", "flag": 1},
            {"name": "a", "element": "316542"},
            {"name": "a", "element": True},
            {"name": "a", "element": 3.0},
            {"name": "a", "value": []},
            {"name": "a", "value": {}},
            {"name": "a", "value": ""},
        ):
            self.assertRejected(bad)

    def test_parse_reads_enum_and_list_types(self):
        self.assertEqual(
            [
                {"name": "kind", "type": "enum:WallType|FloorType", "required": False},
                {"name": "ids", "type": "element_ids", "required": True},
            ],
            automation.parse_inputs(
                ("kind: enum:WallType|FloorType ?", "ids: element_ids")
            ),
        )
        for bad in (
            ("kind: enum:WallType",),
            ("kind: enum:Wall Type|FloorType",),
            ("kind: enum:WallType||FloorType",),
            ("kind: enum:(WallType)|FloorType",),
            ("kind: enum:",),
            ("ids: element_idz",),
        ):
            with self.assertRaises(ValueError, msg=repr(bad)):
                automation.parse_inputs(bad)

    LIST_SPECS = (
        "elements: elements?",
        "element_id: element_id?",
        "element_ids: element_ids?",
        "point: point?",
        "points: points?",
        "strings: strings?",
        "kind: enum:WallType|FloorType?",
    )

    def test_list_point_and_enum_inputs_accept_valid_values(self):
        inputs = {
            "elements": [1, 316542],
            "element_id": 316542,
            "element_ids": [7] * automation.MAX_LIST_ITEMS,
            "point": [0, 2.5, "3m"],
            "points": [[0, 0], ["5m", "10ft"]],
            "strings": ["a", "x" * 256],
            "kind": "FloorType",
        }
        self.assertIs(inputs, automation.validate_inputs(self.LIST_SPECS, inputs))
        automation.validate_inputs(self.LIST_SPECS, {"point": (1, 2)})

    def test_list_point_and_enum_inputs_reject_invalid_values(self):
        for bad in (
            {"elements": []},
            {"elements": 42},
            {"elements": [0]},
            {"elements": [-1]},
            {"elements": [True]},
            {"elements": [None]},
            {"elements": ["42"]},
            {"element_ids": [1.0]},
            {"element_ids": [7] * (automation.MAX_LIST_ITEMS + 1)},
            {"element_ids": [2**63]},
            {"element_id": "42"},
            {"element_id": True},
            {"element_id": 0},
            {"element_id": -5},
            {"point": [1]},
            {"point": [1, 2, 3, 4]},
            {"point": [1, True]},
            {"point": [1, None]},
            {"point": [1, ""]},
            {"point": [1, "x" * 257]},
            {"point": [1, float("nan")]},
            {"point": "1,2"},
            {"point": {"x": 1, "y": 2}},
            {"points": []},
            {"points": [[0, 0], [1]]},
            {"points": [[0, 0]] * (automation.MAX_LIST_ITEMS + 1)},
            {"strings": []},
            {"strings": ["a", ""]},
            {"strings": ["a", 1]},
            {"strings": "a"},
            {"kind": "RoofType"},
            {"kind": "walltype"},
            {"kind": 1},
        ):
            with self.assertRaises(automation.InputError, msg=repr(bad)):
                automation.validate_inputs(self.LIST_SPECS, bad)

    def test_modify_operations_may_declare_inputs(self):
        @automation.operation(
            "pyrevit.walls.create",
            PlainEnglish="Create.",
            mode="modify",
            transaction="caller",
            inputs=("start: point", "end: point"),
        )
        def create_wall(start, end, doc=None):
            return start

        self.assertEqual(
            ("start: point", "end: point"),
            create_wall.__pyrevit_automation__["inputs"],
        )


def _load_operations_module():
    """Load pyrevit/agent/_operations.py without importing pyrevit itself."""
    import importlib.util

    path = op.join(PYREVITLIB_DIR, "pyrevit", "agent", "_operations.py")
    spec = importlib.util.spec_from_file_location("_operations_under_test", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


class _FakeDocument(object):
    def __init__(self, elements):
        self.elements = elements
        self.IsModifiable = False

    def GetElement(self, element_id):
        return self.elements.get(element_id[1])


class _FakeTransaction(object):
    def __init__(self, log, name, doc):
        self.log = log
        self.name = name
        self.doc = doc

    def __enter__(self):
        self.log.append(("start", self.name))
        self.doc.IsModifiable = True
        return self

    def __exit__(self, *exc_info):
        self.doc.IsModifiable = False
        self.log.append(("end", self.name))
        return False


class AutomationInvokeTests(unittest.TestCase):
    """The in-Revit half re-checks the live marker before calling."""

    @classmethod
    def setUpClass(cls):
        cls.operations = _load_operations_module()

    def setUp(self):
        import types
        from unittest import mock

        fixtures = types.ModuleType("pyrevit.fixtures")

        @automation.operation(
            "test.elements.name",
            PlainEnglish="Name an element.",
            inputs=("element: element", "upper: boolean?"),
        )
        def element_name(element, upper=False):
            return element.upper() if upper else element

        @automation.operation(
            "test.items.list", PlainEnglish="List items.", inputs=("count: integer",)
        )
        def list_items(count, doc=None):
            return [doc] * count

        @automation.operation(
            "test.units.parse",
            PlainEnglish="Parse.",
            mode="pure",
            context="none",
            inputs=("value: scalar",),
        )
        def parse(value):
            return {"parsed": value}

        @automation.operation(
            "test.walls.delete",
            PlainEnglish="Delete.",
            mode="modify",
            transaction="caller",
            inputs=("element: element",),
        )
        def delete(element):
            raise AssertionError("must never run")

        @automation.operation("test.views.list", PlainEnglish="List views.")
        def unlisted():
            raise AssertionError("must never run")

        calls = self.calls = []

        @automation.operation(
            "test.elements.rename",
            PlainEnglish="Rename.",
            mode="modify",
            transaction="caller",
            inputs=("element: element", "new_name: string"),
        )
        def rename(element, new_name, doc=None):
            calls.append(("rename", element, new_name, doc.IsModifiable))
            return new_name

        @automation.operation(
            "test.walls.trace",
            PlainEnglish="Trace.",
            mode="modify",
            transaction="caller",
            inputs=(
                "points: points",
                "start: point",
                "ids: element_ids",
                "id: element_id",
                "hosts: elements",
                "tags: strings",
                "kind: enum:WallType|FloorType",
            ),
        )
        def trace(points, start, ids, id, hosts, tags, kind):
            return {
                "points": points,
                "start": start,
                "ids": ids,
                "id": id,
                "hosts": hosts,
                "tags": tags,
                "kind": kind,
            }

        @automation.operation(
            "test.model.owned",
            PlainEnglish="Own transaction.",
            mode="modify",
            transaction="owner",
            inputs=(),
        )
        def owned(doc=None):
            calls.append(("owned", doc.IsModifiable))

        @automation.operation(
            "test.model.loose",
            PlainEnglish="No transaction.",
            mode="modify",
            transaction="none",
            inputs=(),
        )
        def loose():
            calls.append(("loose",))

        @automation.operation(
            "test.counts.things",
            PlainEnglish="Count.",
            inputs=(),
        )
        def count_things(doc=None):
            return doc

        @automation.operation(
            "test.items.stream",
            PlainEnglish="Stream items.",
            inputs=("count: integer",),
        )
        def stream_items(count):
            return (index for index in range(count))

        for function in (
            element_name,
            list_items,
            stream_items,
            parse,
            delete,
            unlisted,
            rename,
            trace,
            owned,
            count_things,
        ):
            setattr(fixtures, function.__name__, function)
        fixtures.unmarked = lambda: None

        compat = types.ModuleType("pyrevit.compat")
        compat.get_elementid_from_value_func = lambda: (
            lambda value: (
                "ElementId",
                value,
            )
        )
        package = types.ModuleType("pyrevit")
        package.__path__ = []
        package_dir = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, package_dir)
        package.__file__ = op.join(package_dir, "__init__.py")
        marked_ids = (
            "test.elements.name",
            "test.items.list",
            "test.units.parse",
            "test.walls.delete",
            "test.views.list",
            "test.items.stream",
            "test.marker.none",
            "test.elements.rename",
            "test.walls.trace",
            "test.model.owned",
            "test.counts.things",
        )
        with io.open(op.join(package_dir, "fixtures.py"), "w", encoding="utf-8") as f:
            f.write(
                "".join('operation("{}")\n'.format(marked) for marked in marked_ids)
            )
        with io.open(op.join(package_dir, "sideeffect.py"), "w", encoding="utf-8") as f:
            f.write('"""Mentions "test.elements.name" in its docstring."""\n')
            f.write("raise AssertionError('imported')\n")
        patcher = mock.patch.dict(
            sys.modules,
            {
                "pyrevit": package,
                "pyrevit.fixtures": fixtures,
                "pyrevit.compat": compat,
            },
        )
        patcher.start()
        self.addCleanup(patcher.stop)
        self.doc = _FakeDocument({42: "wall", 7: "door"})
        self.transactions = []
        patch_transaction = mock.patch.object(
            self.operations,
            "_transaction",
            lambda name, doc: _FakeTransaction(self.transactions, name, doc),
        )
        patch_transaction.start()
        self.addCleanup(patch_transaction.stop)

    def invoke(self, function, automation_id, inputs, doc=None, module=None, **options):
        operation = {
            "id": automation_id,
            "module": module or "pyrevit.fixtures",
            "function": function,
        }
        return self.operations.invoke(operation, inputs, doc, **options)

    def test_modify_operations_need_allow_modify(self):
        for function, automation_id in (
            ("rename", "test.elements.rename"),
            ("owned", "test.model.owned"),
        ):
            with self.assertRaises(self.operations.OperationError, msg=function):
                self.invoke(
                    function,
                    automation_id,
                    {"element": 42, "new_name": "W1"},
                    self.doc,
                )
        self.assertEqual([], self.calls)

    def test_allow_modify_runs_a_caller_operation_inside_a_transaction(self):
        result = self.invoke(
            "rename",
            "test.elements.rename",
            {"element": 42, "new_name": "W1"},
            self.doc,
            allow_modify=True,
        )

        self.assertEqual({"value": "W1"}, result)
        self.assertEqual([("rename", "wall", "W1", True)], self.calls)
        self.assertEqual(
            [
                ("start", "pyRevit agent: test.elements.rename"),
                ("end", "pyRevit agent: test.elements.rename"),
            ],
            self.transactions,
        )

    def test_allow_modify_reuses_an_open_transaction(self):
        self.doc.IsModifiable = True
        self.invoke(
            "rename",
            "test.elements.rename",
            {"element": 7, "new_name": "D1"},
            self.doc,
            allow_modify=True,
        )
        self.assertEqual([("rename", "door", "D1", True)], self.calls)
        self.assertEqual([], self.transactions)

    def test_an_operation_that_owns_its_transaction_gets_none(self):
        self.invoke("owned", "test.model.owned", {}, self.doc, allow_modify=True)
        self.assertEqual([("owned", False)], self.calls)
        self.assertEqual([], self.transactions)

    def test_allow_modify_refuses_read_only_operations(self):
        with self.assertRaises(self.operations.OperationError):
            self.invoke(
                "list_items",
                "test.items.list",
                {"count": 1},
                self.doc,
                allow_modify=True,
            )
        with self.assertRaises(self.operations.OperationError):
            self.invoke("parse", "test.units.parse", {"value": "x"}, allow_modify=True)

    def test_list_and_point_inputs_are_converted(self):
        result = self.invoke(
            "trace",
            "test.walls.trace",
            {
                "points": [[0, 0], ["5m", 2.5, 1]],
                "start": [1, "2ft"],
                "ids": [42, 7],
                "id": 9,
                "hosts": [7],
                "tags": ["a", "b"],
                "kind": "FloorType",
            },
            self.doc,
            allow_modify=True,
        )["value"]

        self.assertEqual([[0, 0], ["5m", 2.5, 1]], result["points"])
        self.assertEqual([1, "2ft"], result["start"])
        self.assertEqual([["ElementId", 42], ["ElementId", 7]], result["ids"])
        self.assertEqual(["ElementId", 9], result["id"])
        self.assertEqual(["door"], result["hosts"])
        self.assertEqual(["a", "b"], result["tags"])
        self.assertEqual("FloorType", result["kind"])

    def test_a_document_operation_without_inputs_gets_the_document(self):
        self.assertEqual(
            {"value": self.doc},
            self.invoke("count_things", "test.counts.things", {}, self.doc),
        )

    def test_element_inputs_are_resolved_in_the_active_document(self):
        self.assertEqual(
            {"value": "WALL"},
            self.invoke(
                "element_name",
                "test.elements.name",
                {"element": 42, "upper": True},
                self.doc,
            ),
        )
        with self.assertRaises(automation.InputError):
            self.invoke("element_name", "test.elements.name", {"element": 99}, self.doc)

    def test_the_document_is_passed_only_to_functions_that_take_it(self):
        result = self.invoke("list_items", "TEST.items.LIST", {"count": 2}, self.doc)
        self.assertEqual([self.doc, self.doc], result["value"])
        self.assertEqual(
            {"value": "wall"},
            self.invoke(
                "element_name", "test.elements.name", {"element": 42}, self.doc
            ),
        )

    def test_modify_with_no_transaction_is_not_invocable(self):
        with self.assertRaises(self.operations.OperationError):
            self.invoke("loose", "test.model.loose", {}, self.doc, allow_modify=True)
        self.assertEqual([], self.calls)
        self.assertEqual(("caller", "owner"), self.operations.MODIFY_TRANSACTIONS)

    def test_an_uncommitted_transaction_raises_instead_of_returning(self):
        class _Uncommitted(_FakeTransaction):
            committed = False

        self.operations._transaction = lambda name, doc: _Uncommitted(
            self.transactions, name, doc
        )
        with self.assertRaises(self.operations.OperationError):
            self.invoke(
                "rename",
                "test.elements.rename",
                {"element": 42, "new_name": "W1"},
                self.doc,
                allow_modify=True,
            )

    def test_revit_objects_in_results_become_plain_json(self):
        import json
        import types

        def point(x, y, z):
            return types.SimpleNamespace(X=x, Y=y, Z=z)

        box = types.SimpleNamespace(Min=point(0, 1, 2), Max=point(3, 4, 5))
        self.assertEqual(
            {"value": {"min": [0.0, 1.0, 2.0], "max": [3.0, 4.0, 5.0]}},
            self.operations._bounded(box),
        )
        self.assertEqual({"value": None}, self.operations._bounded(None))

        class ProjectInfo(object):
            project_name = "Tower"
            number = "42"
            BuildingName = "A"

        info = self.operations._bounded(ProjectInfo())
        self.assertEqual(
            {"value": {"name": "Tower", "number": "42", "building_name": "A"}}, info
        )

        parameter = types.SimpleNamespace(
            Definition=types.SimpleNamespace(Name="Mark"),
            StorageType="String",
            HasValue=True,
            IsReadOnly=False,
            AsString=lambda: "M1",
            AsValueString=lambda: "M1",
        )
        self.assertEqual(
            {
                "value": {
                    "name": "Mark",
                    "storage_type": "String",
                    "is_read_only": False,
                    "has_value": True,
                    "value": "M1",
                    "value_string": "M1",
                }
            },
            self.operations._bounded(parameter),
        )

        class Workset(object):
            Id = types.SimpleNamespace(IntegerValue=3)
            Name = "Shared"
            Kind = "UserWorkset"
            IsOpen = True
            IsEditable = False
            Owner = "me"

        class Category(object):
            Id = types.SimpleNamespace(IntegerValue=-2000011)
            Name = "Walls"
            CategoryType = "Model"

        self.assertEqual(
            {
                "id": 3,
                "name": "Shared",
                "kind": "UserWorkset",
                "is_open": True,
                "is_editable": False,
                "owner": "me",
            },
            self.operations._bounded(Workset())["value"],
        )
        self.assertEqual(
            {"id": -2000011, "name": "Walls", "category_type": "Model"},
            self.operations._bounded(Category())["value"],
        )

        class XYZPoint(object):
            x, y, z = 1, 0, 0

        grouped = self.operations._bounded({XYZPoint(): [box]})
        self.assertEqual(
            [
                {
                    "direction": [1.0, 0.0, 0.0],
                    "elements": [{"min": [0.0, 1.0, 2.0], "max": [3.0, 4.0, 5.0]}],
                }
            ],
            grouped["value"],
        )
        for result in (box, info, parameter, Workset(), Category(), {XYZPoint(): [1]}):
            json.dumps(self.operations._bounded(result))

    def test_list_results_are_bounded(self):
        result = self.invoke("list_items", "test.items.list", {"count": 250}, self.doc)
        self.assertEqual(self.operations.MAX_LIST_ITEMS, len(result["value"]))
        self.assertEqual(250, result["total"])
        self.assertTrue(result["truncated"])
        small = self.invoke("list_items", "test.items.list", {"count": 1}, self.doc)
        self.assertEqual({"value": [self.doc], "total": 1, "truncated": False}, small)

    def test_iterator_results_are_bounded_too(self):
        result = self.invoke(
            "stream_items", "test.items.stream", {"count": 250}, self.doc
        )
        self.assertEqual(list(range(self.operations.MAX_LIST_ITEMS)), result["value"])
        self.assertEqual(250, result["total"])
        self.assertTrue(result["truncated"])

    def test_a_pure_operation_runs_without_a_document(self):
        self.assertEqual(
            {"value": {"parsed": "8:12"}},
            self.invoke("parse", "test.units.parse", {"value": "8:12"}),
        )

    def test_a_document_operation_needs_a_document(self):
        with self.assertRaises(self.operations.OperationError):
            self.invoke("list_items", "test.items.list", {"count": 1})
        with self.assertRaises(self.operations.OperationError):
            self.invoke("element_name", "test.elements.name", {"element": 42})

    def test_inputs_are_validated_before_the_call(self):
        with self.assertRaises(automation.InputError):
            self.invoke("list_items", "test.items.list", {"count": "2"}, self.doc)
        with self.assertRaises(automation.InputError):
            self.invoke(
                "list_items", "test.items.list", {"count": 2, "doc": "x"}, self.doc
            )

    def test_a_module_that_does_not_mark_the_operation_is_never_imported(self):
        """An unmarked module's import side effects never run."""
        from unittest import mock

        with mock.patch.object(
            self.operations.importlib,
            "import_module",
            wraps=self.operations.importlib.import_module,
        ) as import_module:
            with self.assertRaises(self.operations.OperationError):
                self.invoke(
                    "anything", "test.elements.name", {}, module="pyrevit.sideeffect"
                )
        self.assertNotIn(
            "pyrevit.sideeffect",
            [call.args[0] for call in import_module.call_args_list],
        )

    def test_a_marker_without_an_id_is_refused(self):
        """A marker id of None is refused, not an AttributeError."""

        def unnamed():
            raise AssertionError("must never run")

        unnamed.__pyrevit_automation__ = {"id": None}
        sys.modules["pyrevit.fixtures"].unnamed = unnamed
        with self.assertRaises(self.operations.OperationError):
            self.invoke("unnamed", "test.marker.none", {})

    def test_only_marked_invocable_operations_run(self):
        for function, automation_id, module in (
            ("delete", "test.walls.delete", None),
            ("unlisted", "test.views.list", None),
            ("unmarked", "test.unmarked", None),
            ("missing", "test.missing", None),
            ("parse", "test.other.id", None),
            ("system", "os.system", "os"),
            ("system", "os.system", "pyrevitx.os"),
        ):
            with self.assertRaises(self.operations.OperationError, msg=function):
                self.invoke(
                    function, automation_id, {"element": 42}, self.doc, module=module
                )


STRING_LITERAL = re.compile(r"""^(?:"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*')$""")
MARKER_DECORATORS = ("operation", "type")


def _marker_files():
    for directory, _, files in os.walk(PYREVITLIB_DIR):
        for name in files:
            if not name.endswith(".py"):
                continue
            path = op.join(directory, name)
            with io.open(path, encoding="utf-8") as source_file:
                source = source_file.read()
            if "@automation." in source:
                yield path, source


def _markers(tree):
    for node in ast.walk(tree):
        for decorator in getattr(node, "decorator_list", []):
            if (
                isinstance(decorator, ast.Call)
                and isinstance(decorator.func, ast.Attribute)
                and isinstance(decorator.func.value, ast.Name)
                and decorator.func.value.id == "automation"
                and decorator.func.attr in MARKER_DECORATORS
            ):
                yield node, decorator


class AutomationSourceMarkerTests(unittest.TestCase):
    """Every marker in pyrevitlib is one the CLI library index can read.

    The index skips a marker it cannot read and an id used twice, so this test
    is what keeps those mistakes from silently dropping an API from agents.
    """

    def test_markers_are_readable_and_ids_unique(self):
        problems = []
        owners = {}
        for path, source in _marker_files():
            relative = op.relpath(path, PYREVITLIB_DIR)
            try:
                tree = ast.parse(source, path)
            except SyntaxError as error:
                problems.append("{}: cannot parse ({})".format(relative, error))
                continue
            for node, marker in _markers(tree):
                where = "{}:{} {}".format(relative, marker.lineno, node.name)
                literal_id = (
                    ast.get_source_segment(source, marker.args[0])
                    if marker.args
                    else None
                )
                plain_english = next(
                    (
                        ast.get_source_segment(source, keyword.value)
                        for keyword in marker.keywords
                        if keyword.arg == "PlainEnglish"
                    ),
                    None,
                )
                if not literal_id or not STRING_LITERAL.match(literal_id):
                    problems.append(where + ": id must be one string literal")
                    continue
                if not plain_english or not STRING_LITERAL.match(plain_english):
                    problems.append(where + ": PlainEnglish must be one string literal")
                marker_id = ast.literal_eval(literal_id).lower()
                if marker_id in owners:
                    problems.append(
                        "{}: id {!r} is also used by {}".format(
                            where, marker_id, owners[marker_id]
                        )
                    )
                else:
                    owners[marker_id] = where
        self.assertTrue(owners, "no automation markers found in pyrevitlib")
        self.assertEqual([], problems)

    def test_declared_inputs_match_the_function_they_mark(self):
        """run_automation calls ``function(**inputs)``, so the two must agree.

        Inputs belong only on module-level query or pure operations that open
        no transaction (the ones run_automation calls) or module-level modify
        operations (the ones run_modify calls through ``operation``), every
        input names a parameter, and every parameter without a default other
        than ``doc`` is a required input.
        """
        problems = []
        declared = 0
        for path, source in _marker_files():
            relative = op.relpath(path, PYREVITLIB_DIR)
            tree = ast.parse(source, path)
            module_level = set(
                node for node in tree.body if isinstance(node, ast.FunctionDef)
            )
            for node, marker in _markers(tree):
                keywords = dict((k.arg, k.value) for k in marker.keywords)
                if "inputs" not in keywords:
                    continue
                declared += 1
                where = "{}:{} {}".format(relative, marker.lineno, node.name)
                try:
                    specs = ast.literal_eval(keywords["inputs"])
                    parsed = automation.parse_inputs(specs)
                except ValueError as error:
                    problems.append("{}: {}".format(where, error))
                    continue
                if not all(
                    isinstance(element, ast.Constant) and isinstance(element.value, str)
                    for element in keywords["inputs"].elts
                ):
                    problems.append(where + ": inputs must be string literals")
                mode = (
                    ast.literal_eval(keywords["mode"])
                    if "mode" in keywords
                    else "query"
                )
                transaction = (
                    ast.literal_eval(keywords["transaction"])
                    if "transaction" in keywords
                    else "none"
                )
                read_only = mode in ("query", "pure") and transaction == "none"
                modify = mode == "modify" and transaction in (
                    "none",
                    "caller",
                    "owner",
                )
                if (
                    marker.func.attr != "operation"
                    or node not in module_level
                    or not (read_only or modify)
                ):
                    problems.append(
                        where + ": inputs are only for module-level query or pure "
                        "operations without a transaction, or modify operations"
                    )
                    continue
                arguments = node.args.args
                defaults = len(node.args.defaults)
                names = [argument.arg for argument in arguments]
                required = set(names[: len(names) - defaults]) - {"doc"}
                given = set(spec["name"] for spec in parsed)
                for spec in parsed:
                    if spec["name"] not in names or spec["name"] == "doc":
                        problems.append(
                            "{}: input {!r} is not a parameter".format(
                                where, spec["name"]
                            )
                        )
                    elif spec["required"] != (spec["name"] in required):
                        problems.append(
                            "{}: input {!r} must be {} like its parameter".format(
                                where,
                                spec["name"],
                                "required" if spec["name"] in required else "optional",
                            )
                        )
                for name in sorted(required - given):
                    problems.append(
                        "{}: parameter {!r} has no default and no input".format(
                            where, name
                        )
                    )
                if node.args.vararg or node.args.kwarg or node.args.kwonlyargs:
                    problems.append(
                        where + ": *args, **kwargs and keyword-only "
                        "parameters cannot be inputs"
                    )
        self.assertTrue(declared, "no automation marker declares inputs")
        self.assertEqual([], problems)


class CountModuleTests(unittest.TestCase):
    """``pyrevit.revit.count`` is exported and its document counts default the document."""

    DOCUMENT_COUNTS = (
        "count_analytical_model_activated",
        "count_linked_dwg_files",
        "count_in_place_families",
        "count_total_families",
        "count_revision_clouds",
        "count_groups",
    )

    @staticmethod
    def _tree(*parts):
        with io.open(op.join(PYREVITLIB_DIR, *parts), encoding="utf-8") as source:
            return ast.parse(source.read())

    def test_pyrevit_revit_imports_count(self):
        imported = [
            alias.name
            for node in self._tree("pyrevit", "revit", "__init__.py").body
            if isinstance(node, ast.ImportFrom) and node.module == "pyrevit.revit.db"
            for alias in node.names
        ]
        self.assertIn("count", imported)

    def test_document_counts_take_an_optional_doc(self):
        functions = dict(
            (node.name, node)
            for node in self._tree("pyrevit", "revit", "db", "count.py").body
            if isinstance(node, ast.FunctionDef)
        )
        for name in self.DOCUMENT_COUNTS:
            arguments = functions[name].args
            self.assertEqual(["doc"], [argument.arg for argument in arguments.args])
            self.assertEqual(1, len(arguments.defaults), name)
            self.assertIsNone(arguments.defaults[0].value, name)


if __name__ == "__main__":
    unittest.main()
