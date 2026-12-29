# -*- coding: utf-8 -*-
"""Open the interactive pyRevit Python shell.

How the shell opens (modal window, modeless window, dockable pane, or the same
windows with a built-in code editor) is configurable: Shift+Click this button to
choose the mode.
"""

import sys

from pyrevit import script, forms, framework, HOST_APP
from pyrevit.coreutils import get_exception_message
from System import AppDomain, InvalidOperationException
from System.IO import File, Path
from System.Collections.Generic import List

# Must stay in sync with the dockable pane registered in pyRevitCore.extension/startup.py.
DOCKABLE_PANEL_ID = "8e2a1f4b-3c57-4d9a-b6e8-7f1a2c3d4e5b"

shell_mode = script.get_config().get_option("mode", "Modeless")
mlogger = script.get_logger()


def _load_shell():
    # Loading beside pyRevitLoader preserves the active engine fork.
    engine_dir = None
    for asm in AppDomain.CurrentDomain.GetAssemblies():
        if asm.GetName().Name == "pyRevitLoader":
            engine_dir = Path.GetDirectoryName(asm.Location)
            break
    if engine_dir is None:
        forms.alert(
            "Python Shell could not find the loaded pyRevit engine.",
            title="Python Shell",
            exitscript=True,
        )

    shell_path = Path.Combine(engine_dir, "pyRevitLabs.PyRevit.Shell.dll")
    if not File.Exists(shell_path):
        forms.alert(
            "Python Shell is not installed for the active engine:\n\n"
            + shell_path
            + "\n\nRebuild or reinstall pyRevit to deploy the shell.",
            title="Python Shell",
            exitscript=True,
        )

    try:
        framework.clr.AddReference(framework.Assembly.LoadFrom(shell_path))
    except Exception as load_error:
        mlogger.exception("Failed to load Python Shell assembly")
        forms.alert(
            "Python Shell could not load:\n\n"
            + shell_path
            + "\n\n"
            + get_exception_message(load_error),
            title="Python Shell",
            exitscript=True,
        )
    from PyRevitLabs.PyRevit.Shell import Shell

    # Preserve the launching engine's module search paths.
    search_paths = List[str]()
    for path in sys.path:
        search_paths.Add(path)
    return Shell, search_paths


if HOST_APP.uiapp is None:
    forms.alert("Python Shell requires a Revit UI session.", exitscript=True)

if shell_mode in ("Docked", "Docked Editor"):
    if HOST_APP.uidoc is None:
        forms.alert(
            "Docked Python Shell requires an open Revit project.\n\n"
            "To use Python Shell without a project, Shift+Click this button "
            "and select Modeless or Modeless Editor.",
            title="Python Shell",
            exitscript=True,
        )
    try:
        shell, paths = _load_shell()
        shell.RegisterDockablePane(HOST_APP.uiapp, paths, shell_mode == "Docked Editor")
        forms.open_dockable_panel(DOCKABLE_PANEL_ID)
    except InvalidOperationException as mode_error:
        forms.alert(str(mode_error.Message), title="Python Shell", exitscript=True)
    except Exception:
        mlogger.exception("Failed to open dockable Python Shell pane")
        forms.alert(
            "The docked Python Shell pane is not registered for this session.\n\n"
            "Reload pyRevit, or Shift+Click this button and select Modeless "
            "or Modeless Editor.",
            title="Python Shell",
            exitscript=True,
        )
else:
    shell, paths = _load_shell()
    if shell_mode == "Modal":
        shell.Modal(__revit__, paths)
    elif shell_mode == "Modal Editor":
        shell.ModalEditor(__revit__, paths)
    elif shell_mode == "Modeless Editor":
        shell.ModelessEditor(__revit__, paths)
    else:
        shell.Modeless(__revit__, paths)
