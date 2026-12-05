# -*- coding: UTF-8 -*-
"""Configure the critical warnings and the data export of the audit check.

The options are stored in this button's own config section, which
checks/audit_all_check.py reads with script.get_config(), so the section name
must stay the default one.
"""

from csv import reader
from os.path import abspath, dirname, join

from pyrevit import forms, script
from pyrevit.coreutils import applocales

TEMPLATE_XAML = script.get_bundle_file("PreflightCheckTemplate.xaml")
EXPORT_FILE_NAME = "projects_data.csv"


def _t(key):
    return applocales.get_locale_string_from_xaml(TEMPLATE_XAML, key)


def read_critical_warnings(csv_path):
    with open(csv_path, "r") as csv_file:
        return [row[0] for row in reader(csv_file) if row]


def ask_for_export_file_path():
    wants_export = forms.alert(
        _t("ConfigExportQuestion"),
        title=_t("ConfigExportTitle"),
        yes=True,
        no=True,
        ok=False,
    )
    if not wants_export:
        return None
    export_folder = forms.pick_folder(title=_t("ConfigExportFolderTitle"))
    if not export_folder:
        script.exit()
    return join(export_folder, EXPORT_FILE_NAME)


def main():
    current_folder = dirname(abspath(__file__))
    critical_warnings_path = forms.pick_file(
        init_dir=current_folder,
        file_ext="csv",
        multi_file=False,
        title=_t("ConfigCsvPickerTitle"),
    )
    if not critical_warnings_path:
        script.exit()
    critical_warnings = read_critical_warnings(critical_warnings_path)
    export_file_path = ask_for_export_file_path()

    config = script.get_config()
    config.set_option(op_name="current_folder", value=current_folder)
    config.set_option(op_name="critical_warnings", value=critical_warnings)
    config.set_option(op_name="export_file_path", value=export_file_path)
    script.save_config()


if __name__ == "__main__":
    main()
