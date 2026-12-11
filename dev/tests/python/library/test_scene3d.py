"""Host-free tests for the shared scene3d meshing and packing helpers.

Loads ``lib/scene3d/meshing.py`` with a stubbed ``pyrevit`` module and a Python
reference of the compiled ``PyRevitTools.Scene3d.MeshBuilder``, so no Revit is
involved, and checks the packed scene JSON round trip, the point budget, the
link transform and non-ASCII text. The reference states the contract the DLL
must meet; ``pyrevit/unittests/test_scene3d_native.py`` holds the DLL to it in
Revit.
"""

import base64
import importlib.util
import json
import pathlib
import struct
import sys
import types
import unittest

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

MESHING = (
    pathlib.Path(__file__).resolve().parents[4]
    / "extensions"
    / "pyRevitTools.extension"
    / "lib"
    / "scene3d"
    / "meshing.py"
)


class Point:
    def __init__(self, x, y, z):
        self.X, self.Y, self.Z = x, y, z


class Shift:
    def OfPoint(self, point):
        return Point(point.X + 100, point.Y, point.Z)


class ReferenceNativeBuilder:
    """Python reference of ``PyRevitTools.Scene3d.MeshBuilder`` for point inputs."""

    ApiVersion = 1

    def __init__(self, origin, budget, transform):
        self.origin, self.budget, self.transform = origin, budget, transform
        self.positions, self.indices, self.edges = [], [], []

    @property
    def VertexCount(self):
        return len(self.positions) // 3

    @property
    def PointCount(self):
        return self.VertexCount + len(self.edges) // 3

    @property
    def HasTriangles(self):
        return bool(self.indices)

    @property
    def HasEdges(self):
        return bool(self.edges)

    def _relative(self, point):
        if self.transform is not None:
            point = self.transform.OfPoint(point)
        return [
            point.X - self.origin.X,
            point.Y - self.origin.Y,
            point.Z - self.origin.Z,
        ]

    def AddVertex(self, point):
        if self.PointCount + 1 > self.budget:
            return False
        self.positions.extend(self._relative(point))
        return True

    def AddTriangle(self, a, b, c):
        self.indices.extend((a, b, c))

    def AddSegment(self, start, end):
        return self.AddPolyline([start, end])

    def AddPolyline(self, points):
        segments = max(len(points) - 1, 0)
        if self.PointCount + 2 * segments > self.budget:
            return False
        for start, end in zip(points, points[1:]):
            self.edges.extend(self._relative(start))
            self.edges.extend(self._relative(end))
        return True

    @staticmethod
    def _pack(fmt, values):
        return base64.b64encode(
            struct.pack("<{}{}".format(len(values), fmt), *values)
        ).decode("ascii")

    def PackPositions(self):
        return self._pack("f", self.positions)

    def PackIndices(self):
        return self._pack("I", self.indices)

    def PackEdges(self):
        return self._pack("f", self.edges)


def load_meshing():
    stub = types.ModuleType("pyrevit")
    stub.DB = types.SimpleNamespace(
        ViewDetailLevel=types.SimpleNamespace(Coarse=1, Medium=2),
        XYZ=Point,
    )
    native = types.ModuleType("scene3d.native")
    native.NativeMeshBuilder = ReferenceNativeBuilder
    stubs = {
        "pyrevit": stub,
        "scene3d": types.ModuleType("scene3d"),
        "scene3d.native": native,
    }
    previous = dict((name, sys.modules.get(name)) for name in stubs)
    sys.modules.update(stubs)
    try:
        spec = importlib.util.spec_from_file_location(
            "scene3d_meshing_under_test", MESHING
        )
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
    finally:
        for name, module_before in previous.items():
            if module_before is None:
                del sys.modules[name]
            else:
                sys.modules[name] = module_before
    return module


def unpack(text, fmt):
    raw = base64.b64decode(text)
    return list(struct.unpack("<{}{}".format(len(raw) // 4, fmt), raw))


class MeshingTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.meshing = load_meshing()

    def test_packed_arrays_round_trip_through_the_json(self):
        m = self.meshing
        scene = {
            "meshes": [
                {
                    "id": 7,
                    "positions": m.FloatArray([0.0, 1.5, -2.25, 3.0, 4.0, 5.0]),
                    "indices": m.IntArray([0, 1, 0]),
                }
            ],
            "origin": [1, 2, 3],
        }
        back = json.loads(m.scene_to_json(scene))
        mesh = back["meshes"][0]
        self.assertEqual(
            unpack(mesh["positions"], "f"), [0.0, 1.5, -2.25, 3.0, 4.0, 5.0]
        )
        self.assertEqual(unpack(mesh["indices"], "I"), [0, 1, 0])
        self.assertEqual(back["origin"], [1, 2, 3])

    def test_mixed_cyrillic_and_latin1_text_is_kept_as_is(self):
        m = self.meshing
        label = "Уровень «1» Äü"
        text = m.scene_to_json({"label": label, "values": m.FloatArray([1.0])})
        self.assertIn(label, text)
        self.assertEqual(json.loads(text)["label"], label)

    def test_builder_subtracts_the_origin_and_applies_the_transform(self):
        m = self.meshing
        builder = m.MeshBuilder(Point(10, 0, 0), 100, Shift())
        builder.add_polyline([Point(1, 2, 3), Point(4, 5, 6)])
        self.assertEqual(unpack(builder.edges_array().text, "f"), [91, 2, 3, 94, 5, 6])

    def test_budget_counts_edge_endpoints_and_raises(self):
        m = self.meshing
        builder = m.MeshBuilder(Point(0, 0, 0), 3)
        builder.add_polyline([Point(0, 0, 0), Point(1, 0, 0)])
        with self.assertRaises(m.BudgetExceeded):
            builder.add_polyline([Point(1, 0, 0), Point(2, 0, 0)])

    def test_packed_array_is_spliced_into_the_json_unchanged(self):
        m = self.meshing
        builder = m.MeshBuilder(Point(0, 0, 0), 100)
        builder.add_polyline([Point(1, 2, 3), Point(4, 5, 6)])
        text = m.scene_to_json({"edges": builder.edges_array(), "n": 1})
        self.assertEqual(unpack(json.loads(text)["edges"], "f"), [1, 2, 3, 4, 5, 6])

    def test_empty_builder_packs_to_empty_strings(self):
        m = self.meshing
        builder = m.MeshBuilder(Point(0, 0, 0), 100)
        self.assertEqual(
            (builder.positions_array().text, builder.indices_array().text), ("", "")
        )
        self.assertFalse(builder.has_triangles or builder.has_edges)

    def test_box_adds_eight_vertices_twelve_triangles_and_twelve_segments(self):
        m = self.meshing
        builder = m.MeshBuilder(Point(0, 0, 0), m.BOX_POINT_COUNT)
        builder.add_box(types.SimpleNamespace(Min=Point(0, 0, 0), Max=Point(1, 2, 3)))
        self.assertEqual(builder.vertex_count, 8)
        self.assertEqual(builder.point_count, m.BOX_POINT_COUNT)
        self.assertEqual(len(unpack(builder.indices_array().text, "I")), 36)
        self.assertEqual(len(unpack(builder.edges_array().text, "f")) // 3, 24)

    def test_box_over_budget_raises(self):
        m = self.meshing
        builder = m.MeshBuilder(Point(0, 0, 0), m.BOX_POINT_COUNT - 1)
        with self.assertRaises(m.BudgetExceeded):
            builder.add_box(
                types.SimpleNamespace(Min=Point(0, 0, 0), Max=Point(1, 1, 1))
            )
        self.assertEqual(builder.point_count, 0)
        self.assertFalse(builder.has_triangles or builder.has_edges)

    def test_box_corner_order_matches_the_edge_table(self):
        m = self.meshing
        corners = m.box_corners(Point(0, 0, 0), Point(1, 2, 3))
        self.assertEqual(len(corners), 8)
        self.assertEqual((corners[1].X, corners[2].Y, corners[4].Z), (1, 2, 3))
        for a, b in m.BOX_EDGES:
            differing = sum(
                (
                    corners[a].X != corners[b].X,
                    corners[a].Y != corners[b].Y,
                    corners[a].Z != corners[b].Z,
                )
            )
            self.assertEqual(differing, 1)

    def tessellate_exhausted(self, geometry_walk, box_when_empty):
        m = self.meshing
        m.element_geometry = lambda element, detail_level: []
        m.walk_geometry = geometry_walk
        bbox = types.SimpleNamespace(Min=Point(0, 0, 0), Max=Point(1, 1, 1))
        return m.tessellate_element(
            object(), bbox, Point(0, 0, 0), 0, box_when_empty=box_when_empty
        )

    def test_exhausted_budget_keeps_geometryless_elements_out_when_asked(self):
        builder, approx = self.tessellate_exhausted(
            lambda geometry, builder, edges=True: None, box_when_empty=False
        )
        self.assertEqual((builder.has_triangles, approx), (False, False))

    def test_exhausted_budget_boxes_elements_that_have_geometry(self):
        def one_segment(geometry, builder, edges=True):
            builder.add_polyline([Point(0, 0, 0), Point(1, 0, 0)])

        builder, approx = self.tessellate_exhausted(one_segment, box_when_empty=False)
        self.assertTrue(approx)
        self.assertEqual(len(unpack(builder.indices_array().text, "I")), 36)

    def test_exhausted_budget_boxes_geometryless_elements_by_default(self):
        builder, approx = self.tessellate_exhausted(
            lambda geometry, builder, edges=True: None, box_when_empty=True
        )
        self.assertTrue(approx)
        self.assertEqual(len(unpack(builder.indices_array().text, "I")), 36)

    def tessellate_over_budget(self, coarse_retry):
        m = self.meshing
        detail_levels = []
        original = m.element_geometry, m.walk_geometry

        def geometry(element, detail_level):
            detail_levels.append(detail_level)
            return []

        def walk(geometry_, builder, edges=True, level_of_detail=None):
            count = 40 if level_of_detail is None else self.coarse_points
            builder.add_polyline([Point(i, 0, 0) for i in range(count)])

        m.element_geometry, m.walk_geometry = geometry, walk
        try:
            bbox = types.SimpleNamespace(Min=Point(0, 0, 0), Max=Point(1, 1, 1))
            result = m.tessellate_element(
                object(), bbox, Point(0, 0, 0), 60, coarse_retry=coarse_retry
            )
        finally:
            m.element_geometry, m.walk_geometry = original
        return result, detail_levels

    def test_coarse_retry_keeps_the_shape_of_an_element_over_budget(self):
        self.coarse_points = 10
        (builder, approx), detail_levels = self.tessellate_over_budget(True)
        self.assertFalse(approx)
        self.assertEqual(len(unpack(builder.edges_array().text, "f")) // 3, 18)
        self.assertEqual(detail_levels, [2, 1])

    def test_coarse_retry_falls_back_to_the_box_when_still_over_budget(self):
        self.coarse_points = 40
        (builder, approx), detail_levels = self.tessellate_over_budget(True)
        self.assertTrue(approx)
        self.assertEqual(len(unpack(builder.indices_array().text, "I")), 36)
        self.assertEqual(detail_levels, [2, 1])

    def tessellate_curves_only_at_coarse(self, edges):
        m = self.meshing
        original = m.element_geometry, m.walk_geometry

        def walk(geometry_, builder, edges_=True, level_of_detail=None):
            if level_of_detail is None:
                builder.add_polyline([Point(i, 0, 0) for i in range(40)])
            else:
                builder.add_polyline([Point(0, 0, 0), Point(1, 0, 0)])

        m.element_geometry, m.walk_geometry = (lambda element, detail: []), walk
        try:
            bbox = types.SimpleNamespace(Min=Point(0, 0, 0), Max=Point(1, 1, 1))
            return m.tessellate_element(
                object(), bbox, Point(0, 0, 0), 60, edges=edges, coarse_retry=True
            )
        finally:
            m.element_geometry, m.walk_geometry = original

    def test_coarse_retry_without_triangles_keeps_the_box_when_edges_are_not_wanted(
        self,
    ):
        builder, approx = self.tessellate_curves_only_at_coarse(edges=False)
        self.assertTrue(approx)
        self.assertEqual(len(unpack(builder.indices_array().text, "I")), 36)

    def test_coarse_retry_with_only_segments_is_kept_when_edges_are_wanted(self):
        builder, approx = self.tessellate_curves_only_at_coarse(edges=True)
        self.assertFalse(approx)
        self.assertEqual(len(unpack(builder.edges_array().text, "f")) // 3, 2)

    def test_without_coarse_retry_an_element_over_budget_becomes_a_box(self):
        self.coarse_points = 10
        (builder, approx), detail_levels = self.tessellate_over_budget(False)
        self.assertTrue(approx)
        self.assertEqual(len(unpack(builder.indices_array().text, "I")), 36)
        self.assertEqual(detail_levels, [2])


if __name__ == "__main__":
    unittest.main()
