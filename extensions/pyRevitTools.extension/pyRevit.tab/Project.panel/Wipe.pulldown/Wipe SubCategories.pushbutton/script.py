# -*- coding: utf-8 -*-
"""Delete the picked subcategories, line styles included, from the open document."""

# pylint: disable=E0401,C0103
from pyrevit import forms, script
from pyrevit import revit
from pyrevit.coreutils import applocales, escape_for_output

logger = script.get_logger()
output = script.get_output()

RESOURCES = script.get_bundle_file("resources.xaml")


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


def subcategory_label(subcategory):
    return "{} --> {}".format(subcategory.Parent.Name, subcategory.Name)


class SubCategoryOption(forms.TemplateListItem):
    @property
    def name(self):
        return subcategory_label(self.item)


def delete_subcategory(subcategory):
    try:
        revit.doc.Delete(subcategory.Id)
    except Exception as error:
        logger.debug("Could not delete subcategory %s: %s", subcategory.Id, error)
        return _t("result_failed").format(escape_for_output(str(error)))
    return _t("result_deleted")


def main():
    if not forms.alert(_t("warning"), yes=True, no=True):
        script.exit()
    subcategories = revit.query.get_subcategories(doc=revit.doc, purgable=True)
    if not subcategories:
        forms.alert(_t("none_found"), exitscript=True)

    picked = forms.SelectFromList.show(
        sorted(
            (SubCategoryOption(x) for x in subcategories),
            key=lambda option: option.name,
        ),
        title=_t("select_title"),
        button_name=_t("select_button"),
        multiselect=True,
    )
    if not picked:
        script.exit()
    if not forms.alert(_t("confirm").format(len(picked)), yes=True, no=True):
        script.exit()

    rows = []
    with revit.Transaction(_t("transaction")) as transaction:
        for subcategory in picked:
            label = escape_for_output(subcategory_label(subcategory))
            rows.append([label, delete_subcategory(subcategory)])
    if not transaction.committed:
        forms.alert(_t("rolled_back"), exitscript=True)

    output.print_table(
        rows,
        title=_t("report_title"),
        columns=[_t("column_subcategory"), _t("column_result")],
    )


if __name__ == "__main__":
    main()
