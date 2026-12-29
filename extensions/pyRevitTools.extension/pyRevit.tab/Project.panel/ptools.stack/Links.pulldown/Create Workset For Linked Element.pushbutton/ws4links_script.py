# -*- coding: utf-8 -*-
"""Put each linked or imported file on a workset named after the file."""

from pyrevit import forms, script
from pyrevit import HOST_APP
from pyrevit import revit, DB
from pyrevit.coreutils import applocales

logger = script.get_logger()

RESOURCES = script.get_bundle_file("resources.xaml")
LINK_CLASSES = (DB.RevitLinkInstance, DB.ImportInstance)
DEFAULT_RVT_PREFIX = "RVT_"
DEFAULT_DWG_PREFIX = "DWG_"


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


def read_prefix(config, enabled_option, value_option, default):
    if not config.get_option(enabled_option, False):
        return default
    prefix = config.get_option(value_option, default)
    return default if prefix is None else prefix


def collect_link_instances(set_all):
    if not set_all:
        return [
            element
            for element in revit.get_selection()
            if isinstance(element, LINK_CLASSES)
        ]
    return list(
        DB.FilteredElementCollector(revit.doc)
        .WhereElementIsNotElementType()
        .WherePasses(
            DB.LogicalOrFilter(
                [
                    DB.ElementClassFilter(DB.RevitLinkInstance),
                    DB.ElementClassFilter(DB.ImportInstance),
                ]
            )
        )
        .ToElements()
    )


def ensure_workshared():
    if revit.doc.IsWorkshared:
        return
    if not forms.alert(
        _t("enable_worksharing_message"), yes=True, no=True, warn_icon=False
    ):
        script.exit()
    if not revit.doc.CanEnableWorksharing:
        forms.alert(
            _t("enable_worksharing_error"),
            title=_t("enable_worksharing_error_title"),
            exitscript=True,
        )
    revit.create.enable_worksharing()


def workset_name_for(element, rvt_prefix, dwg_prefix):
    if isinstance(element, DB.RevitLinkInstance):
        return rvt_prefix + element.Name.split(":")[0].split(".rvt")[0]
    symbol_name = element.get_Parameter(
        DB.BuiltInParameter.IMPORT_SYMBOL_NAME
    ).AsString()
    return dwg_prefix + symbol_name.split(".dwg")[0]


def find_user_workset(name):
    for workset in (
        DB.FilteredWorksetCollector(revit.doc)
        .OfKind(DB.WorksetKind.UserWorkset)
        .ToWorksets()
    ):
        if workset.Name == name:
            return workset
    return None


def set_workset_parameter(element, workset):
    workset_parameter = element.get_Parameter(DB.BuiltInParameter.ELEM_PARTITION_PARAM)
    if workset_parameter.IsReadOnly:
        return False
    workset_parameter.Set(workset.Id.IntegerValue)
    return True


def assign_workset(element, workset_name, set_type_workset):
    """Put the element, and its type if asked, on the workset with the given name.

    The workset is created when it does not exist, and deleted again when neither
    the element nor its type could be moved to it. Revit 2021 and 2022 keep the
    empty workset, because not every release of them can delete worksets
    through the API.
    """
    existing_workset = find_user_workset(workset_name)
    workset = existing_workset or revit.create.create_workset(workset_name)
    assigned = set_workset_parameter(element, workset)
    if not assigned:
        logger.error("Instance Workset Parameter is read-only")
    if set_type_workset:
        link_type = revit.doc.GetElement(element.GetTypeId())
        if set_workset_parameter(link_type, workset):
            assigned = True
        else:
            logger.error("Type Workset Parameter is read-only")
    if (
        not assigned
        and not existing_workset
        and HOST_APP.is_newer_than(2023, or_equal=True)
    ):
        DB.WorksetTable.DeleteWorkset(revit.doc, workset.Id, DB.DeleteWorksetSettings())


def main():
    my_config = script.get_config(reload=True)
    set_type_workset = my_config.get_option("set_type_ws", False)
    set_all = my_config.get_option("set_all", False)
    rvt_prefix = read_prefix(
        my_config,
        "custom_prefix_for_rvt",
        "custom_prefix_rvt_value",
        DEFAULT_RVT_PREFIX,
    )
    dwg_prefix = read_prefix(
        my_config,
        "custom_prefix_for_dwg",
        "custom_prefix_dwg_value",
        DEFAULT_DWG_PREFIX,
    )

    link_instances = collect_link_instances(set_all)
    if not link_instances:
        forms.alert(_t("no_links_found" if set_all else "select_link"), exitscript=True)

    ensure_workshared()

    with revit.Transaction(_t("transaction_name")):
        for element in link_instances:
            workset_name = workset_name_for(element, rvt_prefix, dwg_prefix)
            try:
                assign_workset(element, workset_name, set_type_workset)
            except Exception:
                logger.exception(
                    "Setting the workset for {} failed.".format(workset_name)
                )


if __name__ == "__main__":
    main()
