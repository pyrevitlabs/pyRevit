# -*- coding: utf-8 -*-
"""Move every viewport off the picked viewport types so Purge Unused can delete them.

Viewport types that duplicated themselves during a project can stay in use by
viewports that are not visible on any sheet, so Purge Unused never offers them.
"""

from pyrevit import forms, script
from pyrevit import revit, DB
from pyrevit.compat import get_elementid_value_func
from pyrevit.coreutils import applocales

get_elementid_value = get_elementid_value_func()

logger = script.get_logger()

RESOURCES = script.get_bundle_file("resources.xaml")


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


class ViewPortType:
    def __init__(self, rvt_element_type):
        self._rvt_type = rvt_element_type

    def __str__(self):
        return revit.query.get_name(self._rvt_type)

    def __repr__(self):
        return "<{} Name:{} Id:{}>".format(
            self.__class__.__name__,
            revit.query.get_name(self._rvt_type),
            get_elementid_value(self._rvt_type.Id),
        )

    def __lt__(self, other):
        return str(self) < str(other)

    @property
    def name(self):
        return str(self)

    def get_rvt_obj(self):
        return self._rvt_type

    def find_linked_elements(self):
        with revit.DryTransaction(
            "Search for linked elements", clear_after_rollback=True
        ):
            linked_element_ids = revit.doc.Delete(self._rvt_type.Id)

        return linked_element_ids


def get_viewport_types():
    """Return every viewport type of the document.

    Viewport types are plain ElementTypes without a category, and their family
    name is localized ("Viewport", "Ansichtsfenster"), so the family name is
    taken from the document's default viewport type instead of a literal.
    """
    default_type = revit.doc.GetElement(
        revit.doc.GetDefaultElementTypeId(DB.ElementTypeGroup.ViewportType)
    )
    if not default_type:
        return []
    return [
        ViewPortType(x)
        for x in revit.query.get_types_by_class(DB.ElementType, doc=revit.doc)
        if x.FamilyName == default_type.FamilyName
    ]


def change_type(viewport, purge_type_ids, replacement_type_id):
    """Move one viewport to the replacement type; return True when it changed."""
    if get_elementid_value(viewport.GetTypeId()) not in purge_type_ids:
        return False
    logger.debug("Changing viewport type for viewport with id: %s", viewport.Id)
    viewport.ChangeTypeId(replacement_type_id)
    return True


def change_visible_viewports(purge_type_ids, replacement_type_id):
    """Change the viewports of the picked types.

    Returns:
        (int | None): the number of changed viewports, or None when Revit
            rolled the changes back
    """
    changed = 0
    viewports = revit.query.get_elements_by_class(DB.Viewport, doc=revit.doc)
    with revit.Transaction(_t("transaction_visible")) as transaction:
        for viewport in viewports:
            try:
                if change_type(viewport, purge_type_ids, replacement_type_id):
                    changed += 1
            except Exception as change_err:
                logger.debug(
                    "Can not change type for viewport with id: %s | %s",
                    viewport.Id,
                    change_err,
                )
    return changed if transaction.committed else None


def change_hidden_viewports(linked_elements, purge_type_ids, replacement_type_id):
    """Change the viewports the dry-run delete found that are on no sheet.

    Returns:
        (tuple[int | None, list[str]]): the number of changed viewports, or
            None when Revit rolled the changes back, and the names of the
            viewport types where a viewport could not be changed
    """
    changed = 0
    types_with_errors = []
    with revit.Transaction(_t("transaction_hidden")) as transaction:
        for vp_type, linked_ids in linked_elements:
            has_error = False
            for linked_elid in linked_ids:
                linked_el = revit.doc.GetElement(linked_elid)
                if not isinstance(linked_el, DB.Viewport):
                    continue
                try:
                    if change_type(linked_el, purge_type_ids, replacement_type_id):
                        changed += 1
                except Exception as change_err:
                    has_error = True
                    logger.debug(
                        "Can not change type for hidden viewport with id: %s | %s",
                        linked_el.Id,
                        change_err,
                    )
            if has_error:
                types_with_errors.append(vp_type.name)
    if not transaction.committed:
        return None, types_with_errors
    return changed, types_with_errors


def main():
    viewport_types = sorted(get_viewport_types())
    logger.debug("Viewport types: %s", viewport_types)
    if len(viewport_types) < 2:
        forms.alert(_t("too_few_types"), exitscript=True)

    purge_vp_types = forms.SelectFromList.show(
        viewport_types, title=_t("select_purge_title"), multiselect=True
    )
    if not purge_vp_types:
        script.exit()
    for purged_vp_type in purge_vp_types:
        logger.debug("Viewport type to be purged: %r", purged_vp_type)

    replacement_types = [x for x in viewport_types if x not in purge_vp_types]
    if not replacement_types:
        forms.alert(_t("no_replacement_left"), exitscript=True)
    dest_vp_type = forms.SelectFromList.show(
        replacement_types, title=_t("select_replacement_title"), multiselect=False
    )
    if not dest_vp_type:
        script.exit()
    dest_vp_typeid = dest_vp_type.get_rvt_obj().Id

    linked_elements = []
    for purge_vp_type in purge_vp_types:
        linked_ids = purge_vp_type.find_linked_elements()
        logger.debug(
            "%s elements are linked to viewport type %r.",
            len(linked_ids),
            purge_vp_type,
        )
        linked_elements.append((purge_vp_type, linked_ids))

    purge_type_ids = {get_elementid_value(x.get_rvt_obj().Id) for x in purge_vp_types}
    with revit.TransactionGroup(_t("transaction_group")):
        visible_count = change_visible_viewports(purge_type_ids, dest_vp_typeid)
        hidden_count, types_with_errors = change_hidden_viewports(
            linked_elements, purge_type_ids, dest_vp_typeid
        )

    notes = [_t("purge_hint")]
    if types_with_errors:
        notes.append(_t("types_with_errors").format(", ".join(types_with_errors)))
    rolled_back = visible_count is None or hidden_count is None
    message = _t("conversion_rolled_back" if rolled_back else "conversion_done")
    forms.alert(
        message.format((visible_count or 0) + (hidden_count or 0)),
        sub_msg="\n\n".join(notes),
    )


if __name__ == "__main__":
    main()
