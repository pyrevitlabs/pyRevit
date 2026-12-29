# -*- coding: utf-8 -*-
"""Load the compiled mesh builder, ``pyRevitTools.Scene3d.dll``.

The DLL is committed next to this module and built from ``native/`` by
``native/build.py``; see ``native/README.md`` for why it lives here.

Important:
    Importing this module needs a Revit host: the assembly is compiled against
    the Revit API. Host-free tests replace ``scene3d.native`` in ``sys.modules``
    with a fake before importing ``scene3d.meshing``.
"""

import os

from pyrevit.framework import add_reference_to_file

EXPECTED_API_VERSION = 1
DLL_PATH = os.path.join(
    os.path.dirname(os.path.abspath(__file__)), "pyRevitTools.Scene3d.dll"
)

add_reference_to_file(DLL_PATH)

from PyRevitTools.Scene3d import MeshBuilder as NativeMeshBuilder  # noqa: E402

if NativeMeshBuilder.ApiVersion != EXPECTED_API_VERSION:
    raise ImportError(
        "{} has API version {}, this library expects {}. Rebuild it with"
        " lib/scene3d/native/build.py.".format(
            DLL_PATH, NativeMeshBuilder.ApiVersion, EXPECTED_API_VERSION
        )
    )
