# -*- coding: utf-8 -*-
"""List the linked and imported CAD files of the model or of the active view."""

from pyrevit import forms, script
from pyrevit import revit, DB
from pyrevit.coreutils import applocales, escape_for_output
from pyrevit.revit import units

output = script.get_output()

RESOURCES = script.get_bundle_file("resources.xaml")
SCOPES = ["option_current_view", "option_model"]
NO_VALUE = "-"


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


def choose_scope():
    keys_by_label = {_t(key): key for key in SCOPES}
    selected_label = forms.CommandSwitchWindow.show(
        [_t(key) for key in SCOPES], message=_t("prompt_scope")
    )
    return keys_by_label.get(selected_label)


def collect_cad_instances(current_view_only):
    instances = revit.query.get_elements_by_class(DB.ImportInstance, doc=revit.doc)
    if current_view_only:
        return [
            instance
            for instance in instances
            if instance.OwnerViewId == revit.active_view.Id
        ]
    return list(instances)


def cad_name(instance):
    name_parameter = instance.get_Parameter(DB.BuiltInParameter.IMPORT_SYMBOL_NAME)
    if name_parameter and name_parameter.HasValue:
        return name_parameter.AsString()
    return revit.query.get_name(instance)


def level_name(instance):
    level = revit.doc.GetElement(instance.LevelId)
    return revit.query.get_name(level) if level else NO_VALUE


def level_offset(instance):
    if not revit.doc.GetElement(instance.LevelId):
        return NO_VALUE
    offset_parameter = instance.get_Parameter(
        DB.BuiltInParameter.IMPORT_BASE_LEVEL_OFFSET
    )
    if not (offset_parameter and offset_parameter.HasValue):
        return NO_VALUE
    return units.format_length(offset_parameter.AsDouble(), append_symbol=True)


def build_row(instance, workshared):
    row = [escape_for_output(cad_name(instance)), output.linkify(instance.Id)]
    if workshared:
        creator = DB.WorksharingUtils.GetWorksharingTooltipInfo(
            revit.doc, instance.Id
        ).Creator
        workset = revit.query.get_element_workset(instance)
        row += [
            escape_for_output(creator),
            escape_for_output(workset.Name) if workset else NO_VALUE,
        ]
    row += [escape_for_output(level_name(instance)), level_offset(instance)]
    return row


def report(instances, workshared):
    columns = [_t("column_name"), _t("column_id")]
    if workshared:
        columns += [_t("column_creator"), _t("column_workset")]
    columns += [_t("column_level"), _t("column_offset")]
    output.print_md("## {}".format(_t("report_title")))
    for is_linked, title_key in [(True, "table_linked"), (False, "table_imported")]:
        group = sorted(
            (instance for instance in instances if instance.IsLinked == is_linked),
            key=cad_name,
        )
        if group:
            output.print_table(
                [build_row(instance, workshared) for instance in group],
                title=_t(title_key),
                columns=columns,
            )


def main():
    scope = choose_scope()
    if not scope:
        script.exit()
    current_view_only = scope == "option_current_view"
    instances = collect_cad_instances(current_view_only)
    if not instances:
        forms.alert(
            _t("no_cad_in_view" if current_view_only else "no_cad_in_model"),
            exitscript=True,
        )
    report(instances, revit.doc.IsWorkshared)


if __name__ == "__main__":
    main()
