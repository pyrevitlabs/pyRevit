# -*- coding: utf-8 -*-
"""Delete the picked parameters of the open family.

Parameters Revit does not let delete, the built-in ones included, get their
formula cleared instead. Number and text values are also reset in the current
family type; other values are kept.
"""

from pyrevit import forms, script
from pyrevit import revit, DB
from pyrevit.compat import get_elementid_value_func
from pyrevit.coreutils import (
    applocales,
    escape_for_output,
    get_exception_message,
)

get_elementid_value = get_elementid_value_func()

output = script.get_output()
logger = script.get_logger()

RESOURCES = script.get_bundle_file("resources.xaml")
NUMERIC_STORAGE_TYPES = (DB.StorageType.Integer, DB.StorageType.Double)


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


def reset_param(family_param):
    """Clear the formula and reset the value in the current type.

    Returns:
        (list[str]): the localized steps that were done, or the error
    """
    family_manager = revit.doc.FamilyManager
    steps = []
    try:
        if family_param.CanAssignFormula:
            family_manager.SetFormula(family_param, None)
            steps.append(_t("step_formula_cleared"))
        if family_param.StorageType in NUMERIC_STORAGE_TYPES:
            family_manager.Set(family_param, 0)
            steps.append(_t("step_value_zero"))
        elif family_param.StorageType == DB.StorageType.String:
            family_manager.Set(family_param, "")
            steps.append(_t("step_value_empty"))
    except Exception as error:
        message = escape_for_output(get_exception_message(error))
        steps.append(_t("step_reset_failed").format(message))
    return steps


def wipe(family_param):
    """Delete the parameter, or reset it when it cannot be deleted.

    Returns:
        (tuple[str, list[str]]): the localized result and the reset steps
    """
    logger.debug("%s, %s", family_param.Id, family_param.Definition)
    if get_elementid_value(family_param.Id) < 0:
        return _t("result_builtin"), reset_param(family_param)
    try:
        revit.doc.FamilyManager.RemoveParameter(family_param)
    except Exception as error:
        logger.debug("Could not delete %s: %s", family_param.Definition.Name, error)
        return _t("result_not_deleted"), reset_param(family_param)
    return _t("result_deleted"), []


def main():
    forms.check_familydoc(exitscript=True)
    if not forms.alert(_t("save_first"), cancel=True):
        script.exit()
    family_params = forms.select_family_parameters(
        revit.doc, title=_t("select_title"), button_name=_t("select_button")
    )
    if not family_params:
        script.exit()

    rows = []
    with revit.Transaction(_t("transaction")) as transaction:
        for index, family_param in enumerate(family_params, 1):
            output.update_progress(index, len(family_params))
            name = escape_for_output(family_param.Definition.Name)
            result, steps = wipe(family_param)
            rows.append([name, result, "; ".join(steps)])
    if not transaction.committed:
        forms.alert(_t("rolled_back"), exitscript=True)

    output.print_table(
        rows,
        title=_t("report_title"),
        columns=[_t("column_parameter"), _t("column_result"), _t("column_details")],
    )


if __name__ == "__main__":
    main()
