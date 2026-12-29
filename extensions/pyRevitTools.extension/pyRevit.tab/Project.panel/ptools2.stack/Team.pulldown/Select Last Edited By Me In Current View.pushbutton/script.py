from pyrevit import forms
from pyrevit import revit

from teamhistory import (
    find_visible_elements,
    get_text,
    is_last_changed_by_current_user,
)

if not revit.doc.IsWorkshared:
    forms.alert(get_text("not_workshared"), exitscript=True)

edited_ids = find_visible_elements(
    revit.doc, revit.active_view, is_last_changed_by_current_user
)
if not edited_ids:
    forms.alert(get_text("none_last_edited_in_view"), exitscript=True)

revit.get_selection().set_to(edited_ids)
