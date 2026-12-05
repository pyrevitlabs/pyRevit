"""Worksharing history lookups and strings shared by the Team pulldown buttons."""

import os.path as op

from pyrevit import DB
from pyrevit.coreutils import applocales

_STRINGS_XAML = op.join(op.dirname(op.abspath(__file__)), "teamstrings.xaml")


def get_text(key):
    """Return the text of ``key`` from the Team strings, in the active locale."""
    return applocales.get_locale_string_from_xaml(_STRINGS_XAML, key)


def is_current_user(doc, user_name):
    """Tell whether a user name from the worksharing history is the Revit user.

    Note:
        Compares with the raw ``Application.Username``, case-insensitively.
        ``HOST_APP.username`` drops an e-mail domain and dots, so it does not
        match the names Revit stores in the worksharing history.
    """
    return bool(user_name) and user_name.lower() == doc.Application.Username.lower()


def is_owned_by_current_user(doc, element_id):
    """Tell whether the Revit user currently owns (borrows) the element."""
    tooltip = DB.WorksharingUtils.GetWorksharingTooltipInfo(doc, element_id)
    return is_current_user(doc, tooltip.Owner)


def is_last_changed_by_current_user(doc, element_id):
    """Tell whether the Revit user is the last one who changed the element."""
    tooltip = DB.WorksharingUtils.GetWorksharingTooltipInfo(doc, element_id)
    return is_current_user(doc, tooltip.LastChangedBy)


def get_shown_view_ids(doc, view):
    """Return the id of ``view`` and, for a sheet, the ids of the views placed on it.

    Schedules on a sheet are not included, because they are not viewports.
    """
    view_ids = [view.Id]
    if isinstance(view, DB.ViewSheet):
        view_ids.extend(
            doc.GetElement(viewport_id).ViewId for viewport_id in view.GetAllViewports()
        )
    return view_ids


def find_visible_elements(doc, view, predicate):
    """Return the ids of the elements visible in a view that pass ``predicate``.

    For a sheet, the elements of the views placed on it are searched as well.
    Each id is returned once, in the order found.

    Args:
        doc (DB.Document): workshared document
        view (DB.View): graphical view or sheet to search
        predicate (Callable[[DB.Document, DB.ElementId], bool]): test per element,
            such as ``is_owned_by_current_user``
    """
    found_ids = []
    seen = set()
    for view_id in get_shown_view_ids(doc, view):
        element_ids = (
            DB.FilteredElementCollector(doc, view_id)
            .WhereElementIsNotElementType()
            .ToElementIds()
        )
        for element_id in element_ids:
            if element_id in seen:
                continue
            seen.add(element_id)
            if predicate(doc, element_id):
                found_ids.append(element_id)
    return found_ids
