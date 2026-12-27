# -*- coding: utf-8 -*-
"""Delete the extra line styles the faulty Site Designer add-in created."""

from pyrevit import forms, script
from pyrevit import revit
from pyrevit.coreutils import applocales, escape_for_output

logger = script.get_logger()
output = script.get_output()

RESOURCES = script.get_bundle_file("resources.xaml")
SITE_DESIGNER_PREFIX = "SW"


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


def find_site_designer_styles():
    styles = [
        line_style
        for line_style in revit.query.get_line_categories(doc=revit.doc)
        if line_style.Name.startswith(SITE_DESIGNER_PREFIX)
    ]
    return sorted(styles, key=lambda line_style: line_style.Name)


def delete_style(line_style):
    try:
        revit.doc.Delete(line_style.Id)
    except Exception as error:
        logger.debug("Could not delete line style %s: %s", line_style.Id, error)
        return _t("result_failed").format(escape_for_output(str(error)))
    return _t("result_deleted")


def main():
    line_styles = find_site_designer_styles()
    if not line_styles:
        forms.alert(_t("none_found"), exitscript=True)

    rows = []
    with revit.Transaction(_t("transaction")) as transaction:
        for line_style in line_styles:
            name = escape_for_output(line_style.Name)
            rows.append([name, delete_style(line_style)])
    if not transaction.committed:
        forms.alert(_t("rolled_back"), exitscript=True)

    output.print_table(
        rows,
        title=_t("report_title"),
        columns=[_t("column_line_style"), _t("column_result")],
    )


if __name__ == "__main__":
    main()
