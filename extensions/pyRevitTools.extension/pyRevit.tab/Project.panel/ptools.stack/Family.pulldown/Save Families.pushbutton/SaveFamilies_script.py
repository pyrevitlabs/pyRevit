# -*- coding: utf-8 -*-
"""Save the picked families of the model as .rfa files in a folder."""

import os
import os.path as op

from pyrevit import forms, script
from pyrevit import revit, DB
from pyrevit.coreutils import applocales, escape_for_output

logger = script.get_logger()
output = script.get_output()

RESOURCES = script.get_bundle_file("resources.xaml")
UNKNOWN_CATEGORY_FOLDER = "Unknown"


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


def pick_families():
    families_by_label = {
        "{}: {}".format(family.FamilyCategory.Name, family.Name): family
        for family in revit.query.get_families(revit.doc, only_editable=True)
        if family.FamilyCategory
    }
    if not families_by_label:
        forms.alert(_t("no_families"), exitscript=True)
    picked = forms.SelectFromList.show(
        sorted(families_by_label),
        title=_t("select_title"),
        button_name=_t("select_button"),
        multiselect=True,
    )
    if not picked:
        script.exit()
    return [families_by_label[label] for label in picked]


def ask_option(option_keys, message_key):
    keys_by_label = {_t(key): key for key in option_keys}
    picked = forms.CommandSwitchWindow.show(
        [_t(key) for key in option_keys], message=_t(message_key)
    )
    if not picked:
        script.exit()
    return keys_by_label[picked]


def get_target_dir(dest_folder, family, create_subfolders):
    if not create_subfolders:
        return dest_folder
    target_dir = op.join(
        dest_folder, family.FamilyCategory.Name or UNKNOWN_CATEGORY_FOLDER
    )
    if not op.exists(target_dir):
        os.makedirs(target_dir)
    return target_dir


def save_family(family, family_path, save_options):
    family_doc = revit.doc.EditFamily(family)
    try:
        family_doc.SaveAs(family_path, save_options)
    finally:
        family_doc.Close(False)


def save(family, dest_folder, create_subfolders, save_options):
    """Save one family and return its file path and the localized result."""
    try:
        target_dir = get_target_dir(dest_folder, family, create_subfolders)
    except OSError as error:
        logger.debug("Failed to create directory for %s | %s", family.Name, error)
        return "", _t("result_folder_failed").format(escape_for_output(str(error)))
    family_path = op.join(target_dir, family.Name + ".rfa")
    file_exists = op.exists(family_path)
    if file_exists and not save_options.OverwriteExistingFile:
        logger.debug("Skipping existing family %s ...", family_path)
        return family_path, _t("result_skipped")
    try:
        save_family(family, family_path, save_options)
    except Exception as error:
        logger.debug("Error saving family %s | %s", family_path, error)
        return family_path, _t("result_failed").format(escape_for_output(str(error)))
    return family_path, _t("result_updated" if file_exists else "result_saved")


def main():
    families = pick_families()
    dest_folder = forms.pick_folder(_t("pick_folder_title"))
    if not dest_folder:
        script.exit()
    overwrite_option = ask_option(
        ["option_skip_existing", "option_overwrite_existing"], "overwrite_message"
    )
    subfolder_option = ask_option(
        ["option_single_folder", "option_category_subfolders"], "subfolder_message"
    )

    save_options = DB.SaveAsOptions()
    save_options.OverwriteExistingFile = overwrite_option == "option_overwrite_existing"
    create_subfolders = subfolder_option == "option_category_subfolders"

    rows = []
    with forms.ProgressBar(title=_t("progress_title"), cancellable=True) as progress:
        for index, family in enumerate(families, 1):
            progress.update_progress(index, len(families))
            if progress.cancelled:
                break
            family_path, result = save(
                family, dest_folder, create_subfolders, save_options
            )
            rows.append(
                [
                    escape_for_output(family.Name),
                    escape_for_output(family.FamilyCategory.Name),
                    escape_for_output(op.relpath(family_path, dest_folder))
                    if family_path
                    else "",
                    result,
                ]
            )

    output.print_md(
        "**{}** {}".format(_t("destination"), escape_for_output(dest_folder))
    )
    output.print_table(
        rows,
        title=_t("report_title"),
        columns=[
            _t("column_family"),
            _t("column_category"),
            _t("column_file"),
            _t("column_result"),
        ],
    )


if __name__ == "__main__":
    main()
