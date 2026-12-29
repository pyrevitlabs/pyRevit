"""Host-free tests for Align with 3D View on a plan view's crop.

Loads ``sectionbox_utils.py`` with a stubbed ``pyrevit``. The fake view keeps
what Revit does: rotating the crop element turns the crop box's frame, and a
custom crop shape blocks the navigator from resizing the crop.
"""

import contextlib
import importlib.util
import math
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
    / "3D.pulldown"
    / "Section Box Navigator.pushbutton"
)


class XYZ:
    def __init__(self, x, y, z):
        self.X, self.Y, self.Z = float(x), float(y), float(z)


class Transform:
    def __init__(self, angle=0.0, origin=(0.0, 0.0, 0.0)):
        self.angle = angle
        self.Origin = XYZ(*origin)
        self.BasisX = XYZ(math.cos(angle), math.sin(angle), 0)
        self.BasisY = XYZ(-math.sin(angle), math.cos(angle), 0)

    def OfPoint(self, point):
        cos, sin = math.cos(self.angle), math.sin(self.angle)
        return XYZ(
            self.Origin.X + cos * point.X - sin * point.Y,
            self.Origin.Y + sin * point.X + cos * point.Y,
            self.Origin.Z + point.Z,
        )

    @property
    def Inverse(self):
        return InverseTransform(self)


class InverseTransform:
    def __init__(self, transform):
        self.transform = transform

    def OfPoint(self, point):
        cos, sin = math.cos(self.transform.angle), math.sin(self.transform.angle)
        dx = point.X - self.transform.Origin.X
        dy = point.Y - self.transform.Origin.Y
        return XYZ(
            cos * dx + sin * dy,
            -sin * dx + cos * dy,
            point.Z - self.transform.Origin.Z,
        )


class Box:
    def __init__(self, transform, low, high):
        self.Transform = transform
        self.Min = XYZ(*low)
        self.Max = XYZ(*high)


class Line:
    def __init__(self, start, end):
        self.start, self.end = start, end

    @classmethod
    def CreateBound(cls, start, end):
        return cls(start, end)


class ShapeManager:
    def __init__(self):
        self.ShapeSet = False
        self.CanHaveShape = True

    def SetCropShape(self, loop):
        self.ShapeSet = True

    def RemoveCropRegionShape(self):
        self.ShapeSet = False


class PlanView:
    def __init__(self):
        self.crop = Box(Transform(), (-5, -5, -1), (5, 5, 1))
        self.shape_manager = ShapeManager()

    @property
    def CropBox(self):
        crop = self.crop
        return Box(
            crop.Transform,
            (crop.Min.X, crop.Min.Y, crop.Min.Z),
            (crop.Max.X, crop.Max.Y, crop.Max.Z),
        )

    @CropBox.setter
    def CropBox(self, box):
        if self.shape_manager.ShapeSet:
            raise AssertionError("a shaped crop cannot take a crop box")
        self.crop = box

    def GetCropRegionShapeManager(self):
        return self.shape_manager


def rotate_crop_element(view, axis, angle):
    center = axis.start
    old = view.crop.Transform
    cos, sin = math.cos(angle), math.sin(angle)
    dx, dy = old.Origin.X - center.X, old.Origin.Y - center.Y
    view.crop.Transform = Transform(
        old.angle + angle,
        (center.X + cos * dx - sin * dy, center.Y + sin * dx + cos * dy, 0),
    )


def load_utils(view):
    db = types.SimpleNamespace(
        XYZ=XYZ,
        Line=Line,
        CurveLoop=lambda: types.SimpleNamespace(Append=lambda curve: None),
        ElementTransformUtils=types.SimpleNamespace(
            RotateElement=lambda doc, element_id, axis, angle: rotate_crop_element(
                view, axis, angle
            )
        ),
    )
    pyrevit = types.ModuleType("pyrevit")
    pyrevit.DB = db
    revit = types.ModuleType("pyrevit.revit")
    revit.Transaction = lambda name: contextlib.nullcontext()
    pyrevit.revit = revit
    compat = types.ModuleType("pyrevit.compat")
    compat.get_elementid_value_func = lambda: int
    compat.get_elementid_from_value_func = lambda: int
    coreutils = types.ModuleType("pyrevit.coreutils")
    coreutils.math = math
    viewrange = types.ModuleType("sectionbox_viewrange")
    viewrange.build_view_range = viewrange.is_ceiling_plan = None
    viewrange.plane_elevations = None
    rules = types.ModuleType("sectionbox_viewrange_rules")
    rules.aligned_elevations = None
    stubs = {
        "pyrevit": pyrevit,
        "pyrevit.revit": revit,
        "pyrevit.compat": compat,
        "pyrevit.coreutils": coreutils,
        "sectionbox_viewrange": viewrange,
        "sectionbox_viewrange_rules": rules,
    }
    previous = dict((name, sys.modules.get(name)) for name in stubs)
    sys.modules.update(stubs)
    try:
        spec = importlib.util.spec_from_file_location(
            "sectionbox_utils_under_test", BUNDLE / "sectionbox_utils.py"
        )
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
    finally:
        for name, original in previous.items():
            if original is None:
                del sys.modules[name]
            else:
                sys.modules[name] = original
    module.get_crop_element = lambda doc, plan: types.SimpleNamespace(Id=1)
    module.apply_plan_viewrange_from_sectionbox = lambda doc, plan, box: None
    return module


def section_box(degrees):
    return Box(Transform(math.radians(degrees), (40, 20, 0)), (-6, -3, 0), (6, 3, 10))


class AlignCropTests(unittest.TestCase):
    def setUp(self):
        self.view = PlanView()
        self.utils = load_utils(self.view)

    def crop_corners(self):
        crop = self.view.crop
        return [
            crop.Transform.OfPoint(XYZ(x, y, 0))
            for x, y in (
                (crop.Min.X, crop.Min.Y),
                (crop.Max.X, crop.Min.Y),
                (crop.Max.X, crop.Max.Y),
                (crop.Min.X, crop.Max.Y),
            )
        ]

    def assert_crop_matches_footprint(self, box):
        expected = sorted(
            (round(point.X, 6), round(point.Y, 6))
            for point in self.utils.get_section_box_footprint(box)
        )
        actual = sorted(
            (round(point.X, 6), round(point.Y, 6)) for point in self.crop_corners()
        )
        self.assertEqual(actual, expected)

    @pytest.mark.regression
    def test_rotating_the_crop_element_leaves_a_resizable_crop(self):
        """Align with 3D View set a crop shape, which blocked the preview and buttons."""
        for degrees in (0, 30, 90, -135):
            with self.subTest(degrees=degrees):
                self.setUp()
                box = section_box(degrees)
                self.assertTrue(
                    self.utils.align_crop_by_transform(None, self.view, box)
                )
                self.assertFalse(self.view.shape_manager.ShapeSet)
                self.assert_crop_matches_footprint(box)
                self.assertEqual((self.view.crop.Min.Z, self.view.crop.Max.Z), (-1, 1))

    def test_rotating_the_crop_element_removes_an_earlier_crop_shape(self):
        self.view.shape_manager.ShapeSet = True
        box = section_box(30)
        self.assertTrue(self.utils.align_crop_by_transform(None, self.view, box))
        self.assertFalse(self.view.shape_manager.ShapeSet)
        self.assert_crop_matches_footprint(box)

    @pytest.mark.regression
    def test_a_box_square_to_the_view_gets_a_crop_box_instead_of_a_shape(self):
        """Align with 3D View set a crop shape, which blocked the preview and buttons."""
        for degrees in (0, 90, 180, -90):
            with self.subTest(degrees=degrees):
                self.setUp()
                self.view.shape_manager.ShapeSet = True
                box = section_box(degrees)
                self.assertTrue(self.utils.align_crop_by_shape(None, self.view, box))
                self.assertFalse(self.view.shape_manager.ShapeSet)
                self.assertEqual(self.view.crop.Transform.angle, 0.0)
                self.assert_crop_matches_footprint(box)

    def test_a_box_at_an_angle_to_the_view_still_gets_a_crop_shape(self):
        self.assertTrue(
            self.utils.align_crop_by_shape(None, self.view, section_box(30))
        )
        self.assertTrue(self.view.shape_manager.ShapeSet)
        self.assertEqual(self.view.crop.Transform.angle, 0.0)

    def test_quarter_turns_are_recognised_within_the_tolerance(self):
        for angle in (0.0, math.pi / 2, -math.pi, 3 * math.pi / 2, 1e-9):
            with self.subTest(angle=angle):
                self.assertTrue(self.utils.is_quarter_turn(angle))
        for angle in (math.radians(30), math.radians(89.9), 1e-3):
            with self.subTest(angle=angle):
                self.assertFalse(self.utils.is_quarter_turn(angle))
