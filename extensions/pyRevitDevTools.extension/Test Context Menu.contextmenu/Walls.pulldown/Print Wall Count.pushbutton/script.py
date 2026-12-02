"""Test context menu - reference for an item that its context hides."""

from pyrevit import revit

print("Selected walls: {}".format(len(revit.get_selection())))
