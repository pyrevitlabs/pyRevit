# -*- coding: utf-8 -*-
# pylint: disable=C0103,E0401
from pyrevit import forms, script
from pyrevit import EXEC_PARAMS, HOST_APP
from pyrevit import framework
from pyrevit import revit, DB
from pyrevit.compat import get_elementid_value_func
from pyrevit.coreutils import applocales, escape_for_output

output = script.get_output()

RESOURCES = script.get_bundle_file("resources.xaml")
get_elementid_value = get_elementid_value_func()
TAG_VIEW_TYPES = [
    DB.ViewType.FloorPlan,
    DB.ViewType.CeilingPlan,
    DB.ViewType.EngineeringPlan,
    DB.ViewType.AreaPlan,
    DB.ViewType.Elevation,
    DB.ViewType.Section,
    DB.ViewType.Detail,
    DB.ViewType.ThreeD,
    DB.ViewType.DraftingView,
    DB.ViewType.DrawingSheet,
]


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


def can_hold_tags(view):
    return not view.IsTemplate and view.ViewType in TAG_VIEW_TYPES


def pick_views():
    if not EXEC_PARAMS.config_mode:
        return [revit.active_view]
    views = forms.select_views(
        title=_t("picker_title"),
        button_name=_t("picker_button"),
        filterfunc=can_hold_tags,
        use_selection=True,
    )
    if not views:
        script.exit()
    return views


def family_has_label(family):
    """Tell whether a tag family holds a label, not just symbols and static text.

    Important:
        Revit returns the already open document of a family being edited, so
        only a document this function opened may be closed.
    """
    if not family.IsEditable:
        return True
    open_documents = list(HOST_APP.app.Documents)
    family_doc = revit.doc.EditFamily(family)
    try:
        texts = revit.query.get_elements_by_class(DB.TextElement, doc=family_doc)
        return any(not isinstance(text, DB.TextNote) for text in texts)
    finally:
        if not any(family_doc.Equals(document) for document in open_documents):
            family_doc.Close(False)


def has_label(tag, labelled_families):
    family = revit.doc.GetElement(tag.GetTypeId()).Family
    family_id = get_elementid_value(family.Id)
    if family_id not in labelled_families:
        labelled_families[family_id] = family_has_label(family)
    return labelled_families[family_id]


def collect_empty_tag_ids(views):
    """Return (view, tag ids) for each view holding tags with an empty label.

    Important:
        Tags must come from a collector scoped to the view. Material tags read
        through a document-wide collector report an empty TagText even when they
        show the material's text, and would be taken for empty.
    """
    empty_tag_ids = []
    labelled_families = {}
    for view in views:
        view_tags = revit.query.get_elements_by_class(
            element_class=DB.IndependentTag, doc=revit.doc, view_id=view.Id
        )
        tag_ids = [
            tag.Id
            for tag in view_tags
            if not tag.TagText and has_label(tag, labelled_families)
        ]
        if tag_ids:
            empty_tag_ids.append((view, tag_ids))
    return empty_tag_ids


def main():
    empty_tag_ids = collect_empty_tag_ids(pick_views())
    if not empty_tag_ids:
        forms.alert(_t("no_empty_tags"), exitscript=True)

    with revit.Transaction(_t("transaction")) as transaction:
        revit.doc.Delete(
            framework.to_clr_list(
                DB.ElementId,
                [tag_id for _, tag_ids in empty_tag_ids for tag_id in tag_ids],
            )
        )
    if not transaction.committed:
        forms.alert(_t("rolled_back"), exitscript=True)

    output.print_table(
        [
            [escape_for_output(view.Name), output.linkify(view.Id), len(tag_ids)]
            for view, tag_ids in empty_tag_ids
        ],
        title=_t("table_title"),
        columns=[_t("column_view"), _t("column_id"), _t("column_removed")],
    )


if __name__ == "__main__":
    main()
