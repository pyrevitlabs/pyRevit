"""Host-free checks that the committed mesh builder DLL matches its sources.

``lib/scene3d/pyRevitTools.Scene3d.dll`` is committed, so CI cannot rebuild it.
``native/build.py`` embeds a hash of the sources in the DLL; a source change
without a rebuild fails here.
"""

import importlib.util
import pathlib
import re
import unittest

TEST_ENVIRONMENT = "HostFree"
TEST_LEVEL = "Unit"

SCENE3D = (
    pathlib.Path(__file__).resolve().parents[4]
    / "extensions"
    / "pyRevitTools.extension"
    / "lib"
    / "scene3d"
)
DLL = SCENE3D / "pyRevitTools.Scene3d.dll"
REBUILD = "python extensions/pyRevitTools.extension/lib/scene3d/native/build.py"


def load_build_script():
    spec = importlib.util.spec_from_file_location(
        "scene3d_native_build", SCENE3D / "native" / "build.py"
    )
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


class CommittedDllTests(unittest.TestCase):
    def test_dll_was_built_from_the_committed_sources(self):
        build = load_build_script()
        expected = build.source_hash().encode("ascii")
        self.assertIn(
            expected,
            DLL.read_bytes(),
            "native/ changed without rebuilding the DLL; run: " + REBUILD,
        )

    def test_hash_ignores_line_endings(self):
        build = load_build_script()
        first = build.source_hash()
        self.assertRegex(first, r"^[0-9a-f]{64}$")
        self.assertEqual(first, build.source_hash())

    def test_python_loader_expects_the_api_version_of_the_sources(self):
        source = (SCENE3D / "native" / "MeshBuilder.cs").read_text(encoding="utf-8")
        loader = (SCENE3D / "native.py").read_text(encoding="utf-8")
        in_source = re.search(r"ApiVersion = (\d+);", source).group(1)
        in_loader = re.search(r"EXPECTED_API_VERSION = (\d+)", loader).group(1)
        self.assertEqual(in_source, in_loader)


if __name__ == "__main__":
    unittest.main()
