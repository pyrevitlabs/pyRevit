# -*- coding: utf-8 -*-
"""Non-exhaustive check to detect corrupt Revit families.

Every family is opened in the background: a family that fails to open, or
opens with warnings, may be damaged.

Copyright (c) 2017 Frederic Beaupere
github.com/frederic-beaupere

PR731 https://github.com/pyrevitlabs/pyRevit/pull/731
"""

from pyrevit import forms, script
from pyrevit import EXEC_PARAMS
from pyrevit import revit
from pyrevit.coreutils import applocales, escape_for_output

logger = script.get_logger()
output = script.get_output()

RESOURCES = script.get_bundle_file("resources.xaml")


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


def pick_families(families):
    if not EXEC_PARAMS.config_mode:
        return families
    families_by_label = {
        "{}: {}".format(family.FamilyCategory.Name, family.Name): family
        for family in families
        if family.FamilyCategory
    }
    picked = forms.SelectFromList.show(
        sorted(families_by_label),
        title=_t("select_title"),
        button_name=_t("select_button"),
        multiselect=True,
    )
    if not picked:
        script.exit()
    return [families_by_label[label] for label in picked]


def open_and_close(family, swallower):
    """Open the family in the background and return the warnings Revit raised.

    Raises:
        Exception: Revit could not open or close the family.
    """
    family_doc = None
    try:
        family_doc = revit.doc.EditFamily(family)
        return [
            failure.GetDescriptionText() for failure in swallower.get_swallowed_errors()
        ]
    finally:
        swallower.reset()
        if family_doc is not None:
            family_doc.Close(False)


def print_family_result(name, warnings):
    if not warnings:
        output.print_md(":white_heavy_check_mark: {}".format(name))
        return
    warning_lines = "\n".join(
        "- {}".format(escape_for_output(warning)) for warning in warnings
    )
    output.print_md(":warning: **{}**\n\n{}".format(name, warning_lines))


def print_summary(checked_count, error_count, warned_count, warning_count):
    output.print_md("---")
    output.print_md(_t("summary_checked").format(checked_count))
    if error_count:
        output.print_md(":cross_mark: " + _t("summary_errors").format(error_count))
    if warned_count:
        output.print_md(
            ":warning: " + _t("summary_warnings").format(warned_count, warning_count)
        )
    if not (error_count or warning_count):
        output.print_md(":white_heavy_check_mark: " + _t("summary_ok"))


def main():
    families = pick_families(revit.query.get_families(revit.doc, only_editable=True))
    if not families:
        forms.alert(_t("no_families"), exitscript=True)

    error_count = 0
    warned_count = 0
    warning_count = 0
    checked_count = 0
    with revit.ErrorSwallower(log_errors=True) as swallower:
        with forms.ProgressBar(
            title=_t("progress_title"), cancellable=True
        ) as progress_bar:
            for family in families:
                name = escape_for_output(revit.query.get_name(family))
                logger.debug("Opening family: %s", name)
                try:
                    warnings = open_and_close(family, swallower)
                except Exception as error:
                    output.print_md(
                        ":cross_mark: **{}**: {}".format(
                            name, escape_for_output(str(error))
                        )
                    )
                    error_count += 1
                else:
                    print_family_result(name, warnings)
                    if warnings:
                        warned_count += 1
                        warning_count += len(warnings)
                checked_count += 1
                progress_bar.update_progress(checked_count, len(families))
                if output.is_closed_by_user:
                    return
                output.set_title(_t("window_title").format(error_count, warning_count))
                if progress_bar.cancelled:
                    break
    if checked_count < len(families):
        output.print_md(_t("summary_stopped").format(len(families) - checked_count))
    print_summary(checked_count, error_count, warned_count, warning_count)


if __name__ == "__main__":
    main()
