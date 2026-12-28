# -*- coding: utf-8 -*-
"""Show the tabs Minify UI hid before Revit closes.

Revit saves which tabs are visible when it closes. A tab saved as hidden stays
hidden after Minify UI is turned off, and with every Revit tab hidden the next
start can crash.
"""

from pyrevit.runtime import types

types.RibbonTabVisibilityUtils.StopHidingTabs()
