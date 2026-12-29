"""Get information from a RVT file."""

# pylint: disable=E0401,C0103
import os.path as op

from pyrevit import forms, script
from pyrevit import DB
from pyrevit.coreutils import applocales, escape_for_output
from pyrevit.revit import files

output = script.get_output()

RESOURCES = script.get_bundle_file("resources.xaml")


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


def pick_revit_file():
    return forms.pick_file(
        files_filter="|".join(
            [
                _t("filter_revit_files"),
                "*.rvt;*.rte;*.rfa;*.rft",
                _t("filter_revit_model"),
                "*.rvt",
                _t("filter_revit_template"),
                "*.rte",
                _t("filter_revit_family"),
                "*.rfa",
                _t("filter_revit_family_template"),
                "*.rft",
            ]
        )
    )


def read_created_in(file_path, model_file):
    if model_file.RevitProduct is not None:
        return model_file.CreatedIn
    return DB.BasicFileInfo.Extract(file_path).Format


def yes_no(value):
    return _t("yes") if value else _t("no")


def file_info_rows(file_path, model_file):
    rows = [
        (_t("created_in"), read_created_in(file_path, model_file)),
        (_t("workshared"), yes_no(model_file.IsWorkshared)),
    ]
    if model_file.IsWorkshared:
        rows.append((_t("central_model_path"), model_file.CentralModelPath))
    rows.extend(
        [
            (_t("last_saved_path"), model_file.LastSavedPath),
            (_t("document_id"), model_file.UniqueId),
            (_t("open_workset_settings"), model_file.OpenWorksetConfig),
            (_t("document_increment"), model_file.DocumentIncrement),
        ]
    )
    if model_file.IsFamily:
        rows.extend(
            [
                (_t("family_category"), model_file.CategoryName),
                (_t("host_category"), model_file.HostCategoryName),
            ]
        )
    return rows


def project_info_rows(model_file):
    return sorted(
        dict(model_file.ProjectInfoProperties).items(), key=lambda item: str(item[0])
    )


def print_rows(rows, title):
    output.print_table(
        [
            [escape_for_output(str(name)), escape_for_output(str(value))]
            for name, value in rows
        ],
        title=title,
        columns=[_t("column_property"), _t("column_value")],
    )


def main():
    file_path = pick_revit_file()
    if not file_path:
        script.exit()
    try:
        model_file = files.get_file_info(file_path)
        info_rows = file_info_rows(file_path, model_file)
    except Exception as read_error:
        forms.alert(_t("read_failed"), sub_msg=str(read_error), exitscript=True)

    output.print_md("## {}".format(escape_for_output(op.basename(file_path))))
    print_rows(info_rows, _t("table_file"))
    project_rows = project_info_rows(model_file)
    if project_rows:
        print_rows(project_rows, _t("table_project_info"))


if __name__ == "__main__":
    main()
