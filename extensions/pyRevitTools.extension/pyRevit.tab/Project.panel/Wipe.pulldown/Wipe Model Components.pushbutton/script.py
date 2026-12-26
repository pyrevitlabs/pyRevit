# -*- coding: utf-8 -*-
"""Delete the chosen kinds of elements from the model and report each option."""

from collections import OrderedDict

from pyrevit import forms, script
from pyrevit import revit
from pyrevit.coreutils import applocales, escape_for_output

import wipeactions

logger = script.get_logger()
output = script.get_output()

RESOURCES = script.get_bundle_file("resources.xaml")
PROGRESS_STEP = 10


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


class WipeOption(object):
    def __init__(self, action):
        self.action = action
        self.name = _t(action.key).format(*action.label_args)


def delete_elements(transaction_name, elements, prepare=None):
    """Delete the elements in one transaction.

    Elements already gone when their turn comes (a dependent view removed with
    its parent) are skipped. What was removed is read back after the commit,
    so a transaction Revit rolls back reports nothing removed.

    Important:
        Revit's error dialog must be modal here. With deferred failure handling
        the commit stays pending after the user cancels the dialog, the document
        refuses every later change of the command, and the next option inside
        the transaction group crashed Revit 2026.

    Returns:
        (tuple): whether Revit kept the transaction, the number of elements
            removed, and (element id, error) for each element Revit refused.
    """
    element_ids = [element.Id for element in elements]
    total = len(element_ids)
    failures = []
    output.reset_progress()
    with revit.Transaction(transaction_name, show_error_dialog=True) as transaction:
        if prepare:
            prepare()
        for index, element_id in enumerate(element_ids, 1):
            if index % PROGRESS_STEP == 0 or index == total:
                output.update_progress(index, total)
            if revit.doc.GetElement(element_id) is None:
                continue
            try:
                revit.doc.Delete(element_id)
            except Exception as error:
                logger.debug("Deleting %s failed: %s", element_id, error)
                failures.append((element_id, error))
    removed = sum(
        1 for element_id in element_ids if revit.doc.GetElement(element_id) is None
    )
    return transaction.committed, removed, failures


def print_failures(failures):
    """Print one row per error message, with a link selecting its elements."""
    ids_by_message = OrderedDict()
    for element_id, error in failures:
        message = str(error).replace("\r", "").replace("\n", " ")
        ids_by_message.setdefault(message, []).append(element_id)
    rows = [
        [
            escape_for_output(message),
            output.linkify(element_ids, title=str(len(element_ids))),
        ]
        for message, element_ids in ids_by_message.items()
    ]
    output.print_table(
        rows,
        title=_t("failures_title"),
        columns=[_t("column_error"), _t("column_elements")],
    )


def confirm_elements(title, elements):
    """Return the elements the user keeps checked, or None when cancelled.

    Important:
        `SelectFromList` also returns highlighted rows, so the checkboxes decide
        what is deleted, not its result.
    """
    items = sorted(
        (
            forms.TemplateListItem(element, checked=True, name_attr="Name")
            for element in elements
        ),
        key=lambda item: item.name.lower(),
    )
    confirmed = forms.SelectFromList.show(
        items,
        title=title,
        width=500,
        button_name=_t("button_delete_checked"),
        multiselect=True,
    )
    if confirmed is None:
        return None
    return [item.item for item in items if item.state]


def run_option(option):
    """Delete what the option collects and print its result under its label."""
    output.insert_divider()
    output.print_md("### {}".format(escape_for_output(option.name)))
    elements = option.action.collect()
    if not elements:
        output.print_md(_t("message_nothing_to_remove"))
        return
    if option.action.confirm_names:
        elements = confirm_elements(option.name, elements)
        if not elements:
            output.print_md(_t("message_skipped"))
            return
    committed, removed, failures = delete_elements(
        option.name, elements, option.action.prepare
    )
    if committed:
        output.print_md(_t("message_removed_count").format(removed, len(elements)))
    else:
        output.print_md(_t("message_rolled_back"))
    if failures:
        print_failures(failures)


def run_options(options):
    """Run the options in one transaction group, so one Undo restores the model.

    Options marked `runs_first` run before the others; within each group the
    order of `wipeactions.ACTIONS` applies. A failing option is reported and
    the next one still runs.
    """
    ordered = [option for option in options if option.action.runs_first] + [
        option for option in options if not option.action.runs_first
    ]
    with revit.TransactionGroup(_t("transaction_wipe")):
        for option in ordered:
            try:
                run_option(option)
            except Exception:
                logger.exception("Wipe option %s failed.", option.action.key)
                output.print_md(_t("message_option_failed"))
    output.hide_progress()


def main():
    options = [WipeOption(action) for action in wipeactions.get_wipe_actions()]
    picked = forms.SelectFromList.show(
        sorted(options, key=lambda option: option.name),
        title=_t("window_title"),
        width=500,
        button_name=_t("button_wipe"),
        multiselect=True,
    )
    if not picked:
        script.exit()

    picked = set(picked)
    purge = next(
        option for option in options if option.action is wipeactions.PURGE_UNUSED
    )
    wipe_options = [
        option for option in options if option in picked and option is not purge
    ]
    if wipe_options:
        run_options(wipe_options)
    if purge in picked:
        output.insert_divider()
        output.print_md("### {}".format(escape_for_output(purge.name)))
        output.print_md(_t("message_purge_posted"))
        wipeactions.post_purge_unused()


if __name__ == "__main__":
    main()
