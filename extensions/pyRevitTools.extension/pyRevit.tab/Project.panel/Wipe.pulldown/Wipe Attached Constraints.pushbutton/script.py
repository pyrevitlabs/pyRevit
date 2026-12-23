# -*- coding: utf-8 -*-
# pylint: disable=import-error,invalid-name,broad-except,superfluous-parens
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


def collect_constraints():
    return list(
        DB.FilteredElementCollector(revit.doc)
        .OfCategory(DB.BuiltInCategory.OST_Constraints)
        .WhereElementIsNotElementType()
    )


def category_name_of(element_id):
    element = revit.doc.GetElement(element_id)
    if element and element.Category:
        return escape_for_output(element.Category.Name)
    return _t("unknown_category")


def reference_rows(constraint, selected_id):
    rows = []
    for reference in constraint.References:
        element_label = output.linkify(reference.ElementId)
        if reference.ElementId == selected_id:
            element_label = "{} ({})".format(element_label, _t("this_element"))
        rows.append(
            [
                str(get_elementid_value(constraint.Id)),
                constraint.GetType().Name,
                str(reference.ElementReferenceType),
                category_name_of(reference.ElementId),
                element_label,
            ]
        )
    return rows


def attached_to(element, constraints):
    return [
        constraint
        for constraint in constraints
        if element.Id in [reference.ElementId for reference in constraint.References]
    ]


def report(element, attached):
    output.print_table(
        table_data=[
            row
            for constraint in attached
            for row in reference_rows(constraint, element.Id)
        ],
        title=_t("table_title").format(len(attached), output.linkify(element.Id)),
        columns=[
            _t("column_constraint"),
            _t("column_constraint_type"),
            _t("column_reference_type"),
            _t("column_category"),
            _t("column_element"),
        ],
    )


def delete_constraints(constraint_ids):
    deleted = 0
    with revit.Transaction(_t("transaction")) as transaction:
        for constraint_id in constraint_ids:
            if revit.doc.GetElement(constraint_id) is None:
                deleted += 1
                continue
            try:
                revit.doc.Delete(constraint_id)
                deleted += 1
            except Exception:
                logger.exception("Failed deleting constraint {}".format(constraint_id))
    if not transaction.committed:
        forms.alert(_t("rolled_back"), exitscript=True)
    return deleted


def main():
    constraints = collect_constraints()
    to_delete = {}
    for element in revit.get_selection().elements:
        attached = attached_to(element, constraints)
        if not attached:
            continue
        report(element, attached)
        for constraint in attached:
            to_delete[get_elementid_value(constraint.Id)] = constraint.Id

    if not to_delete:
        forms.alert(_t("no_constraints"), exitscript=True)

    deleted = delete_constraints(to_delete.values())
    output.print_md(_t("summary").format(deleted, len(to_delete)))


if __name__ == "__main__":
    main()
