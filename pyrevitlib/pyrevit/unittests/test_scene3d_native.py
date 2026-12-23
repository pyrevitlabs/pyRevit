# -*- coding: utf-8 -*-
"""Revit-hosted tests for the compiled mesh builder of the pyRevitTools 3D previews.

``lib/scene3d/pyRevitTools.Scene3d.dll`` must load in the attached engine and
turn real Revit meshes into the packed Float32 and Uint32 buffers the preview
pages decode. The oracle is the Revit mesh itself, read vertex by vertex, so
the tests do not depend on the builder's own arithmetic.

Run from Revit via DevTools Debug > Unit Tests > Run All Tests. No project is
needed; the solid is created in memory.
"""

TEST_LEVEL = "Integration"
TEST_ENVIRONMENT = "Revit"

import base64
import os
import struct
import sys
import unittest

from System.Collections.Generic import List

from pyrevit import DB

LIB = os.path.join(
    os.path.dirname(os.path.abspath(__file__)),
    "..",
    "..",
    "..",
    "extensions",
    "pyRevitTools.extension",
    "lib",
)
if LIB not in sys.path:
    sys.path.append(LIB)

from scene3d import native

FLOAT_TOLERANCE = 1e-4


def _unpack(text, code):
    data = base64.b64decode(text)
    return list(struct.unpack("<%d%s" % (len(data) // 4, code), data))


def _box_mesh_faces(size=(4.0, 3.0, 2.0)):
    corners = [
        DB.XYZ(0, 0, 0),
        DB.XYZ(size[0], 0, 0),
        DB.XYZ(size[0], size[1], 0),
        DB.XYZ(0, size[1], 0),
    ]
    loop = DB.CurveLoop()
    for index in range(4):
        loop.Append(DB.Line.CreateBound(corners[index], corners[(index + 1) % 4]))
    loops = List[DB.CurveLoop]()
    loops.Add(loop)
    solid = DB.GeometryCreationUtilities.CreateExtrusionGeometry(
        loops, DB.XYZ.BasisZ, size[2]
    )
    return [face.Triangulate() for face in solid.Faces]


def _expected_points(meshes, origin, transform):
    points = []
    for mesh in meshes:
        for index in range(mesh.Vertices.Count):
            point = mesh.Vertices[index]
            if transform is not None:
                point = transform.OfPoint(point)
            points.extend([point.X - origin.X, point.Y - origin.Y, point.Z - origin.Z])
    return points


def _expected_indices(meshes):
    indices = []
    base = 0
    for mesh in meshes:
        for index in range(mesh.NumTriangles):
            triangle = mesh.get_Triangle(index)
            indices.extend(
                [
                    base + triangle.get_Index(0),
                    base + triangle.get_Index(1),
                    base + triangle.get_Index(2),
                ]
            )
        base += mesh.Vertices.Count
    return indices


class NativeMeshBuilderTests(unittest.TestCase):
    """The committed DLL against Revit's own tessellation."""

    ORIGIN = DB.XYZ(1.5, -2.0, 0.25)

    def setUp(self):
        """Tessellate a box solid into one Revit mesh per face."""
        self.meshes = _box_mesh_faces()

    def _build(self, transform=None, budget=10000):
        builder = native.NativeMeshBuilder(self.ORIGIN, budget, transform)
        for mesh in self.meshes:
            self.assertTrue(builder.AddMesh(mesh))
        return builder

    def _assert_close(self, actual, expected):
        self.assertEqual(len(actual), len(expected))
        for got, want in zip(actual, expected):
            self.assertAlmostEqual(got, want, delta=FLOAT_TOLERANCE)

    def test_loaded_api_version_is_the_expected_one(self):
        """The loaded assembly speaks the contract the Python side expects."""
        self.assertEqual(
            native.NativeMeshBuilder.ApiVersion, native.EXPECTED_API_VERSION
        )

    def test_positions_are_mesh_vertices_relative_to_the_origin(self):
        """Packed positions equal the Revit vertices minus the scene origin."""
        builder = self._build()
        self._assert_close(
            _unpack(builder.PackPositions(), "f"),
            _expected_points(self.meshes, self.ORIGIN, None),
        )

    def test_indices_offset_each_mesh_by_the_vertices_before_it(self):
        """Packed indices equal the Revit triangles, shifted per mesh."""
        builder = self._build()
        self.assertEqual(
            _unpack(builder.PackIndices(), "I"), _expected_indices(self.meshes)
        )

    def test_transform_is_applied_before_the_origin_is_subtracted(self):
        """Linked-model geometry is moved by its transform, then made relative."""
        transform = DB.Transform.CreateRotationAtPoint(
            DB.XYZ.BasisZ, 0.7, DB.XYZ(1, 1, 0)
        ).Multiply(DB.Transform.CreateTranslation(DB.XYZ(10, -4, 3)))
        builder = self._build(transform)
        self._assert_close(
            _unpack(builder.PackPositions(), "f"),
            _expected_points(self.meshes, self.ORIGIN, transform),
        )

    def test_counts_follow_the_added_geometry(self):
        """Vertex, point and triangle flags track what was added."""
        builder = self._build()
        vertices = sum(mesh.Vertices.Count for mesh in self.meshes)
        self.assertEqual(builder.VertexCount, vertices)
        self.assertEqual(builder.PointCount, vertices)
        self.assertTrue(builder.HasTriangles)
        self.assertFalse(builder.HasEdges)

    def test_polyline_adds_one_segment_per_consecutive_pair(self):
        """Edges are stored as segment endpoints, two points per segment."""
        points = List[DB.XYZ]()
        for point in (DB.XYZ(0, 0, 0), DB.XYZ(1, 0, 0), DB.XYZ(1, 1, 0)):
            points.Add(point)
        builder = native.NativeMeshBuilder(self.ORIGIN, 100, None)
        self.assertTrue(builder.AddPolyline(points))
        self.assertTrue(builder.HasEdges)
        self.assertFalse(builder.HasTriangles)
        self.assertEqual(builder.PointCount, 4)
        self.assertEqual(len(_unpack(builder.PackEdges(), "f")), 12)

    def test_budget_refuses_a_mesh_without_adding_anything(self):
        """A mesh that does not fit is refused whole and leaves no partial data."""
        builder = native.NativeMeshBuilder(self.ORIGIN, 3, None)
        self.assertFalse(builder.AddMesh(self.meshes[0]))
        self.assertEqual(builder.PointCount, 0)
        self.assertFalse(builder.HasTriangles)
        self.assertEqual(_unpack(builder.PackPositions(), "f"), [])

    def test_empty_builder_packs_to_empty_buffers(self):
        """Nothing added packs to empty arrays rather than failing."""
        builder = native.NativeMeshBuilder(self.ORIGIN, 10, None)
        self.assertEqual(_unpack(builder.PackIndices(), "I"), [])
        self.assertEqual(_unpack(builder.PackEdges(), "f"), [])


if __name__ == "__main__":
    unittest.main()
