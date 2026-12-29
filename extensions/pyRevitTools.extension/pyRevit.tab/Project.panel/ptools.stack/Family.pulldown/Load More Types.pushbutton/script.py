# -*- coding: utf-8 -*-
"""Load more types of the selected family from the file it was loaded from."""

import os.path as op
import re

from pyrevit import forms, script
from pyrevit import HOST_APP
from pyrevit import revit, DB
from pyrevit.coreutils import applocales

logger = script.get_logger()

RESOURCES = script.get_bundle_file("resources.xaml")


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


class SmartSortableFamilyType:
    """Family type name that sorts by the numbers it contains."""

    def __init__(self, type_name):
        self.type_name = type_name
        self.sort_alphabetically = False
        self.number_list = [int(x) for x in re.findall(r"\d+", self.type_name)]
        if not self.number_list:
            self.sort_alphabetically = True

    def __str__(self):
        return self.type_name

    def __repr__(self):
        return "<SmartSortableFamilyType Name:{} Values:{} StringSort:{}>".format(
            self.type_name, self.number_list, self.sort_alphabetically
        )

    def __eq__(self, other):
        return self.type_name == other.type_name

    def __hash__(self):
        return hash(self.type_name)

    def __lt__(self, other):
        if self.sort_alphabetically or other.sort_alphabetically:
            return self.type_name < other.type_name
        else:
            return self.number_list < other.number_list


def get_selected_family():
    selected = revit.get_selection().first
    if isinstance(selected, DB.FamilySymbol):
        logger.debug("Getting family from symbol with id: {}".format(selected.Id))
        return selected.Family
    if isinstance(selected, DB.FamilyInstance):
        logger.debug("Getting family from instance with id: {}".format(selected.Id))
        return selected.Symbol.Family
    logger.debug("Cancelled. System families do not have external type definition.")
    forms.alert(_t("system_family"), exitscript=True)


def to_sortable_types(symbols):
    return {SmartSortableFamilyType(revit.query.get_name(symbol)) for symbol in symbols}


def read_family_path(family):
    """Return the path of the file the family was loaded from.

    Important:
        Revit returns the already open document of a family being edited, so
        only a document this function opened may be closed.
    """
    open_documents = list(HOST_APP.app.Documents)
    family_doc = revit.doc.EditFamily(family)
    family_path = family_doc.PathName
    if not any(family_doc.Equals(document) for document in open_documents):
        family_doc.Close(False)
    return family_path


def get_family_path(family):
    family_path = read_family_path(family)
    if not op.exists(family_path):
        logger.debug("Could not find original family file at {}".format(family_path))
        forms.alert(_t("file_not_found"), sub_msg=family_path, exitscript=True)
    logger.debug("Loading family from: {}".format(family_path))
    return family_path


def get_file_types(family, family_path):
    """Return the types of the family file, read by loading it in a rolled-back transaction."""
    with revit.ErrorSwallower():
        with revit.DryTransaction("Fake load"):
            # remove existing family so we can load the original
            revit.doc.Delete(family.Id)
            # now load the original and get its symbols
            return to_sortable_types(revit.create.load_family(family_path))


def main():
    family = get_selected_family()
    loaded_types = to_sortable_types(
        revit.doc.GetElement(symbol_id) for symbol_id in family.GetFamilySymbolIds()
    )
    family_path = get_family_path(family)
    options = sorted(get_file_types(family, family_path) - loaded_types)
    if not options:
        forms.alert(_t("all_loaded"), exitscript=True)

    selected_types = forms.SelectFromList.show(
        options,
        title=_t("select_title"),
        button_name=_t("select_button"),
        multiselect=True,
    )
    logger.debug("Selected symbols are: {}".format(selected_types))
    if not selected_types:
        return
    with revit.Transaction(_t("transaction")):
        for family_type in selected_types:
            logger.debug("Loading symbol: {}".format(family_type))
            revit.doc.LoadFamilySymbol(family_path, family_type.type_name)
    logger.debug("Successfully loaded all selected symbols")


if __name__ == "__main__":
    main()
