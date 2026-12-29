# -*- coding: utf-8 -*-
"""Load multiple Families from a folder and its subfolders.

Each Family is loaded with all its Types, or with the Types picked for it.
Families that are already in the document are skipped or overwritten, as
the user chooses.
"""

import os
from collections import namedtuple

from pyrevit import forms, script
from pyrevit.coreutils import applocales, escape_for_output

from file_utils import FileFinder
from family_utils import FamilyLoader, get_family_name, get_loaded_family_names

logger = script.get_logger()
output = script.get_output()

RESOURCES = script.get_bundle_file("resources.xaml")
BACKUP_PATTERN = r"^.*\.\d{4}\.rfa$"
LOADING_OPTION_KEYS = ["option_load_all", "option_load_selective"]
LOADING_METHODS = {
    "option_load_all": "load_all",
    "option_load_selective": "load_selective",
}

LoadOutcome = namedtuple("LoadOutcome", ["overwritten", "skipped", "failed"])


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


def collect_family_paths(directory):
    """Finds the family files under a directory, ignoring Revit backups.

    Args:
        directory (str): folder searched recursively for .rfa files

    Returns:
        dict[str, str]: path relative to directory, mapped to its absolute path
    """
    finder = FileFinder(directory)
    finder.search("*.rfa")
    finder.exclude_by_pattern(BACKUP_PATTERN)
    return {os.path.relpath(path, directory): path for path in finder.paths}


def ask_families(path_dict):
    """Asks which of the found families to load.

    Args:
        path_dict (dict[str, str]): relative to absolute family paths

    Returns:
        list[str] | None: selected absolute paths, None if the user cancelled
    """
    sorted_by_nesting_level = sorted(
        path_dict.keys(), key=lambda x: (x.count(os.sep), x)
    )
    selection = forms.SelectFromList.show(
        sorted_by_nesting_level,
        title=_t("select_families_title"),
        width=500,
        button_name=_t("select_families_button"),
        multiselect=True,
    )
    if not selection:
        return None
    logger.debug("Selected Families: {}".format(selection))
    return [path_dict[relative_path] for relative_path in selection]


def ask_overwrite(paths):
    """Asks what to do with the selected families that are already in the document.

    The question is skipped when the selection does not collide with the
    document, so a clean load stays a single prompt.

    Args:
        paths (list[str]): absolute paths of the family files to load

    Returns:
        bool | None: True to overwrite, False to skip,
            None if the user cancelled
    """
    loaded_names = get_loaded_family_names()
    existing = [path for path in paths if get_family_name(path) in loaded_names]
    if not existing:
        logger.debug("No selected family is already in the project.")
        return False

    overwrite_label = _t("option_overwrite_existing")
    selection = forms.CommandSwitchWindow.show(
        [_t("option_skip_existing"), overwrite_label],
        message=_t("existing_message").format(len(existing), len(paths)),
    )
    logger.debug("Selected option for existing families: {}".format(selection))
    if selection is None:
        return None
    return selection == overwrite_label


def ask_loading_option():
    """Asks whether to load every type or to pick types per family.

    Returns:
        str | None: name of the FamilyLoader method to call,
            None if the user cancelled
    """
    keys_by_label = {_t(key): key for key in LOADING_OPTION_KEYS}
    selection = forms.CommandSwitchWindow.show(
        [_t(key) for key in LOADING_OPTION_KEYS],
        message=_t("loading_option_message"),
    )
    logger.debug("Selected loading option: {}".format(selection))
    if selection is None:
        return None
    return LOADING_METHODS[keys_by_label[selection]]


def load_families(paths, loading_option, overwrite):
    """Loads the given families, reporting progress and allowing cancellation.

    A family only counts as overwritten once the loader confirms it was
    loaded, so a refused or cancelled reload is never reported as one.

    The document is scanned for loaded families once up front and again
    after each load attempt. Families that are skipped without loading cost
    no scan, and a family that arrives as a nested side effect of an earlier
    load is still recognised when its own turn comes.

    Args:
        paths (list[str]): absolute paths of the family files to load
        loading_option (str): name of the FamilyLoader method to call
        overwrite (bool): reload families that are already in the document
            instead of skipping them

    Returns:
        LoadOutcome: families that were overwritten, left untouched, and
            the ones Revit refused or the user cancelled
    """
    overwritten = set()
    skipped = set()
    failed = set()
    loaded_names = get_loaded_family_names()
    max_value = len(paths)
    with forms.ProgressBar(title=_t("progress_title"), cancellable=True) as pb:
        for count, path in enumerate(paths, 1):
            if pb.cancelled:
                break
            pb.update_progress(count, max_value)

            family = FamilyLoader(path, overwrite=overwrite)
            logger.debug("Loading family: {}".format(family.name))
            was_loaded = family.name in loaded_names
            if was_loaded and not overwrite:
                logger.debug("Family is already loaded: {}".format(family.path))
                skipped.add(family)
                continue

            loaded = getattr(family, loading_option)()
            loaded_names = get_loaded_family_names()
            if not loaded:
                failed.add(family)
            elif was_loaded:
                overwritten.add(family)
    return LoadOutcome(overwritten, skipped, failed)


def report_outcome(outcome):
    """Prints what happened to the families that needed reporting.

    Args:
        outcome (LoadOutcome): result of load_families
    """
    print_families(_t("heading_overwritten"), outcome.overwritten)
    print_families(_t("heading_skipped"), outcome.skipped)
    print_families(_t("heading_failed"), outcome.failed)


def print_families(title, families):
    """Prints a titled table of families and their files, or nothing when the set is empty.

    Args:
        title (str): table title
        families (set[FamilyLoader]): families to list
    """
    if not families:
        return
    output.print_table(
        [
            [escape_for_output(family.name), escape_for_output(family.path)]
            for family in sorted(families, key=lambda family: family.path)
        ],
        title=title,
        columns=[_t("column_family"), _t("column_file")],
    )


def main():
    """Collects the user input and loads the selected families."""
    directory = forms.pick_folder(_t("pick_folder_title"))
    logger.debug("Selected parent folder: {}".format(directory))
    if directory is None:
        logger.debug("No directory selected.")
        return

    path_dict = collect_family_paths(directory)
    if not path_dict:
        forms.alert(_t("no_family_files").format(directory), exitscript=True)

    paths = ask_families(path_dict)
    if paths is None:
        logger.debug("No families selected.")
        return

    overwrite = ask_overwrite(paths)
    if overwrite is None:
        logger.debug("No option selected for existing families.")
        return

    loading_option = ask_loading_option()
    if loading_option is None:
        logger.debug("No loading option selected.")
        return

    report_outcome(load_families(paths, loading_option, overwrite))


if __name__ == "__main__":
    main()
