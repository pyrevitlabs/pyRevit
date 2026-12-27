"""Provide access to DotNet Framework.

Examples:
    ```python
    from pyrevit.framework import Assembly, Windows
    ```
"""

# pylint: disable=W0703,C0302,C0103,W0614,E0401,W0611,C0413,ungrouped-imports
import os.path as op
import sys
from pyrevit.compat import IRONPY, NETCORE, PY2
from pyrevit._perf import mark as _perfmark

_perfmark("pyrevit.framework:entry")

import clr
import System

# netcore init
if NETCORE:
    clr.AddReference("System.Runtime")
    clr.AddReference("System.Text.RegularExpressions")
    clr.AddReference("System.Diagnostics.Process")
    clr.AddReference("System.IO.FileSystem.DriveInfo")
    clr.AddReference("System.Net.NameResolution")
    clr.AddReference("System.Net.Primitives")
    clr.AddReference("System.Net.WebClient")
    clr.AddReference("System.Net.Requests")
    clr.AddReference("System.Net.WebProxy")
    clr.AddReference("System.Runtime.Serialization.Formatters")
    clr.AddReference("System.Reflection.Emit")
    clr.AddReference("System.ComponentModel")
    clr.AddReference("System.ObjectModel")
    clr.AddReference("System.Diagnostics.FileVersionInfo")

clr.AddReference("System.Core")
clr.AddReference("System.Management")
clr.AddReference("System.Windows.Forms")
clr.AddReference("System.Drawing")
clr.AddReference("PresentationCore")
clr.AddReference("PresentationFramework")
clr.AddReference("System.Xml.Linq")
clr.AddReference("WindowsBase")
_perfmark("pyrevit.framework:after clr.AddReference (System+WPF)")

from System import AppDomain, Version
from System import Type
from System import Uri, UriKind, Guid
from System import EventHandler
from System import Array, IntPtr, Enum, Byte
from System import Convert
from System.Text import Encoding
from System.Text.RegularExpressions import Regex
from System.Collections import ObjectModel
from System.Collections.ObjectModel import ObservableCollection
from System.Collections import IEnumerator, IEnumerable
from System.Collections.Generic import List, Dictionary
from System.Collections.Generic import IList, IDictionary
from System.Collections.Generic import KeyValuePair
from System import DateTime, DateTimeOffset

from System import Diagnostics
from System.Diagnostics import Process
from System.Diagnostics import Stopwatch

from System import Reflection
from System.Reflection import Assembly, AssemblyName
from System.Reflection import TypeAttributes, MethodAttributes
from System.Reflection import CallingConventions
from System.Reflection import BindingFlags
from System.Reflection.Emit import AssemblyBuilderAccess
from System.Reflection.Emit import CustomAttributeBuilder, OpCodes

from System import IO
from System.IO import IOException, DriveInfo, Path, StringReader, File

from System import Net
from System.Net import WebClient, WebRequest, WebProxy

from System import ComponentModel
from System import Drawing
from System import Windows
from System.Windows import Forms
from System.Windows.Forms import Clipboard
from System.Windows import Controls
from System.Windows import Documents
from System.Windows import Media
from System.Windows import Threading
from System.Windows import Interop
from System.Windows import Input
from System.Windows import Data
from System.Windows import ResourceDictionary
from System.Windows.Media import Imaging, SolidColorBrush, Color
from System import Math
from System.Management import ManagementObjectSearcher
from System.Runtime.Serialization import FormatterServices
from System.Linq import Enumerable

_perfmark("pyrevit.framework:after `from System.* import` block")

import pyrevit.engine as eng


def to_clr_list(item_type, iterable):
    """Build a ``List[item_type]`` from any Python iterable, on either engine.

    ``List[T](some_python_list)`` is the obvious spelling and it only works on
    IronPython. Under pythonnet the single-argument constructor cannot convert a
    Python list to ``IEnumerable<T]``, so overload resolution falls through to
    ``List(int capacity)`` and raises::

        TypeError: No method matches given arguments for List`1..ctor: (<class 'list'>)

    which surfaces from the Revit API call that consumed the list rather than
    from here, so the traceback points at the caller and hides the cause. Filling
    the list through ``Add`` needs no conversion and behaves the same on both
    engines.

    Args:
        item_type (type): The CLR element type, e.g. ``DB.FilterRule``.
        iterable (iterable): Values to add, in order.

    Returns:
        System.Collections.Generic.List[item_type]
    """
    clr_list = List[item_type]()
    for item in iterable:
        clr_list.Add(item)
    return clr_list


ASSEMBLY_FILE_TYPE = "dll"
ASSEMBLY_FILE_EXT = ".dll"


def _resolve_assembly_file(asm_file):
    # assembly names can contain dots (IxMilia.Dxf), so detect the
    # extension by suffix, not by splitext
    if not op.isfile(asm_file) and not asm_file.lower().endswith(ASSEMBLY_FILE_EXT):
        asm_file += ASSEMBLY_FILE_EXT
    return asm_file


def _find_loaded_assembly(asm_path):
    from System.Runtime.Loader import AssemblyLoadContext

    full_path = op.normpath(asm_path)
    for assembly in AppDomain.CurrentDomain.GetAssemblies():
        if (
            not assembly.IsDynamic
            and System.String.Equals(
                assembly.Location, full_path, System.StringComparison.OrdinalIgnoreCase
            )
            and AssemblyLoadContext.GetLoadContext(assembly)
            == AssemblyLoadContext.Default
        ):
            return assembly
    return None


def _add_ipy_file_reference(asm_file):
    """Reference an assembly file on IronPython, keeping one copy of it loaded.

    ``clr.AddReferenceToFileAndPath`` ends in ``Assembly.LoadFile``, which on
    .NET 8 and later loads a second copy of a file the pyRevit loader already
    loaded, so there a file loaded in the default load context is referenced
    as it is. Copies in other load contexts, such as the isolated Roslyn one,
    are never reused. .NET Framework hands back the loaded copy by itself.

    Note: appends the file's folder to ``sys.path`` without deduplicating it.
    """
    loaded = None
    if NETCORE:
        loaded = _find_loaded_assembly(_resolve_assembly_file(asm_file))
    if loaded is None:
        clr.AddReferenceToFileAndPath(asm_file)
    else:
        clr.AddReference(loaded)
        sys.path.append(op.dirname(loaded.Location))


ipy_assmname = "{prefix}IronPython".format(prefix=eng.EnginePrefix)
ipy_dllpath = op.join(eng.EnginePath, ipy_assmname + ASSEMBLY_FILE_EXT)
if IRONPY:
    _add_ipy_file_reference(ipy_dllpath)
else:
    clr.AddReference(ipy_assmname)

import IronPython

# WPF
if IRONPY:
    wpf_assmname = "{prefix}IronPython.Wpf".format(prefix=eng.EnginePrefix)
    wpf_dllpath = op.join(eng.EnginePath, wpf_assmname + ASSEMBLY_FILE_EXT)
    _add_ipy_file_reference(wpf_dllpath)
    import wpf
else:
    from pyrevit import _cpython_wpf as wpf


# SQLite
sqlite3 = None
sqlite3_assmname = "{prefix}IronPython.SQLite".format(prefix=eng.EnginePrefix)
sqlite3_dllpath = op.join(eng.EnginePath, sqlite3_assmname + ASSEMBLY_FILE_EXT)
if IRONPY:
    _add_ipy_file_reference(sqlite3_dllpath)
else:
    clr.AddReference(sqlite3_dllpath)
import sqlite3


CPDialogs = None
try:
    clr.AddReference("Microsoft.WindowsAPICodePack")
    clr.AddReference("Microsoft.WindowsAPICodePack.Shell")
    import Microsoft.WindowsAPICodePack.Dialogs as CPDialogs  # pylint: disable=ungrouped-imports
except Exception:
    pass


# try loading some utility modules shipped with revit
NSJson = None
try:
    clr.AddReference("pyRevitLabs.Json")
    import pyRevitLabs.Json as NSJson
except Exception:
    pass

clr.AddReference("pyRevitLabs.Emojis")
import pyRevitLabs.Emojis as Emojis

_perfmark("pyrevit.framework:after IronPython+WPF+SQLite+CPDialogs+Emojis refs")


# do not import anything from pyrevit before this
from pyrevit import BIN_DIR, dedupe_sys_path

dedupe_sys_path()


def get_type(fw_object):
    """Return CLR type of an object."""
    return clr.GetClrType(fw_object)


def get_dll_file(assembly_name):
    """Return path to given assembly name."""
    addin_file = op.join(BIN_DIR, assembly_name + ".dll")
    if op.exists(addin_file):
        return addin_file


def add_reference_to_file(asm_file):
    """Make a .NET assembly file available for import on any engine.

    Engine-portable replacement for IronPython's
    ``clr.AddReferenceToFileAndPath``, which does not exist under
    CPython/pythonnet. Accepts a path with or without the ``.dll``
    extension. On IronPython a file that is already loaded is not loaded a
    second time.

    Args:
        asm_file (str): path to the assembly file

    Returns:
        (Assembly | None): the loaded assembly; None under IronPython

    Note: IronPython's ``clr.AddReferenceToFileAndPath`` appends the
    assembly's own folder to ``sys.path`` on every call, so referencing
    several assemblies from the same folder would otherwise list that
    folder once per assembly. #3687.
    """
    if IRONPY:
        _add_ipy_file_reference(asm_file)
        dedupe_sys_path()
        return None
    return Assembly.LoadFrom(_resolve_assembly_file(asm_file))


def get_current_thread_id():
    """Return manageed thread id of current thread."""
    return System.Threading.Thread.CurrentThread.ManagedThreadId
