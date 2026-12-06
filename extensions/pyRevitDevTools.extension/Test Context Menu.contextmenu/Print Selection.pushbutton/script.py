"""Test context menu - reference for an item that is always shown."""

from pyrevit import revit, script

output = script.get_output()

view = revit.active_view
selection = revit.get_selection()

print("Active view: {}".format(view.Name if view else "none"))
print("Selected elements: {}".format(len(selection)))
for element in selection:
    print("{} {}".format(output.linkify(element.Id), type(element).__name__))
