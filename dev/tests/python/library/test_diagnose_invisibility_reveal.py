"""Regression for PB-326: the reveal overlay is not drowned by filled boxes."""

import ast
import importlib.util
from collections import namedtuple
from pathlib import Path
import unittest
from types import SimpleNamespace
from unittest import mock

import pytest


TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

SCRIPT = (
    Path(__file__).resolve().parents[4]
    / "extensions/pyRevitTools.extension/pyRevit.tab"
    / "Analysis.panel/Tools.stack/Inspect.pulldown/Diagnose Invisibility.pushbutton"
    / "invisibility_reveal.py"
)

NEEDED = (
    "_NEVER_DRAWN_CATEGORY_NAMES",
    "_never_drawn_category_ids",
    "_is_candidate",
    "_is_analytical",
    "_box_meshes",
    "_triangle_count",
    "mesh_hits",
)

MODEL = "Model"
ANALYTICAL = "AnalyticalModel"
SOLIDS = 3
TRIANGLES_PER_MESH = 12

Hit = namedtuple("Hit", ("id", "code", "size", "box"))


class _ElementId(str):
    InvalidElementId = "invalid"


class _Point(object):
    def __sub__(self, other):
        return SimpleNamespace(GetLength=lambda: 1.0)


class _Mesh(object):
    def __init__(self, edges, triangles):
        self.edges = edges
        self.triangles = triangles

    @classmethod
    def from_boundingbox(cls, box, color, edge_color=None):
        return cls(["box edge"], ["box face"] * TRIANGLES_PER_MESH)


def _element(category_type=MODEL, solids=True):
    return SimpleNamespace(
        Category=SimpleNamespace(CategoryType=category_type), solids=solids
    )


def _load(max_solid_elements=150, max_triangles=80000):
    tree = ast.parse(SCRIPT.read_text(encoding="utf-8"))
    tree.body = [
        node
        for node in tree.body
        if getattr(node, "name", None) in NEEDED
        or any(
            getattr(target, "id", None) in NEEDED
            for target in getattr(node, "targets", ())
        )
    ]

    def solid_meshes(element, color, detail_level, edge_color=None):
        if not element.solids:
            return []
        return [_Mesh(["solid edge"], ["face"] * TRIANGLES_PER_MESH)] * SOLIDS

    namespace = {
        "DB": SimpleNamespace(
            CategoryType=SimpleNamespace(
                AnalyticalModel=ANALYTICAL, Internal="Internal"
            ),
            ViewDetailLevel=SimpleNamespace(Coarse="Coarse"),
        ),
        "dc3dserver": SimpleNamespace(Mesh=_Mesh),
        "solid_meshes": solid_meshes,
        "id_value": str,
        "NOT_IN_3D_CATEGORIES": (),
        "_element_id": lambda value: value,
        "_overlay_color": lambda code, transparency=None: code,
        "_OPAQUE": 0,
        "_MAX_SOLID_ELEMENTS": max_solid_elements,
        "_MAX_TRIANGLES": max_triangles,
    }
    exec(compile(tree, str(SCRIPT), "exec"), namespace)
    return namespace


def _dc3dserver_stubs():
    path = Path(__file__).with_name("test_dc3dserver_colors.py")
    spec = importlib.util.spec_from_file_location("dc3dserver_stubs", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def _view_server_class(dc3dserver, display_styles):
    tree = ast.parse(SCRIPT.read_text(encoding="utf-8"))
    tree.body = [
        node for node in tree.body if getattr(node, "name", None) == "_ViewServer"
    ]
    namespace = {
        "DB": SimpleNamespace(DisplayStyle=display_styles),
        "dc3d": dc3dserver.dc3d,
        "dc3dserver": dc3dserver,
    }
    exec(compile(tree, str(SCRIPT), "exec"), namespace)
    return namespace["_ViewServer"]


def _candidate(category_name):
    namespace = _load()
    namespace["DB"].BuiltInCategory = SimpleNamespace(
        **{name: name for name in namespace["_NEVER_DRAWN_CATEGORY_NAMES"]}
    )
    namespace["DB"].ElementId = _ElementId
    namespace["DB"].ViewType = SimpleNamespace(ThreeD="ThreeD")
    view = SimpleNamespace(ViewType="FloorPlan", Id="view")
    element = SimpleNamespace(
        Category=SimpleNamespace(Id=category_name, CategoryType=MODEL),
        OwnerViewId=_ElementId.InvalidElementId,
        get_BoundingBox=lambda _: SimpleNamespace(Min=_Point(), Max=_Point()),
    )
    never_drawn = namespace["_never_drawn_category_ids"](view)
    return namespace["_is_candidate"](element, view, never_drawn)


def _mesh(elements, **limits):
    doc = SimpleNamespace(GetElement=elements.get)
    hits = [
        Hit(value, "category_hidden", len(elements) - value, "box")
        for value in sorted(elements)
    ]
    return _load(**limits)["mesh_hits"](doc, hits)


def _faces(meshes):
    return sum(len(mesh.triangles) for mesh in meshes)


@pytest.mark.regression
class RevealMeshTests(unittest.TestCase):
    def test_solid_model_element_is_filled(self):
        meshes = _mesh({1: _element()})

        self.assertEqual(_faces(meshes[1]), SOLIDS * TRIANGLES_PER_MESH)

    def test_element_without_solids_is_an_outlined_box(self):
        meshes = _mesh({1: _element(solids=False)})

        self.assertEqual(_faces(meshes[1]), 0)
        self.assertEqual([mesh.edges for mesh in meshes[1]], [["box edge"]])

    def test_analytical_element_keeps_its_edges_only(self):
        meshes = _mesh({1: _element(ANALYTICAL)})

        self.assertEqual(_faces(meshes[1]), 0)
        self.assertEqual([mesh.edges for mesh in meshes[1]], [["solid edge"]] * SOLIDS)

    def test_analytical_element_past_the_solid_budget_is_outlined(self):
        meshes = _mesh({1: _element(ANALYTICAL)}, max_solid_elements=0)

        self.assertEqual(_faces(meshes[1]), 0)

    def test_model_element_past_the_solid_budget_is_a_filled_box(self):
        meshes = _mesh({1: _element()}, max_solid_elements=0)

        self.assertEqual(_faces(meshes[1]), TRIANGLES_PER_MESH)

    def test_model_element_past_the_triangle_cap_is_a_filled_box(self):
        meshes = _mesh({1: _element()}, max_triangles=TRIANGLES_PER_MESH)

        self.assertEqual(_faces(meshes[1]), TRIANGLES_PER_MESH)

    def test_cameras_are_not_candidates(self):
        self.assertIsNone(_candidate("OST_Cameras"))
        self.assertIsNotNone(_candidate("OST_Walls"))


@pytest.mark.regression
class RevealViewServerTests(unittest.TestCase):
    def test_shaded_views_draw_the_edges_once(self):
        stubs = _dc3dserver_stubs()
        dc3dserver = stubs.load_dc3dserver()
        server_class = _view_server_class(dc3dserver, stubs.STYLES)
        color = stubs.ColorWithTransparency(*stubs.RED + (0,))
        outline = dc3dserver.Mesh([dc3dserver.Edge("a", "b", color)], [])

        for style in (stubs.STYLES.Shading, stubs.STYLES.ShadingWithEdges):
            server = server_class.__new__(server_class)
            server.meshes = [outline]
            with mock.patch.object(
                dc3dserver.dc3d.DrawContext, "FlushBuffer"
            ) as flush_buffer:
                server.RenderScene(None, style)

            self.assertEqual(1, flush_buffer.call_count, style)


if __name__ == "__main__":
    unittest.main()
