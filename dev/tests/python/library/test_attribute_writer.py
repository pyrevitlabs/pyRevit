"""Host-free tests for how the Attribute Editor writes grid edits.

Loads the bundle's real ``attribute_writer.py`` with a fake ``DB`` namespace, a
fake document whose transactions run Revit's commit-time failure processing
through the writer's own ``FailureCollector``, and a fake cell codec. How a
cell text is parsed is tested in ``test_attribute_values.py``; these tests
cover what ``_push`` decides per cell and per commit attempt, and which cells
a page session may write at all.
"""

import importlib.util
import pathlib
import sys
import types
import unittest

import pytest

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

BUNDLE = (
    pathlib.Path(__file__).resolve().parents[4]
    / "extensions"
    / "pyRevitTools.extension"
    / "pyRevit.tab"
    / "Modify.panel"
    / "edit3.stack"
    / "Edit.pulldown"
    / "Attribute Editor.pushbutton"
)
SCOPE_TYPE = "t"


class EditError(Exception):
    pass


class ElementType(object):
    pass


def strings(key):
    if key == "err_refused":
        return "err_refused: {0}"
    return key


def fake_db():
    return types.SimpleNamespace(
        IFailuresPreprocessor=object,
        ElementType=ElementType,
        FailureSeverity=types.SimpleNamespace(
            Warning="warning", Error="error", DocumentCorruption="corruption"
        ),
        FailureProcessingResult=types.SimpleNamespace(
            Continue="continue", ProceedWithRollBack="rollback"
        ),
    )


class Parameter(object):
    def __init__(self, value, read_only=False):
        self.value = value
        self.IsReadOnly = read_only


class Element(object):
    def __init__(self, doc, element_id, type_id=None, **values):
        self.Document = doc
        self.Id = element_id
        self.type_id = type_id
        self.params = dict(
            (key, value if isinstance(value, Parameter) else Parameter(value))
            for key, value in values.items()
        )

    def GetTypeId(self):
        return self.type_id


class TypeElement(Element, ElementType):
    pass


class Column(object):
    """Stands in for ``ColumnSpec``: finds a parameter by key on the element or its type."""

    def __init__(self, key, field_format=None):
        self.key = key
        self.scope = key.split("|")[-1]
        self.available = True

    def target(self, element):
        if self.scope == SCOPE_TYPE and not isinstance(element, ElementType):
            return element.Document.GetElement(element.GetTypeId())
        return element

    def find(self, element):
        return self.target(element).params.get(self.key)


class Codec(object):
    """Stands in for ``CellCodec``: texts are stored as they are, ``bad...`` is refused."""

    def __init__(self):
        self.writes = []

    def describe(self, column, parameter):
        column.available = True

    def read(self, column, parameter):
        return parameter.value

    def write(self, column, parameter, text):
        if text.startswith("bad"):
            raise EditError("refused " + text)
        self.writes.append(text)
        parameter.value = text


class FailureMessage(object):
    def __init__(self, element_ids, description, severity="error"):
        self.element_ids = element_ids
        self.description = description
        self.severity = severity

    def GetSeverity(self):
        return self.severity

    def GetFailingElementIds(self):
        return list(self.element_ids)

    def GetDescriptionText(self):
        return self.description


class Document(object):
    """A model whose commits run ``failures`` and roll back when the writer says so.

    ``failures`` is called with the document at commit time and returns the
    ``FailureMessage`` list Revit would post for the state the transaction left.
    """

    def __init__(self):
        self.elements = {}
        self.failures = lambda doc: []
        self.commits = []
        self.dismissed = []

    def add(self, element_id, type_id=None, **values):
        element = Element(self, element_id, type_id, **values)
        self.elements[element_id] = element
        return element

    def add_type(self, element_id, **values):
        element = TypeElement(self, element_id, None, **values)
        self.elements[element_id] = element
        return element

    def GetElement(self, element_id):
        return self.elements.get(int(element_id))

    def value(self, element_id, key):
        return self.elements[element_id].params[key].value

    def snapshot(self):
        return dict(
            ((element_id, key), parameter.value)
            for element_id, element in self.elements.items()
            for key, parameter in element.params.items()
        )

    def restore(self, snapshot):
        for (element_id, key), value in snapshot.items():
            self.elements[element_id].params[key].value = value


class Transaction(object):
    def __init__(
        self, name, doc, clear_after_rollback=False, failures_preprocessor=None
    ):
        self.doc = doc
        self.preprocessor = failures_preprocessor
        self.committed = False

    def __enter__(self):
        self.before = self.doc.snapshot()
        return self

    def __exit__(self, exc_type, exc, traceback):
        keep = exc_type is None
        if keep:
            messages = self.doc.failures(self.doc)
            if messages:
                accessor = types.SimpleNamespace(
                    GetFailureMessages=lambda: messages,
                    DeleteWarning=self.doc.dismissed.append,
                )
                outcome = self.preprocessor.PreprocessFailures(accessor)
                keep = outcome != "rollback"
        if not keep:
            self.doc.restore(self.before)
        self.committed = keep
        self.doc.commits.append(keep)
        return False


def load_writer():
    quiet_logger = types.SimpleNamespace(debug=lambda *args: None)
    pyrevit = types.ModuleType("pyrevit")
    pyrevit.DB = fake_db()
    pyrevit.framework = types.ModuleType("pyrevit.framework")
    pyrevit.revit = types.SimpleNamespace(Transaction=Transaction)
    pyrevit.script = types.SimpleNamespace(get_logger=lambda: quiet_logger)
    compat = types.ModuleType("pyrevit.compat")
    compat.get_elementid_from_value_func = lambda: int
    compat.safe_strtype = str
    columns = types.ModuleType("attribute_columns")
    columns.SCOPE_TYPE = SCOPE_TYPE
    columns.ColumnSpec = Column
    columns.id_value = int
    sources = types.ModuleType("attribute_sources")
    sources.id_value_of_field = int
    values = types.ModuleType("attribute_values")
    values.CellCodec = None
    values.EditError = EditError
    text = types.ModuleType("attribute_strings")
    text.t = strings
    stubs = {
        "pyrevit": pyrevit,
        "pyrevit.compat": compat,
        "attribute_columns": columns,
        "attribute_sources": sources,
        "attribute_values": values,
        "attribute_strings": text,
    }
    previous = dict((name, sys.modules.get(name)) for name in stubs)
    sys.modules.update(stubs)
    try:
        spec = importlib.util.spec_from_file_location(
            "attribute_writer", BUNDLE / "attribute_writer.py"
        )
        writer = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(writer)
    finally:
        for name, module in previous.items():
            if module is None:
                sys.modules.pop(name, None)
            else:
                sys.modules[name] = module
    return writer


MARK = "bip|-1|i"
COMMENT = "bip|-2|i"
FIRE = "bip|-3|t"


CURRENT = object()


def edit(row, text, key=MARK, base=CURRENT):
    change = {"row": row, "key": key, "text": text}
    if base is not None:
        change["base"] = base
    return change


def refuse_where(key, text, description="Duplicate value"):
    def failures(doc):
        return [
            FailureMessage({element_id}, description)
            for element_id, element in sorted(doc.elements.items())
            if key in element.params and element.params[key].value == text
        ]

    return failures


class PushTestCase(unittest.TestCase):
    def setUp(self):
        self.writer = load_writer()
        self.doc = Document()
        for element_id in (1, 2, 3, 4, 5):
            self.doc.add(element_id, **{MARK: "M{}".format(element_id), COMMENT: ""})
        self.codec = Codec()

    def current_text(self, change):
        element = self.doc.GetElement(change["row"])
        parameter = Column(change["key"]).find(element) if element else None
        return parameter.value if parameter is not None else ""

    def push(self, edits, force=False, blocked=None):
        based = [
            dict(change, base=self.current_text(change))
            if change.get("base") is CURRENT
            else change
            for change in edits
        ]
        return self.writer._push(self.doc, based, self.codec, {}, force, blocked or {})

    def marks(self):
        return [self.doc.value(element_id, MARK) for element_id in (1, 2, 3, 4, 5)]


class CommitTests(PushTestCase):
    def test_edits_that_revit_accepts_commit_together_in_one_transaction(self):
        results = self.push([edit(1, "A"), edit(2, "B"), edit(3, "C", key=COMMENT)])
        self.assertEqual([result["ok"] for result in results], [True, True, True])
        self.assertEqual([result["value"] for result in results], ["A", "B", "C"])
        self.assertEqual(self.doc.commits, [True])
        self.assertEqual(self.marks(), ["A", "B", "M3", "M4", "M5"])
        self.assertEqual(self.doc.value(3, COMMENT), "C")

    def test_results_keep_the_order_of_the_edits_and_leak_no_bookkeeping(self):
        results = self.push([edit(3, "C"), edit(1, "A")])
        self.assertEqual(
            [(r["row"], r["key"]) for r in results], [(3, MARK), (1, MARK)]
        )
        for result in results:
            self.assertEqual(
                set(result), {"row", "key", "ok", "value", "typeId"}, result
            )

    def test_warnings_do_not_roll_back(self):
        self.doc.failures = lambda doc: [FailureMessage({1}, "Note", "warning")]
        results = self.push([edit(1, "A")])
        self.assertTrue(results[0]["ok"])
        self.assertEqual(self.doc.commits, [True])

    @pytest.mark.regression
    def test_warnings_are_dismissed_so_revit_opens_no_dialog(self):
        """Regression for the warning finding of review comment 7484332352 on pull request #4242."""
        warning = FailureMessage({1}, "Note", "warning")
        self.doc.failures = lambda doc: [warning]
        self.push([edit(1, "A")])
        self.assertEqual(self.doc.dismissed, [warning])

    def test_warnings_are_dismissed_only_on_the_attempt_that_commits(self):
        warning = FailureMessage({1}, "Note", "warning")
        error = FailureMessage({2}, "Duplicate value")
        self.doc.failures = lambda doc: (
            [warning, error] if self.doc.value(2, MARK) == "B" else [warning]
        )
        results = self.push([edit(1, "A"), edit(2, "B")])
        self.assertFalse(results[1]["ok"])
        self.assertEqual(self.doc.dismissed, [warning])


class CellFailureTests(PushTestCase):
    def test_a_text_the_codec_refuses_fails_only_its_own_cell(self):
        results = self.push([edit(1, "A"), edit(2, "bad text"), edit(3, "C")])
        self.assertEqual([result["ok"] for result in results], [True, False, True])
        self.assertEqual(results[1]["message"], "refused bad text")
        self.assertEqual(self.doc.commits, [True])
        self.assertEqual(self.marks(), ["A", "M2", "C", "M4", "M5"])

    def test_missing_elements_parameters_and_read_only_cells_fail_up_front(self):
        self.doc.add(6, **{MARK: Parameter("locked", read_only=True)})
        results = self.push(
            [edit(99, "A"), edit(1, "B", key="bip|-7|i"), edit(6, "C"), edit(2, "D")]
        )
        self.assertEqual(
            [result.get("message") for result in results],
            ["err_element_missing", "err_not_found", "err_read_only", None],
        )
        self.assertEqual(self.doc.value(6, MARK), "locked")
        self.assertEqual(self.doc.value(2, MARK), "D")

    def test_a_blocked_element_fails_with_its_own_reason(self):
        results = self.push(
            [edit(1, "A"), edit(2, "B")], blocked={2: "Checked out by someone"}
        )
        self.assertEqual(results[1]["message"], "Checked out by someone")
        self.assertEqual(self.marks()[:2], ["A", "M2"])


class ConflictTests(PushTestCase):
    def test_a_value_that_changed_in_revit_is_a_conflict(self):
        results = self.push([edit(1, "A", base="old"), edit(2, "B", base="M2")])
        self.assertFalse(results[0]["ok"])
        self.assertTrue(results[0]["conflict"])
        self.assertEqual(results[0]["current"], "M1")
        self.assertTrue(results[1]["ok"])
        self.assertEqual(self.marks()[:2], ["M1", "B"])

    @pytest.mark.regression
    def test_an_edit_without_a_base_is_a_conflict(self):
        """Regression for the missing-base finding of review comment 7484332352 on pull request #4242."""
        results = self.push([edit(1, "A", base=None)])
        self.assertFalse(results[0]["ok"])
        self.assertTrue(results[0]["conflict"])
        self.assertEqual(results[0]["current"], "M1")
        self.assertEqual(self.marks()[0], "M1")

    def test_force_writes_an_edit_without_a_base(self):
        results = self.push([edit(1, "A", base=None)], force=True)
        self.assertTrue(results[0]["ok"])
        self.assertEqual(self.doc.value(1, MARK), "A")

    def test_force_writes_over_a_conflict(self):
        results = self.push([edit(1, "A", base="old")], force=True)
        self.assertTrue(results[0]["ok"])
        self.assertEqual(self.doc.value(1, MARK), "A")


class TypeEditTests(PushTestCase):
    def setUp(self):
        super(TypeEditTests, self).setUp()
        self.doc.add_type(10, **{FIRE: "30"})
        for element_id in (11, 12):
            self.doc.add(element_id, type_id=10, **{MARK: "", COMMENT: ""})

    def test_rows_of_one_type_write_the_type_once(self):
        results = self.push([edit(11, "60", key=FIRE), edit(12, "60", key=FIRE)])
        self.assertEqual([result["ok"] for result in results], [True, True])
        self.assertEqual([result["typeId"] for result in results], [10, 10])
        self.assertEqual([result["row"] for result in results], [11, 12])
        self.assertEqual(self.codec.writes, ["60"])
        self.assertEqual(self.doc.value(10, FIRE), "60")

    def test_rows_of_one_type_with_different_texts_are_refused(self):
        results = self.push([edit(11, "60", key=FIRE), edit(12, "90", key=FIRE)])
        self.assertTrue(results[0]["ok"])
        self.assertEqual(results[1]["message"], "err_type_mixed")
        self.assertEqual(self.doc.value(10, FIRE), "60")


class CommitRefusalTests(PushTestCase):
    def test_a_refused_element_fails_alone_and_the_rest_is_written_again(self):
        self.doc.failures = refuse_where(MARK, "dup")
        results = self.push([edit(1, "A"), edit(2, "dup"), edit(3, "C")])
        self.assertEqual([result["ok"] for result in results], [True, False, True])
        self.assertEqual(results[1]["message"], "err_refused: Duplicate value")
        self.assertEqual(self.doc.commits, [False, True])
        self.assertEqual(self.marks(), ["A", "M2", "C", "M4", "M5"])

    def test_a_refusal_that_names_no_edited_element_fails_every_written_cell(self):
        self.doc.failures = lambda doc: (
            [FailureMessage({999}, "A dependent wall failed")]
            if doc.value(1, MARK) != "M1"
            else []
        )
        results = self.push([edit(1, "A"), edit(2, "bad"), edit(3, "C")])
        self.assertEqual(
            [result["message"] for result in results],
            [
                "err_refused: A dependent wall failed",
                "refused bad",
                "err_refused: A dependent wall failed",
            ],
        )
        self.assertEqual(self.doc.commits, [False])
        self.assertEqual(self.marks(), ["M1", "M2", "M3", "M4", "M5"])

    def test_a_refusal_without_a_description_says_revit_did_not_keep_it(self):
        self.doc.failures = lambda doc: (
            [FailureMessage({999}, "")] if doc.value(1, MARK) != "M1" else []
        )
        results = self.push([edit(1, "A")])
        self.assertEqual(results[0]["message"], "err_not_committed")

    def test_retries_stop_after_the_attempt_limit_and_nothing_is_kept(self):
        def first_changed(doc):
            for element_id in (1, 2, 3, 4, 5):
                if doc.value(element_id, MARK).startswith("new"):
                    return [FailureMessage({element_id}, "No")]
            return []

        self.doc.failures = first_changed
        edits = [edit(element_id, "new") for element_id in (1, 2, 3, 4, 5)]
        results = self.push(edits)
        attempts = self.writer.MAX_COMMIT_ATTEMPTS
        self.assertEqual(self.doc.commits, [False] * attempts)
        self.assertEqual(
            [result["message"] for result in results],
            ["err_refused: No"] * attempts + ["err_not_committed"],
        )
        self.assertEqual(self.marks(), ["M1", "M2", "M3", "M4", "M5"])


def grid(rows, keys, source=None):
    return {
        "source": source or {"kind": "schedule", "id": 7},
        "columns": [{"key": key} for key in keys],
        "rows": [{"id": row} for row in rows],
    }


class ServedCellsTests(unittest.TestCase):
    """Regression for review comment r4738312374 on pull request #4242."""

    def setUp(self):
        self.writer = load_writer()
        self.served = self.writer.ServedCells()
        self.served.remember(grid([1, 2], [MARK, FIRE]))

    @pytest.mark.regression
    def test_edits_of_loaded_cells_pass(self):
        self.served.check_edits([edit(1, "A"), edit(2, "60", key=FIRE)])

    @pytest.mark.regression
    def test_an_element_that_was_never_loaded_is_refused(self):
        with self.assertRaises(EditError) as caught:
            self.served.check_edits([edit(1, "A"), edit(99, "B")])
        self.assertEqual(str(caught.exception), "err_not_served")

    @pytest.mark.regression
    def test_a_column_the_row_was_not_loaded_with_is_refused(self):
        self.served.remember(grid([3], [COMMENT], {"kind": "scratch"}))
        self.served.check_edits([edit(3, "x", key=COMMENT)])
        with self.assertRaises(EditError):
            self.served.check_edits([edit(1, "x", key=COMMENT)])
        with self.assertRaises(EditError):
            self.served.check_edits([edit(3, "x", key=MARK)])

    @pytest.mark.regression
    def test_a_row_keeps_the_columns_of_every_load(self):
        self.served.remember(grid([1], [COMMENT]))
        self.served.check_edits([edit(1, "A"), edit(1, "B", key=COMMENT)])

    @pytest.mark.regression
    def test_malformed_edits_are_refused(self):
        for malformed in ({"key": MARK}, {"row": "x", "key": MARK}, {"row": 1}):
            with self.assertRaises(EditError):
                self.served.check_edits([malformed])

    @pytest.mark.regression
    def test_only_loaded_schedules_take_a_layout(self):
        self.served.check_schedule(7)
        with self.assertRaises(EditError):
            self.served.check_schedule(8)


if __name__ == "__main__":
    unittest.main()
