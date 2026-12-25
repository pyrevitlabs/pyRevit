"""Host-free tests for the grid's value adapter and parameter discovery.

Loads the bundle's real ``attribute_columns.py``, ``attribute_values.py`` and
``attribute_sources.py`` on top of the real shared ``units.py`` and
``valuecodec.py``, with the fake ``DB`` namespace, document and parameters of
``test_value_codec.py``. How values are parsed and converted is tested there;
these tests cover what the grid adds.
"""

import importlib.util
import pathlib
import sys
import types
import unittest

import pytest

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

HERE = pathlib.Path(__file__).resolve().parent
BUNDLE = (
    HERE.parents[3]
    / "extensions"
    / "pyRevitTools.extension"
    / "pyRevit.tab"
    / "Modify.panel"
    / "edit3.stack"
    / "Edit.pulldown"
    / "Attribute Editor.pushbutton"
)
BUNDLE_MODULES = (
    "attribute_columns",
    "attribute_values",
    "attribute_sources",
    "attribute_grid",
)


def _load_file(name, path):
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module
    spec.loader.exec_module(module)
    return module


def load_modules():
    previous_fakes = sys.modules.get("value_codec_fakes")
    fakes = _load_file("value_codec_fakes", HERE / "test_value_codec.py")
    units, valuecodec, parser = fakes.load_modules(2026)

    quiet_logger = types.SimpleNamespace(debug=lambda *args: None)
    pyrevit = types.ModuleType("pyrevit")
    pyrevit.DB = valuecodec.DB
    pyrevit.script = types.SimpleNamespace(get_logger=lambda: quiet_logger)
    compat = types.ModuleType("pyrevit.compat")
    compat.get_elementid_value_func = lambda: int
    compat.get_elementid_from_value_func = lambda: int
    coreutils = types.ModuleType("pyrevit.coreutils")
    coreutils.get_enum_none = lambda enum: None
    framework = types.ModuleType("pyrevit.framework")
    framework.System = types.SimpleNamespace(Guid=str)
    revit = types.ModuleType("pyrevit.revit")
    revit.get_parameter_data_type = lambda definition: None
    revit.query = types.SimpleNamespace(get_param=lambda element, key: None)
    revit.units = units
    revit.valuecodec = valuecodec
    strings = types.ModuleType("attribute_strings")
    strings.t = lambda key: key

    stubs = {
        "pyrevit": pyrevit,
        "pyrevit.compat": compat,
        "pyrevit.coreutils": coreutils,
        "pyrevit.framework": framework,
        "pyrevit.revit": revit,
        "pyrevit.revit.units": units,
        "pyrevit.revit.valuecodec": valuecodec,
        "attribute_strings": strings,
    }
    names = tuple(stubs) + BUNDLE_MODULES
    previous = {name: sys.modules.get(name) for name in names}
    previous["value_codec_fakes"] = previous_fakes
    sys.modules.update(stubs)
    try:
        loaded = [_load_file(name, BUNDLE / (name + ".py")) for name in BUNDLE_MODULES]
    finally:
        for name, module_before in previous.items():
            if module_before is None:
                sys.modules.pop(name, None)
            else:
                sys.modules[name] = module_before
    return [fakes, parser] + loaded


class GridTestCase(unittest.TestCase):
    def setUp(self):
        (
            self.fakes,
            self.parser,
            self.columns,
            self.values,
            self.sources,
            self.grid,
        ) = load_modules()

    def codec(self, mode="display", **document):
        codec = self.values.CellCodec(self.fakes.Document(**document), mode)
        codec.traits_of = lambda parameter: parameter.traits
        return codec

    def parameter(self, storage, spec="text", unit_id=None, **extra):
        parameter = self.fakes.Parameter(storage, spec, **extra)
        parameter.traits = self.columns.ParameterTraits(
            storage, spec, parameter.Definition.yesno, False, unit_id, ""
        )
        return parameter

    def length(self, value=1.0, **extra):
        return self.parameter("Double", "length", "mm", value=value, **extra)

    def angle(self, value=1.0, **extra):
        return self.parameter("Double", "angle", "degrees", value=value, **extra)

    def column(self, first_parameter, field_format=None):
        column = self.columns.ColumnSpec("name|A|i", field_format=field_format)
        column.traits = first_parameter.traits
        column.available = True
        return column

    def refusal(self, codec, column, parameter, text):
        with self.assertRaises(self.values.EditError) as caught:
            codec.write(column, parameter, text)
        return str(caught.exception)


class ColumnFitTests(GridTestCase):
    def test_a_cell_of_another_spec_is_locked_in_number_mode_only(self):
        angle, length = self.angle(), self.length()
        column = self.column(angle)
        self.assertFalse(self.codec("number").is_editable(column, length))
        self.assertTrue(self.codec("number").is_editable(column, angle))
        self.assertTrue(self.codec("display").is_editable(column, length))
        self.assertTrue(self.codec("internal").is_editable(column, length))

    def test_a_locked_cell_reads_as_revits_own_text(self):
        length = self.length(shown="304.8 mm")
        self.assertEqual(
            self.codec("number").read(self.column(self.angle()), length), "304.8 mm"
        )

    def test_a_locked_cell_without_a_value_reads_empty(self):
        length = self.length(has_value=False, shown="stale")
        self.assertEqual(
            self.codec("number").read(self.column(self.angle()), length), ""
        )

    def test_typing_into_a_cell_of_another_spec_never_writes(self):
        length = self.length()
        column = self.column(self.angle())
        self.assertEqual(
            self.refusal(self.codec("number"), column, length, "5"),
            "err_spec_differs",
        )
        self.assertEqual(length.written, [])

    def test_typing_into_a_cell_of_another_kind_says_so(self):
        text = self.parameter("String")
        column = self.column(self.length())
        self.assertEqual(
            self.refusal(self.codec("display"), column, text, "x"), "err_kind_differs"
        )
        self.assertEqual(text.written, [])

    def test_a_read_only_cell_is_not_editable(self):
        length = self.length(read_only=True)
        self.assertFalse(self.codec().is_editable(self.column(length), length))

    def test_number_mode_converts_each_cell_with_its_own_unit(self):
        length = self.length()
        column = self.column(length)
        self.assertEqual(self.codec("number").read(column, length), "304.8")
        self.codec("number").write(column, length, "609.6")
        self.assertEqual(length.written, [2.0])


class ScheduleFieldFormatTests(GridTestCase):
    def in_metres(self):
        length = self.length(shown="304.8")
        return length, self.column(length, self.fakes.FormatOptions("m"))

    def test_with_symbol_mode_reads_and_parses_with_the_field_format(self):
        length, column = self.in_metres()
        codec = self.codec("display")
        self.assertEqual(codec.read(column, length), "0.3048 m grouping=False")
        codec.write(column, length, "2")
        self.assertEqual(self.parser.parsed, [("m", "2")])

    def test_number_mode_stays_in_the_unit_the_heading_names(self):
        length, column = self.in_metres()
        codec = self.codec("number")
        self.assertEqual(codec.read(column, length), "304.8")
        codec.write(column, length, "304.8")
        self.assertEqual(length.written, [1.0])


class RefusalTests(GridTestCase):
    def test_a_refusal_of_the_shared_codec_names_the_localized_string(self):
        yes_no = self.parameter(
            "Integer", definition=self.fakes.InternalDefinition("text", yesno=True)
        )
        whole = self.parameter("Integer")
        length = self.length()
        for parameter, mode, text, expected in (
            (yes_no, "display", "maybe", "err_yes_no"),
            (whole, "display", "2.5", "err_whole_number"),
            (whole, "display", "3000000000", "err_range"),
            (whole, "display", "  ", "err_empty"),
            (length, "number", "1,234", "err_number"),
        ):
            self.assertEqual(
                self.refusal(self.codec(mode), self.column(parameter), parameter, text),
                expected,
                text,
            )
            self.assertEqual(parameter.written, [], text)

    def test_the_yes_and_no_words_of_the_user_language_are_written(self):
        yes_no = self.parameter(
            "Integer", definition=self.fakes.InternalDefinition("text", yesno=True)
        )
        column = self.column(yes_no)
        codec = self.codec()
        codec.write(column, yes_no, "ui_yes")
        codec.write(column, yes_no, "ui_no")
        self.assertEqual(yes_no.written, [1, 0])


class WorksetChoiceTests(GridTestCase):
    def test_the_choices_are_the_sorted_user_worksets(self):
        codec = self.codec(worksets=("Shell", "Core"))
        self.assertEqual(codec.workset_names(), ["Core", "Shell"])


class GridChoiceTests(GridTestCase):
    def test_reference_columns_list_choices_for_each_category(self):
        document = self.fakes.Document()
        categories = [
            types.SimpleNamespace(Id=number, Name=name)
            for number, name in ((1, "Walls"), (2, "Doors"), (3, "Roofs"))
        ]
        definition = self.fakes.InternalDefinition("reference")
        elements = []
        for number, category, level, read_only in (
            (1, categories[0], "L1", False),
            (2, categories[1], "L2", False),
            (3, categories[2], "L1", True),
        ):
            target = 20 if level == "L1" else 21
            element = document.add(self.fakes.Element(number, category=category))
            parameter = self.fakes.Parameter(
                "ElementId",
                owner=element,
                definition=definition,
                value=target,
                shown=level,
                read_only=read_only,
            )
            element.LookupParameter = lambda name, found=parameter: found
            element.GetTypeId = lambda: 0
            elements.append(element)
        document.add(self.fakes.Level(20, "L1"))
        document.add(self.fakes.Level(21, "L2"))
        column = self.columns.ColumnSpec("name|Base|i")
        source = types.SimpleNamespace(
            default_columns=lambda: [column],
            elements=lambda: elements,
            to_json=lambda: {},
            title="Levels",
            sort_hints=lambda keys: [],
        )
        definition.Name = "Base"

        grid = self.grid.build_grid(document, source, None, "display")

        self.assertEqual(
            grid["columns"][0]["choices"],
            {"Walls": ["L1", "L2"], "Doors": ["L1", "L2"]},
        )


class ParameterDiscoveryTests(GridTestCase):
    def source(self, element_count):
        elements = [types.SimpleNamespace(Parameters=["common"])] * element_count
        elements.append(types.SimpleNamespace(Parameters=["rare"]))
        source = self.sources.ScratchSource(None, {"categories": [1]})
        source.iter_elements = lambda: iter(elements)
        source._type_collector = lambda: iter(elements)
        source._describe_parameter = lambda parameter, scope, no_storage: {
            "key": "name|{}|{}".format(parameter, scope),
            "heading": parameter,
            "scope": scope,
        }
        return source

    @staticmethod
    def found(entries):
        return sorted((entry["heading"], entry["scope"]) for entry in entries)

    def test_the_default_scan_reads_a_sample(self):
        self.assertEqual(
            self.found(self.source(100).available()),
            [("common", "i"), ("common", "t")],
        )

    @pytest.mark.regression
    def test_scan_all_reads_every_element_and_type(self):
        """Regression for review comment r4737013356 on pull request #4242."""
        self.assertEqual(
            self.found(self.source(6000).available(scan_all=True)),
            [("common", "i"), ("common", "t"), ("rare", "i"), ("rare", "t")],
        )


if __name__ == "__main__":
    unittest.main()
