"""Regression tests for the bounding box of the DirectContext3D server wrapper.

The bug is described in pull request #4607; it has no issue. Revit throws inside ``getBoundingBox`` when a registered server returns ``None``,
so a server with nothing to draw has to return an empty outline.
"""

import importlib.util
import sys
import types
import unittest
import uuid
from pathlib import Path

import pytest

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

MODULE = (
    Path(__file__).resolve().parents[4]
    / "pyrevitlib"
    / "pyrevit"
    / "revit"
    / "dc3dserver.py"
)


class XYZ:
    def __init__(self, x, y, z):
        self.coordinates = (x, y, z)


class Outline:
    def __init__(self, minimum, maximum):
        self.minimum = minimum.coordinates
        self.maximum = maximum.coordinates

    def AddPoint(self, point):
        self.minimum = tuple(map(min, self.minimum, point.coordinates))
        self.maximum = tuple(map(max, self.maximum, point.coordinates))

    @property
    def IsEmpty(self):
        return any(low > high for low, high in zip(self.minimum, self.maximum))


def stub_module(name, **members):
    module = types.ModuleType(name)
    module.__dict__.update(members)
    return module


def load_dc3dserver(monkeypatch):
    view_types = types.SimpleNamespace(
        ThreeD=1,
        Elevation=2,
        Section=3,
        FloorPlan=4,
        CeilingPlan=5,
        EngineeringPlan=6,
    )
    stubs = {
        "pyrevit": stub_module(
            "pyrevit",
            DB=types.SimpleNamespace(XYZ=XYZ, Outline=Outline, ViewType=view_types),
        ),
        "pyrevit.api": stub_module(
            "pyrevit.api",
            ExternalService=types.SimpleNamespace(),
            DirectContext3D=types.SimpleNamespace(IDirectContext3DServer=object),
        ),
        "pyrevit.coreutils": stub_module(
            "pyrevit.coreutils", Guid=types.SimpleNamespace(NewGuid=uuid.uuid4)
        ),
        "pyrevit.interop": stub_module("pyrevit.interop", stl=None),
    }
    for name, stub in stubs.items():
        monkeypatch.setitem(sys.modules, name, stub)
    spec = importlib.util.spec_from_file_location("stubbed_dc3dserver", MODULE)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


@pytest.mark.regression
class BoundingBoxTests(unittest.TestCase):
    def setUp(self):
        monkeypatch = pytest.MonkeyPatch()
        self.addCleanup(monkeypatch.undo)
        self.dc3dserver = load_dc3dserver(monkeypatch)
        self.server = self.dc3dserver.Server(register=False)

    def assert_empty_outline(self):
        outline = self.server.GetBoundingBox(None)
        self.assertIsNotNone(outline)
        self.assertTrue(outline.IsEmpty)

    def test_server_without_meshes_returns_empty_outline(self):
        self.assert_empty_outline()

    def test_cleared_meshes_return_empty_outline(self):
        for meshes in ([], None, [self.dc3dserver.Mesh([], [])]):
            self.server.meshes = meshes
            self.assert_empty_outline()

    def test_unreadable_mesh_returns_empty_outline(self):
        self.server.meshes = [object()]
        self.assert_empty_outline()

    def test_meshes_are_enclosed(self):
        self.server.meshes = [
            self.dc3dserver.Mesh(
                [self.dc3dserver.Edge(XYZ(0, 0, 0), XYZ(1, 2, 3), None)], []
            ),
            self.dc3dserver.Mesh(
                [self.dc3dserver.Edge(XYZ(-4, 1, 1), XYZ(1, 9, 1), None)], []
            ),
        ]

        outline = self.server.GetBoundingBox(None)

        self.assertEqual((-4, 0, 0), outline.minimum)
        self.assertEqual((1, 9, 3), outline.maximum)
