"""Regression tests for Selection panel tools: #4272 restyle follow-ups and later fixes.

The modules under test are loaded against stubbed pyRevit modules, so no pyRevit
or Revit is needed.
"""

import ast
import importlib.util
import pickle
import sys
import types
import unittest
import xml.etree.ElementTree as ElementTree
from pathlib import Path
from unittest import mock

import pytest

ROOT_DIR = Path(__file__).resolve().parents[4]
PYREVIT_LIB = ROOT_DIR / "pyrevitlib" / "pyrevit"
SELECTION_PANEL = (
    ROOT_DIR
    / "extensions"
    / "pyRevitTools.extension"
    / "pyRevit.tab"
    / "Selection.panel"
)
PICK_BY_VALUE = (
    SELECTION_PANEL
    / "Pick.splitpushbutton"
    / "Pick Elements by Parametervalue.pushbutton"
    / "script.py"
)
COPY_PASTE_LIB = SELECTION_PANEL / "memo.stack" / "lib" / "copypastestate"
TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"


def _module(name, **attributes):
    module = types.ModuleType(name)
    module.__dict__.update(attributes)
    return module


def _load(name, path, stubs):
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    with mock.patch.dict(sys.modules, stubs):
        spec.loader.exec_module(module)
    return module


def _compile_function(path, function_name, namespace):
    tree = ast.parse(path.read_text(encoding="utf-8"))
    for node in tree.body:
        if isinstance(node, ast.FunctionDef) and node.name == function_name:
            code = compile(ast.Module(body=[node], type_ignores=[]), str(path), "exec")
            exec(code, namespace)
            return namespace[function_name]
    raise AssertionError("{} not found".format(function_name))


class _Cancelled(Exception):
    pass


class _ScriptExit(Exception):
    pass


@pytest.mark.regression
class PickRectangleTests(unittest.TestCase):
    """#4272: ``pick_rectangle`` handles Esc like ``pick_element``."""

    def test_cancelled_pick_returns_none(self):
        """Esc returns None with and without a pick filter."""

        def cancel(*args):
            raise _Cancelled()

        pick_rectangle = _compile_function(
            PYREVIT_LIB / "revit" / "selection.py",
            "pick_rectangle",
            {
                "HOST_APP": types.SimpleNamespace(
                    uidoc=types.SimpleNamespace(
                        Selection=types.SimpleNamespace(PickElementsByRectangle=cancel)
                    )
                ),
                "RevitExceptions": types.SimpleNamespace(
                    OperationCanceledException=_Cancelled
                ),
                "mlogger": mock.Mock(),
            },
        )

        self.assertIsNone(pick_rectangle(message="pick"))
        self.assertIsNone(pick_rectangle(pick_filter=object()))


@pytest.mark.regression
class ParameterPickerTextTests(unittest.TestCase):
    """#4272: the parameter picker labels come from the locale dictionaries."""

    def test_every_locale_has_distinct_group_labels(self):
        """Equal labels would merge two groups of the picker into one."""
        source = (PYREVIT_LIB / "forms" / "selection.py").read_text(encoding="utf-8")
        keys = {
            "SelectFromList.Parameters." + node.args[0].value
            for node in ast.walk(ast.parse(source))
            if isinstance(node, ast.Call)
            and getattr(node.func, "id", None) == "_parameter_list_text"
        }
        dictionaries = list(
            (PYREVIT_LIB / "forms").glob("SelectFromList.ResourceDictionary.*.xaml")
        )

        self.assertEqual(7, len(keys))
        self.assertTrue(dictionaries)
        for path in dictionaries:
            strings = {
                element.get("{http://schemas.microsoft.com/winfx/2006/xaml}Key"): (
                    element.text
                )
                for element in ElementTree.parse(path).getroot()
            }
            self.assertLessEqual(keys, set(strings), path.name)
            self.assertEqual(len(keys), len({strings[key] for key in keys}), path.name)


@pytest.mark.regression
class PickByParameterValueTests(unittest.TestCase):
    """#4272: chosen type parameters are read from the element type."""

    def setUp(self):
        """Load the button script with a revit stub that reads fake elements."""
        revit = types.SimpleNamespace(
            query=types.SimpleNamespace(
                get_type=lambda element: element.element_type,
                get_param_value=lambda parameter: parameter,
            )
        )
        stubs = {
            "pyrevit": _module(
                "pyrevit",
                forms=types.SimpleNamespace(),
                script=types.SimpleNamespace(get_bundle_file=lambda name: name),
                revit=revit,
                EXEC_PARAMS=types.SimpleNamespace(),
            ),
            "pyrevit.coreutils": _module(
                "pyrevit.coreutils", applocales=types.SimpleNamespace()
            ),
            "selectionpick": _module("selectionpick"),
        }
        self.script = _load("pick_by_value", PICK_BY_VALUE, stubs)

    @staticmethod
    def _element(instance_values, type_values=None):
        def with_lookup(values, **attributes):
            return types.SimpleNamespace(LookupParameter=values.get, **attributes)

        element_type = None if type_values is None else with_lookup(type_values)
        return with_lookup(instance_values, element_type=element_type)

    def test_type_parameter_matches_on_the_element_type(self):
        """A type parameter does not match a like-named instance parameter."""
        source = self._element({"Mark": "A"}, {"Model": "X", "Mark": "T"})
        expected = self.script.read_parameter_values(
            source, [("Model", True), ("Mark", False)]
        )

        self.assertEqual({("Model", True): "X", ("Mark", False): "A"}, expected)
        same_type = self._element({"Mark": "B"}, {"Model": "X"})
        other_type = self._element({"Mark": "B", "Model": "X"}, {"Model": "Y"})
        self.assertTrue(self.script.matches_values(same_type, expected, False))
        self.assertFalse(self.script.matches_values(other_type, expected, False))
        self.assertFalse(self.script.matches_values(same_type, expected, True))

    def test_element_without_a_type_does_not_match_a_type_parameter(self):
        """An element without a type has no type parameter to match."""
        expected = {("Model", True): "X"}

        element = self._element({"Model": "X"})

        self.assertFalse(self.script.matches_values(element, expected, False))


@pytest.mark.regression
class FavouriteCategoryResetTests(unittest.TestCase):
    """#4272: Reset leaves only the default categories checked."""

    def test_reset_unchecks_other_categories(self):
        """A category checked by the user is unchecked by Reset."""
        revit = types.SimpleNamespace(
            query=types.SimpleNamespace(
                get_category=lambda name: types.SimpleNamespace(Name=name)
            ),
            doc=types.SimpleNamespace(
                Settings=types.SimpleNamespace(
                    Categories=types.SimpleNamespace(get_Item=lambda key: None)
                )
            ),
        )
        stubs = {
            "pyrevit": _module(
                "pyrevit",
                forms=types.SimpleNamespace(),
                script=types.SimpleNamespace(),
                revit=revit,
                DB=types.SimpleNamespace(
                    BuiltInCategory=types.SimpleNamespace(OST_AreaSchemeLines=None)
                ),
            )
        }
        favourites = _load(
            "favouritecategories",
            SELECTION_PANEL / "lib" / "favouritecategories.py",
            stubs,
        )
        options = [
            types.SimpleNamespace(name="Walls", checked=False),
            types.SimpleNamespace(name="Roofs", checked=True),
        ]

        favourites._check_defaults(["Walls"], options)

        self.assertEqual([True, False], [option.checked for option in options])


@pytest.mark.regression
class PurgeMemoryFileTests(unittest.TestCase):
    """#4272: purging keeps the ``.pym`` files of other tools."""

    def test_only_selection_memory_files_are_listed(self):
        """Copy State and navigator files are not purged."""
        selection_files = [
            "pyRevit_2026_SelList_Project.pym",
            "pyRevit_2026_SelListPrevNextIndex_Project.pym",
            "pyRevit_2026_SelListPrevNextLastId_Project.pym",
        ]
        other_files = [
            "pyRevit_2026_CropRegionAction.pym",
            "pyRevit_2026_ViewportPlacementAction_SelList_.pym",
            "pyRevit_2026_SelListing_Project.pym",
            "pyRevit_2026_Section Box Navigator_bookmarks_Project.pym",
        ]
        appdata = types.SimpleNamespace(
            list_data_files=lambda extension: [
                str(Path("data", name)) for name in selection_files + other_files
            ]
        )
        stubs = {
            "pyrevit": _module(
                "pyrevit",
                forms=types.SimpleNamespace(),
                script=types.SimpleNamespace(get_logger=lambda: None),
                revit=types.SimpleNamespace(),
                PYREVIT_FILE_PREFIX="pyRevit_2026_",
            ),
            "pyrevit.compat": _module(
                "pyrevit.compat",
                get_elementid_from_value_func=None,
                get_elementid_value_func=None,
            ),
            "pyrevit.coreutils": _module(
                "pyrevit.coreutils",
                appdata=appdata,
                applocales=types.SimpleNamespace(),
                get_exception_message=str,
            ),
        }
        memory = _load(
            "selectionmemory", SELECTION_PANEL / "lib" / "selectionmemory.py", stubs
        )

        listed = [Path(path).name for path in memory.all_memory_files()]

        self.assertEqual(selection_files, listed)


class _Point:
    def __init__(self, x, y, z=0):
        self.X, self.Y, self.Z = x, y, z

    def __add__(self, other):
        """Add two points like ``DB.XYZ`` does."""
        return _Point(self.X + other.X, self.Y + other.Y, self.Z + other.Z)


def _load_copy_paste_actions():
    transaction = mock.MagicMock()
    pyrevit = _module(
        "pyrevit",
        PyRevitException=Exception,
        forms=mock.MagicMock(),
        script=mock.MagicMock(),
        revit=mock.MagicMock(Transaction=transaction),
        DB=mock.MagicMock(XYZ=_Point),
        EXEC_PARAMS=types.SimpleNamespace(config_mode=True),
        framework=mock.MagicMock(),
    )
    pyrevit.script.exit.side_effect = _ScriptExit
    moduleutils = types.SimpleNamespace(mark=lambda name: lambda cls: cls)
    basetypes = types.SimpleNamespace(
        CopyPasteStateAction=object, COPYPASTE_MARKER_PROPNAME="marker"
    )
    strings = _module("copypastestate.strings", text=lambda key: key)
    stubs = {
        "pyrevit": pyrevit,
        "pyrevit.coreutils": _module(
            "pyrevit.coreutils",
            moduleutils=moduleutils,
            pyutils=types.SimpleNamespace(),
        ),
        "copypastestate": _module("copypastestate", basetypes=basetypes),
        "copypastestate.strings": strings,
    }
    actions = _load("copypaste_actions", COPY_PASTE_LIB / "actions.py", stubs)
    return actions, pyrevit


@pytest.mark.regression
class ViewportAxisPasteTests(unittest.TestCase):
    """#4272: X or Y paste leaves the other coordinate where it is."""

    def _paste(self, axis):
        actions, pyrevit = _load_copy_paste_actions()
        pyrevit.forms.CommandSwitchWindow.show.return_value = axis
        viewport = mock.Mock()
        viewport.GetBoxCenter.return_value = _Point(10, 20)
        pyrevit.revit.get_selection.return_value.include.return_value = [viewport]
        pyrevit.revit.doc.GetElement.return_value.CropBoxActive = False
        pyrevit.script.load_data.return_value = types.SimpleNamespace(
            alignment=actions.ALIGNMENT_BASEPOINT + " unused",
            center=_Point(1, 2),
            offset_uv=None,
        )
        action = actions.ViewportPlacementAction
        with mock.patch.object(
            action, "get_title_block_placement", return_value=_Point(100, 200)
        ):
            action().paste()
        (center,), _ = viewport.SetBoxCenter.call_args
        return center.X, center.Y

    def test_title_block_offset_is_applied_once_to_the_pasted_axis_only(self):
        """The locked axis keeps the viewport's own coordinate."""
        self.assertEqual((101, 20), self._paste("X"))
        self.assertEqual((10, 202), self._paste("Y"))
        self.assertEqual((101, 202), self._paste("XY"))


@pytest.mark.regression
class FilterOverridesCancelTests(unittest.TestCase):
    """#4272: cancelling the paste target dialog pastes nothing."""

    def test_cancelled_target_dialog_exits_before_any_transaction(self):
        """A cancelled dialog does not fall back to the active view."""
        actions, pyrevit = _load_copy_paste_actions()
        pyrevit.forms.CommandSwitchWindow.show.return_value = None

        with self.assertRaises(_ScriptExit):
            actions.FilterOverridesAction().paste()

        pyrevit.revit.Transaction.assert_not_called()
        pyrevit.revit.TransactionGroup.assert_not_called()


@pytest.mark.regression
class CropRegionTests(unittest.TestCase):
    """#4272: split crops keep every region and mismatched views are skipped."""

    def test_split_is_rebuilt_by_cutting_region_zero_from_the_last_gap(self):
        """Only splits of region 0 place their fractions predictably."""
        actions, _ = _load_copy_paste_actions()
        manager = mock.Mock()
        split = actions.SplitCrop(
            is_horizontal=False,
            ranges=[(0.0, 0.3), (0.4, 0.78), (0.9, 1.0)],
            right_direction=(1.0, 0.0, 0.0),
        )

        actions.split_crop_region(manager, split)

        calls = manager.SplitRegionVertically.call_args_list
        self.assertEqual(2, len(calls))
        self.assertEqual((0, 0.78, 0.9), calls[0].args)
        self.assertEqual(0, calls[1].args[0])
        self.assertAlmostEqual(0.3 / 0.78, calls[1].args[1])
        self.assertAlmostEqual(0.4 / 0.78, calls[1].args[2])
        manager.SplitRegionHorizontally.assert_not_called()

    def test_data_pickled_by_older_releases_reads_as_not_split(self):
        """Stored crops without the split attributes stay readable."""
        actions, _ = _load_copy_paste_actions()
        old_data = actions.CropRegionData.__new__(actions.CropRegionData)

        self.assertIsNone(old_data.split)
        self.assertEqual([], old_data.split_loops)

    def test_stored_split_needs_no_class_that_older_releases_lack(self):
        """An older release must still be able to unpickle a copied split crop."""
        actions, pyrevit = _load_copy_paste_actions()
        pyrevit.revit.serialize = lambda value: value
        split = actions.SplitCrop(True, [(0.0, 0.3), (0.4, 1.0)], (1.0, 0.0, 0.0))

        data = actions.CropRegionData(["first", "second"], None, True, split=split)

        self.assertNotIn(b"SplitCrop", pickle.dumps(data.__dict__, 2))
        self.assertEqual("first", data._cropregion_curveloop)
        self.assertEqual(split.ranges, data.split.ranges)
        self.assertTrue(data.split.is_horizontal)

    def test_view_of_the_other_kind_is_left_alone_and_listed(self):
        """A 2D crop does not switch the crop of a 3D view on or off."""
        actions, pyrevit = _load_copy_paste_actions()
        view_3d_class = type("View3D", (), {})
        pyrevit.DB.View3D = view_3d_class
        view_3d = view_3d_class()
        pyrevit.script.load_data.return_value = types.SimpleNamespace(
            crop_bbox=None, cropregion_curveloop=object()
        )
        pyrevit.revit.query.get_name.return_value = "{3D}"
        action = actions.CropRegionAction

        with mock.patch.object(action, "get_cropable_views", return_value=[view_3d]):
            action().paste()

        pyrevit.revit.Transaction.assert_not_called()
        self.assertFalse(hasattr(view_3d, "CropBoxActive"))
        pyrevit.forms.alert.assert_called_once_with("crop_views_skipped\n\n{3D}")


@pytest.mark.regression
class SectionBoxPasteTests(unittest.TestCase):
    """PR #4356: a 3D section box pastes onto a view with locked orientation."""

    def _paste(self, locked):
        actions, pyrevit = _load_copy_paste_actions()
        view = mock.Mock(IsLocked=locked)
        if locked:
            view.SetOrientation.side_effect = Exception(
                "View is locked and cannot be reoriented."
            )
        pyrevit.revit.active_view = view
        stored = types.SimpleNamespace(section_box="box", view_orientation="orient")
        pyrevit.script.load_data.return_value = stored

        actions.SectionBox3DStateAction().paste()

        return view, pyrevit.forms.alert

    def test_locked_view_gets_the_section_box_and_keeps_its_orientation(self):
        """Revit refuses to reorient a locked view; the section box still pastes."""
        view, alert = self._paste(locked=True)

        view.SetSectionBox.assert_called_once_with("box")
        view.SetOrientation.assert_not_called()
        alert.assert_called_once_with("section_box_pasted_orientation_locked")

    def test_unlocked_view_gets_section_box_and_orientation(self):
        """An unlocked view takes both, without a message."""
        view, alert = self._paste(locked=False)

        view.SetSectionBox.assert_called_once_with("box")
        view.SetOrientation.assert_called_once_with("orient")
        alert.assert_not_called()


if __name__ == "__main__":
    unittest.main()
