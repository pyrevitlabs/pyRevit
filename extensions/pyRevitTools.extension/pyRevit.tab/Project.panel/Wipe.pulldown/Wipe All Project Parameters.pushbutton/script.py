# -*- coding: utf-8 -*-
from pyrevit import forms, script
from pyrevit import HOST_APP
from pyrevit import revit, DB
from pyrevit.coreutils import applocales, escape_for_output

logger = script.get_logger()
output = script.get_output()

RESOURCES = script.get_bundle_file("resources.xaml")


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


def collect_project_parameters():
    """Return (definition, binding) for every visible project parameter, sorted by name.

    Hidden parameters are left out because add-ins store their data in them.
    """
    parameters = []
    iterator = revit.doc.ParameterBindings.ForwardIterator()
    iterator.Reset()
    while iterator.MoveNext():
        if iterator.Key.Visible:
            parameters.append((iterator.Key, iterator.Current))
    return sorted(parameters, key=lambda parameter: parameter[0].Name)


def binding_label(binding):
    if isinstance(binding, DB.InstanceBinding):
        return _t("binding_instance")
    if isinstance(binding, DB.TypeBinding):
        return _t("binding_type")
    return ""


def data_type_label(definition):
    try:
        if HOST_APP.is_newer_than(2021):
            return DB.LabelUtils.GetLabelForSpec(definition.GetDataType())
        return DB.LabelUtils.GetLabelFor(definition.ParameterType)
    except Exception:
        logger.debug("No data type label for parameter {}".format(definition.Name))
        return ""


def group_label(definition):
    try:
        if HOST_APP.is_newer_than(2021):
            return DB.LabelUtils.GetLabelForGroup(definition.GetGroupTypeId())
        return DB.LabelUtils.GetLabelFor(definition.ParameterGroup)
    except Exception:
        logger.debug("No group label for parameter {}".format(definition.Name))
        return ""


def describe(definition, binding):
    """Read everything the report shows before the parameter is deleted."""
    return [
        escape_for_output(definition.Name),
        binding_label(binding),
        escape_for_output(data_type_label(definition)),
        escape_for_output(group_label(definition)),
        escape_for_output(", ".join(sorted(cat.Name for cat in binding.Categories))),
    ]


def delete_parameter(definition):
    """Delete the parameter element, which also removes its binding and values.

    ParameterBindings.Remove only works for shared parameters, so the element
    behind the definition is deleted instead.
    """
    try:
        revit.doc.Delete(definition.Id)
        return True
    except Exception:
        logger.exception("Failed deleting project parameter {}".format(definition.Name))
        return False


def main():
    parameters = collect_project_parameters()
    if not parameters:
        forms.alert(_t("no_parameters"), exitscript=True)

    if not forms.alert(
        _t("confirm").format(len(parameters)),
        sub_msg=_t("confirm_details"),
        yes=True,
        no=True,
    ):
        script.exit()

    rows = []
    with revit.Transaction(_t("transaction")) as transaction:
        for definition, binding in parameters:
            row = describe(definition, binding)
            deleted = delete_parameter(definition)
            rows.append(
                row + [_t("result_deleted") if deleted else _t("result_failed")]
            )
    if not transaction.committed:
        forms.alert(_t("rolled_back"), exitscript=True)

    output.print_table(
        rows,
        title=_t("table_title"),
        columns=[
            _t("column_parameter"),
            _t("column_binding"),
            _t("column_type"),
            _t("column_group"),
            _t("column_categories"),
            _t("column_result"),
        ],
    )


if __name__ == "__main__":
    main()
