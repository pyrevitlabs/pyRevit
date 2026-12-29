# scene3d native

`pyRevitTools.Scene3d.dll` holds the per-vertex work of the 3D previews: the mesh builder that copies Revit triangles into Float32 and Uint32 buffers and packs them as base64. Python does the same work an order of magnitude slower, because every vertex is an interop call and every coordinate a Python object.

## Where the code lives

The source, the project and the built DLL sit here in `lib/scene3d`, next to the Python that uses them, and the DLL is committed. This is deliberate:

1. pyRevitTools doubles as a sample for other extensions. An extension that ships a compiled helper next to its Python is shown as one self-contained folder.
2. pyRevitTools may move to its own repository. A library that reaches into `dev/` and the product build would be harder to carve out.

Move it under `dev/` and into the product build only if the builder is promoted to `pyrevitlib`; until then it stays here.

## Rules

- The DLL targets `netstandard2.0` and references the Revit 2021 API, so one binary loads in every supported Revit year on .NET Framework and .NET.
- Use only Revit API members that exist, with the same signature, from 2021 to the newest supported year.
- Load it with `pyrevit.framework.add_reference_to_file`, as `scene3d/native.py` does; it works on IronPython and CPython.
- Rebuild after every change under `native/`: `python extensions/pyRevitTools.extension/lib/scene3d/native/build.py`, then commit the DLL. The build needs the .NET SDK and NuGet access once. A host-free test fails when the committed DLL does not match the sources.
- Bump `ApiVersion` in `MeshBuilder.cs` and `EXPECTED_API_VERSION` in `native.py` together when the Python-visible contract changes.
- A loaded DLL stays locked until Revit exits, so a clone update with Revit open cannot replace it.
- The DLL is not signed by the product build, which signs only `bin/`.
