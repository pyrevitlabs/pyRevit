# -*- coding: utf-8 -*-
from pyrevit import forms, script
from pyrevit import revit, DB
from pyrevit.coreutils import applocales, escape_for_output

logger = script.get_logger()
output = script.get_output()

RESOURCES = script.get_bundle_file("resources.xaml")


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


class ArrowheadOption(forms.TemplateListItem):
    @property
    def name(self):
        return arrowhead_name(self.item)


def arrowhead_name(element_type):
    return element_type.get_Parameter(DB.BuiltInParameter.SYMBOL_NAME_PARAM).AsString()


def collect_arrowhead_types():
    arrowhead_types = [
        element_type
        for element_type in revit.query.get_types_by_class(DB.ElementType)
        if element_type.get_Parameter(DB.BuiltInParameter.ARROW_CLOSED)
        and arrowhead_name(element_type)
    ]
    return sorted(arrowhead_types, key=arrowhead_name)


def pick_arrowhead_types(arrowhead_types):
    return forms.SelectFromList.show(
        [ArrowheadOption(element_type) for element_type in arrowhead_types],
        title=_t("picker_title"),
        button_name=_t("picker_button"),
        multiselect=True,
    )


def is_part_of_arrowhead(element):
    return isinstance(element, DB.GraphicsStyle) or type(element) is DB.Element


def find_users(type_id):
    """Return the types and other elements Revit would delete with the arrowhead.

    Deleting an arrowhead that is in use also deletes the dimension types using it
    and every dimension of those types. The deletion is tried in a dry transaction,
    which is rolled back, so the deleted elements can be read back and counted.
    """
    with revit.DryTransaction(_t("transaction")):
        deleted_ids = list(revit.doc.Delete(type_id))
    dependents = [
        revit.doc.GetElement(deleted_id)
        for deleted_id in deleted_ids
        if deleted_id != type_id
    ]
    dependents = [
        element
        for element in dependents
        if element is not None and not is_part_of_arrowhead(element)
    ]
    dependent_types = [
        element for element in dependents if isinstance(element, DB.ElementType)
    ]
    return len(dependent_types), len(dependents) - len(dependent_types)


def wipe(element_type):
    name = escape_for_output(arrowhead_name(element_type))
    type_id = element_type.Id
    try:
        type_count, element_count = find_users(type_id)
        if type_count or element_count:
            return [
                name,
                output.linkify(type_id),
                _t("result_in_use").format(type_count, element_count),
            ]
        revit.doc.Delete(type_id)
        return [name, "", _t("result_deleted")]
    except Exception:
        logger.exception("Failed deleting arrowhead type {}".format(name))
        return [name, output.linkify(type_id), _t("result_failed")]


def main():
    arrowhead_types = collect_arrowhead_types()
    if not arrowhead_types:
        forms.alert(_t("no_arrowheads"), exitscript=True)

    selection = pick_arrowhead_types(arrowhead_types)
    if not selection:
        script.exit()

    output.close_others()
    with revit.Transaction(_t("transaction")) as transaction:
        rows = [wipe(element_type) for element_type in selection]
    if not transaction.committed:
        forms.alert(_t("rolled_back"), exitscript=True)

    output.print_table(
        rows,
        title=_t("table_title"),
        columns=[_t("column_arrowhead"), _t("column_id"), _t("column_result")],
    )


if __name__ == "__main__":
    main()
