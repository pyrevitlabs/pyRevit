# -*- coding: utf-8 -*-
"""Delete the picked view filters that no view, sheet or view template uses."""

from pyrevit import forms, script
from pyrevit import revit, DB
from pyrevit.compat import get_elementid_value_func
from pyrevit.coreutils import applocales, escape_for_output

get_elementid_value = get_elementid_value_func()

logger = script.get_logger()
output = script.get_output()

RESOURCES = script.get_bundle_file("resources.xaml")


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


class ViewFilterToPurge(forms.TemplateListItem):
    @property
    def name(self):
        return self.item.Name


def get_used_filter_ids():
    views = revit.query.get_all_views(doc=revit.doc, include_nongraphical=True)
    used_ids = set()
    for view in views:
        if view.AreGraphicsOverridesAllowed():
            used_ids.update(get_elementid_value(x) for x in view.GetFilters())
    return used_ids


def delete_filter(view_filter):
    logger.debug("Purging Filter: %s\t%s", view_filter.Id, view_filter.Name)
    try:
        revit.doc.Delete(view_filter.Id)
    except Exception as error:
        logger.debug("Could not delete filter %s: %s", view_filter.Id, error)
        return _t("result_failed").format(escape_for_output(str(error)))
    return _t("result_deleted")


def main():
    all_filters = (
        DB.FilteredElementCollector(revit.doc)
        .OfClass(DB.ParameterFilterElement)
        .ToElements()
    )
    if not all_filters:
        forms.alert(_t("no_filters"), exitscript=True)

    used_ids = get_used_filter_ids()
    unused_filters = [
        x for x in all_filters if get_elementid_value(x.Id) not in used_ids
    ]
    if not unused_filters:
        forms.alert(_t("all_in_use"), exitscript=True)

    picked = forms.SelectFromList.show(
        sorted(
            (ViewFilterToPurge(x) for x in unused_filters),
            key=lambda option: option.name,
        ),
        title=_t("select_title"),
        width=500,
        button_name=_t("select_button"),
        multiselect=True,
    )
    if not picked:
        script.exit()

    rows = []
    with revit.Transaction(_t("transaction")) as transaction:
        for view_filter in picked:
            name = escape_for_output(view_filter.Name)
            rows.append([name, delete_filter(view_filter)])
    if not transaction.committed:
        forms.alert(_t("rolled_back"), exitscript=True)

    output.print_table(
        rows,
        title=_t("report_title"),
        columns=[_t("column_filter"), _t("column_result")],
    )


if __name__ == "__main__":
    main()
