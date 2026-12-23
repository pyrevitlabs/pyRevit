# -*- coding: utf-8 -*-
from pyrevit import forms, script
from pyrevit import revit, DB
from pyrevit.compat import get_elementid_value_func
from pyrevit.coreutils import applocales, escape_for_output

logger = script.get_logger()
output = script.get_output()

RESOURCES = script.get_bundle_file("resources.xaml")

get_elementid_value = get_elementid_value_func()


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


def collect_empty_markers():
    return [
        marker
        for marker in revit.query.get_elements_by_class(DB.ElevationMarker)
        if marker.CurrentViewCount == 0
    ]


def wipe(marker):
    marker_id = marker.Id
    row = [
        str(get_elementid_value(marker_id)),
        escape_for_output(
            revit.query.get_name(revit.doc.GetElement(marker.GetTypeId()))
        ),
    ]
    try:
        revit.doc.Delete(marker_id)
        return row + [_t("result_deleted")]
    except Exception:
        logger.exception("Error removing marker {}".format(row[0]))
        return [output.linkify(marker_id), row[1], _t("result_failed")]


def main():
    markers = collect_empty_markers()
    if not markers:
        forms.alert(_t("no_markers"), exitscript=True)

    with revit.Transaction(_t("transaction")) as transaction:
        rows = [wipe(marker) for marker in markers]
    if not transaction.committed:
        forms.alert(_t("rolled_back"), exitscript=True)

    output.print_table(
        rows,
        title=_t("table_title"),
        columns=[_t("column_id"), _t("column_type"), _t("column_result")],
    )


if __name__ == "__main__":
    main()
