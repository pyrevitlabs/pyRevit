# -*- coding: utf-8 -*-
"""Build ``pyRevitTools.Scene3d.dll`` and copy it next to ``meshing.py``.

Run after any change under ``native/``::

    python extensions/pyRevitTools.extension/lib/scene3d/native/build.py

The build embeds ``source_hash()`` in the DLL so that a host-free test can
tell whether the committed DLL was built from the committed sources.
"""

import hashlib
import io
import os
import shutil
import subprocess
import sys
import tempfile

NATIVE_DIR = os.path.dirname(os.path.abspath(__file__))
LIB_DIR = os.path.dirname(NATIVE_DIR)
PROJECT = os.path.join(NATIVE_DIR, "pyRevitTools.Scene3d.csproj")
DLL_NAME = "pyRevitTools.Scene3d.dll"
SOURCE_SUFFIXES = (".cs", ".csproj")


def source_files():
    """Return the build inputs under ``native/``, sorted, without build output."""
    found = []
    for folder, subfolders, files in os.walk(NATIVE_DIR):
        subfolders[:] = [name for name in subfolders if name not in ("bin", "obj")]
        for name in files:
            if name.endswith(SOURCE_SUFFIXES):
                found.append(os.path.join(folder, name))
    return sorted(found)


def source_hash():
    """Return the SHA-256 of the build inputs, independent of line endings."""
    digest = hashlib.sha256()
    for path in source_files():
        relative = os.path.relpath(path, NATIVE_DIR).replace(os.sep, "/")
        with io.open(path, "rb") as source:
            content = source.read().replace(b"\r\n", b"\n")
        digest.update(relative.encode("utf-8") + b"\0" + content + b"\0")
    return digest.hexdigest()


def build():
    """Compile the project and copy the DLL to ``lib/scene3d``."""
    artifacts = tempfile.mkdtemp(prefix="pyrevit-scene3d-")
    try:
        subprocess.check_call(
            [
                "dotnet",
                "build",
                PROJECT,
                "-c",
                "Release",
                "--artifacts-path",
                artifacts,
                "-p:SourceSha256=" + source_hash(),
            ]
        )
        built = [
            os.path.join(folder, DLL_NAME)
            for folder, _, files in os.walk(os.path.join(artifacts, "bin"))
            if DLL_NAME in files
        ]
        if len(built) != 1:
            raise RuntimeError(
                "Expected one built {}, found {}".format(DLL_NAME, built)
            )
        shutil.copyfile(built[0], os.path.join(LIB_DIR, DLL_NAME))
    finally:
        shutil.rmtree(artifacts, ignore_errors=True)


if __name__ == "__main__":
    build()
    sys.stdout.write("Built {} from sources {}\n".format(DLL_NAME, source_hash()))
