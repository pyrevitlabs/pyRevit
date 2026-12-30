"""Host-free tests for the colors of ``pyrevit.revit.dc3dserver`` buffers.

Loads the module with the Revit modules stubbed. Backlog PB-324, from a live Revit
2026 run on 2026-12-26: in the Snowdon Towers Architectural sample Revit drew
per-vertex colors with red and blue swapped, so the Diagnose Invisibility
overlay contradicted its legend, while colors set on the effect instance were
drawn as given. The stubs offer no colored vertex format, so a buffer that
relies on one is not built.
"""

import importlib.util
import pathlib
import sys
import types
import unittest
from unittest import mock

import pytest

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

ROOT = pathlib.Path(__file__).resolve().parents[4]
MODULE = ROOT / "pyrevitlib" / "pyrevit" / "revit" / "dc3dserver.py"

STYLES = types.SimpleNamespace(
    Shading="Shading",
    ShadingWithEdges="ShadingWithEdges",
    FlatColors="FlatColors",
    HLR="HLR",
    Wireframe="Wireframe",
    Rendering="Rendering",
)

RED = (229, 57, 53)
ORANGE = (255, 152, 0)


class ColorWithTransparency:
    def __init__(self, red, green, blue, transparency):
        self.values = (red, green, blue, transparency)

    def GetRed(self):
        return self.values[0]

    def GetGreen(self):
        return self.values[1]

    def GetBlue(self):
        return self.values[2]

    def GetTransparency(self):
        return self.values[3]


class EffectInstance:
    def __init__(self, format_bits):
        self.format_bits = format_bits
        self.colors = {}
        self.transparency = None

    def SetColor(self, color):
        self.colors["color"] = color

    def SetAmbientColor(self, color):
        self.colors["ambient"] = color

    def SetDiffuseColor(self, color):
        self.colors["diffuse"] = color

    def SetTransparency(self, transparency):
        self.transparency = transparency


class Stream(list):
    AddVertex = list.append
    AddTriangle = list.append
    AddLine = list.append


class GpuBuffer:
    def __init__(self, size):
        self.stream = Stream()

    def Map(self, size):
        pass

    def Unmap(self):
        pass

    def GetVertexStreamPosition(self):
        return self.stream

    def GetVertexStreamPositionNormal(self):
        return self.stream

    def GetIndexStreamTriangle(self):
        return self.stream

    def GetIndexStreamLine(self):
        return self.stream


def primitive(size_in):
    return type(
        "Primitive",
        (),
        {
            "__init__": lambda self, *values: setattr(self, "values", values),
            size_in: staticmethod(lambda: 1),
        },
    )


def load_dc3dserver():
    direct_context = types.SimpleNamespace(
        VertexFormatBits=types.SimpleNamespace(
            Position="Position", PositionNormal="PositionNormal"
        ),
        VertexFormat=lambda format_bits: format_bits,
        EffectInstance=EffectInstance,
        VertexBuffer=GpuBuffer,
        IndexBuffer=GpuBuffer,
        VertexPosition=primitive("GetSizeInFloats"),
        VertexPositionNormal=primitive("GetSizeInFloats"),
        IndexTriangle=primitive("GetSizeInShortInts"),
        IndexLine=primitive("GetSizeInShortInts"),
        PrimitiveType=types.SimpleNamespace(
            TriangleList="TriangleList", LineList="LineList"
        ),
        DrawContext=types.SimpleNamespace(
            IsTransparentPass=lambda: False, FlushBuffer=lambda *args: None
        ),
        IDirectContext3DServer=object,
    )
    db = types.SimpleNamespace(
        DisplayStyle=STYLES, Color=lambda red, green, blue: (red, green, blue)
    )
    stubs = {
        "pyrevit": types.ModuleType("pyrevit"),
        "pyrevit.api": types.ModuleType("pyrevit.api"),
        "pyrevit.coreutils": types.ModuleType("pyrevit.coreutils"),
        "pyrevit.interop": types.ModuleType("pyrevit.interop"),
    }
    stubs["pyrevit"].DB = db
    stubs["pyrevit.api"].DirectContext3D = direct_context
    stubs["pyrevit.api"].ExternalService = None
    stubs["pyrevit.coreutils"].Guid = None
    stubs["pyrevit.interop"].stl = None
    saved = {name: sys.modules.get(name) for name in stubs}
    sys.modules.update(stubs)
    try:
        spec = importlib.util.spec_from_file_location("stubbed_dc3dserver", MODULE)
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
        return module
    finally:
        for name, previous in saved.items():
            if previous is None:
                sys.modules.pop(name, None)
            else:
                sys.modules[name] = previous


@pytest.mark.regression
class BufferColorTests(unittest.TestCase):
    def setUp(self):
        self.dc3d = load_dc3dserver()

    def mesh(self, *colors):
        triangles = [
            self.dc3d.Triangle("a", "b", "c", "normal", ColorWithTransparency(*color))
            for color in colors
        ]
        edges = [
            self.dc3d.Edge("a", "b", ColorWithTransparency(*color)) for color in colors
        ]
        return self.dc3d.Mesh(edges, triangles)

    def faces(self, style, mesh, transparent=False):
        return self.dc3d.Buffer.build_triangle_buffers(style, [mesh], transparent)

    def test_shaded_faces_are_lit_and_colored_by_the_effect_instance(self):
        for style in (STYLES.Shading, STYLES.ShadingWithEdges):
            buffer = self.faces(style, self.mesh(RED + (0,)))[0]

            self.assertEqual("PositionNormal", buffer.vertex_format)
            self.assertEqual(
                {"ambient": RED, "diffuse": RED}, buffer.effect_instance.colors
            )

    def test_unshaded_faces_are_colored_by_the_effect_instance(self):
        buffer = self.faces(STYLES.FlatColors, self.mesh(RED + (0,)))[0]

        self.assertEqual("Position", buffer.vertex_format)
        self.assertEqual({"color": RED}, buffer.effect_instance.colors)

    def test_each_color_gets_its_own_buffer(self):
        mesh = self.mesh(RED + (0,), ORANGE + (0,), RED + (0,))

        buffers = self.faces(STYLES.FlatColors, mesh)

        self.assertEqual(
            [(RED, 2), (ORANGE, 1)],
            [
                (item.effect_instance.colors["color"], item.primitive_count)
                for item in buffers
            ],
        )

    def test_translucent_faces_are_built_apart_and_keep_their_transparency(self):
        mesh = self.mesh(RED + (0,), ORANGE + (120,))

        buffers = self.faces(STYLES.FlatColors, mesh, transparent=True)

        self.assertEqual(1, len(buffers))
        self.assertEqual({"color": ORANGE}, buffers[0].effect_instance.colors)
        self.assertAlmostEqual(120 / 255.0, buffers[0].effect_instance.transparency)

    def test_hidden_line_faces_are_white(self):
        buffer = self.faces(STYLES.HLR, self.mesh(RED + (0,)))[0]

        self.assertEqual({"color": (255, 255, 255)}, buffer.effect_instance.colors)

    def test_edges_are_colored_by_the_effect_instance(self):
        mesh = self.mesh(RED + (0,), ORANGE + (0,))

        buffers = self.dc3d.Buffer.build_edge_buffers(STYLES.HLR, [mesh])

        self.assertEqual(
            [("Position", {"color": RED}), ("Position", {"color": ORANGE})],
            [(item.vertex_format, item.effect_instance.colors) for item in buffers],
        )

    def test_a_build_that_failed_entirely_is_retried_on_the_next_render(self):
        server = self.dc3d.Server.__new__(self.dc3d.Server)
        server.meshes = [self.mesh(RED + (0,))]
        with mock.patch.object(
            self.dc3d.dc3d, "VertexBuffer", side_effect=RuntimeError
        ):
            server.RenderScene(None, STYLES.FlatColors)

        server.RenderScene(None, STYLES.FlatColors)

        self.assertEqual(1, len(server._opaque_buffers))


if __name__ == "__main__":
    unittest.main()
