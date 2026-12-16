#! python3
"""Open the DevTools CPython dockable pane when startup registered it."""

from pyrevit import forms, script

from cpython_dockable_panel import CPythonDockablePanel
from cpython_panel_switch import CONFIG_SECTION, OPTION

if forms.is_registered_dockable_panel(CPythonDockablePanel):
    forms.open_dockable_panel(CPythonDockablePanel)
else:
    script.get_logger().warning(
        "Skipped: the CPython dockable pane is not registered. It is off by "
        "default because it slows startup. Set {} = true in the [{}] section "
        "of the pyRevit config and restart Revit.".format(OPTION, CONFIG_SECTION)
    )
