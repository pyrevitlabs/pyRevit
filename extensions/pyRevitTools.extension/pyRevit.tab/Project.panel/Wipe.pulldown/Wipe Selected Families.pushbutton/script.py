# -*- coding: utf-8 -*-
"""Delete the families of the selected instances, with all their types and instances."""

# pylint: disable=import-error,invalid-name,broad-except,superfluous-parens
from pyrevit import forms, script
from pyrevit import revit, DB
from pyrevit.compat import get_elementid_value_func
from pyrevit.coreutils import applocales, escape_for_output

get_elementid_value = get_elementid_value_func()

logger = script.get_logger()
output = script.get_output()

RESOURCES = script.get_bundle_file("resources.xaml")
MAX_LISTED_FAMILIES = 10


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


def get_selected_families():
    families = {}
    for element in revit.get_selection():
        if isinstance(element, DB.FamilyInstance):
            family = element.Symbol.Family
            families[get_elementid_value(family.Id)] = family
    return sorted(families.values(), key=lambda family: family.Name)


def ask_to_confirm(families):
    names = [family.Name for family in families[:MAX_LISTED_FAMILIES]]
    if len(families) > MAX_LISTED_FAMILIES:
        names.append(_t("more_families").format(len(families) - MAX_LISTED_FAMILIES))
    return forms.alert(
        _t("confirm").format(len(families)),
        sub_msg="\n".join(names),
        yes=True,
        no=True,
    )


def delete_family(family):
    """Delete one family and return the localized result and the deleted count."""
    try:
        deleted_ids = revit.doc.Delete(family.Id)
    except Exception as error:
        logger.debug("Could not delete family %s: %s", family.Id, error)
        return _t("result_failed").format(escape_for_output(str(error))), 0
    return _t("result_deleted"), len(deleted_ids)


def main():
    forms.check_selection(exitscript=True, message=_t("select_first"))
    families = get_selected_families()
    if not families:
        forms.alert(_t("no_family_instances"), exitscript=True)
    if not ask_to_confirm(families):
        script.exit()

    rows = []
    with revit.Transaction(_t("transaction")) as transaction:
        for family in families:
            category = family.FamilyCategory
            row = [
                escape_for_output(family.Name),
                escape_for_output(category.Name) if category else "",
            ]
            result, deleted_count = delete_family(family)
            rows.append(row + [result, deleted_count])
    if not transaction.committed:
        forms.alert(_t("rolled_back"), exitscript=True)

    output.print_table(
        rows,
        title=_t("report_title"),
        columns=[
            _t("column_family"),
            _t("column_category"),
            _t("column_result"),
            _t("column_deleted_count"),
        ],
    )


if __name__ == "__main__":
    main()
