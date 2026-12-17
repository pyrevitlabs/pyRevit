# -*- coding: utf-8 -*-
"""Stable dockable pane ids of the pyRevitTools panes.

Kept free of pyrevit.forms so smartbutton selfinit scripts can read the ids
without importing the panes: the pane modules pull in forms and the heavy
revit helpers.
"""

from System import Guid

from pyrevit import UI

CUSTOM_PROPERTIES_PANEL_ID = "d3a7f2c1-8e45-4b9a-a312-0f6b7c8d9e10"
MATCH_HISTORY_CLIPBOARD_PANEL_ID = "0f3a0866-0123-4178-9f2c-121961bd292c"


def is_pane_shown(uiapp, panel_id):
    """Return whether the dockable pane with this id is registered and shown.

    Args:
        uiapp (UI.UIApplication): the host application.
        panel_id (str): the pane UUID.
    """
    pane_id = UI.DockablePaneId(Guid.Parse(panel_id))
    return (
        UI.DockablePane.PaneIsRegistered(pane_id)
        and uiapp.GetDockablePane(pane_id).IsShown()
    )
