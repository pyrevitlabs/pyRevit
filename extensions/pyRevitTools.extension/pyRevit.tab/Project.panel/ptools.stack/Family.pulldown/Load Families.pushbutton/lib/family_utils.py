# -*- coding: utf-8 -*-
"""Load families, with all or with picked types, into the active document."""

import os
import re

from pyrevit import forms, script
from pyrevit import revit, DB
from pyrevit.coreutils import applocales

logger = script.get_logger()


def _t(key):
    return applocales.get_locale_string_from_xaml(
        script.get_bundle_file("resources.xaml"), key
    )


def get_family_name(path):
    """Name Revit gives to the family loaded from the given file.

    Args:
        path (str): absolute path to the family .rfa file

    Returns:
        str: file name without the .rfa extension
    """
    return os.path.splitext(os.path.basename(path))[0]


def get_loaded_family_names(doc=None):
    """Names of the families that are already in the document.

    Collects once, so a whole selection can be checked without running a
    collector per family.

    Args:
        doc (DB.Document, optional): defaults to the active document

    Returns:
        set[str]: family names, to be compared against get_family_name
    """
    doc = doc or revit.doc
    collector = DB.FilteredElementCollector(doc).OfClass(DB.Family)
    return {family.Name for family in collector}


class FamilyLoader:
    """Loads one family file into the active document.

    Based on Ehsan Iran-Nejad's 'Load More Types'.

    Attributes:
        path (str): absolute path to the family .rfa file
        name (str): family name, taken from the file name
        overwrite (bool): if True, a family already present in the document is
            replaced by the one on disk and its parameter values are
            overwritten; if False, Revit refuses to reload an existing family
    """

    def __init__(self, path, overwrite=False):
        self.path = path
        self.name = get_family_name(path)
        self.overwrite = overwrite

    def _load_family(self):
        """Loads the whole family, honoring self.overwrite.

        Returns:
            bool: False if Revit refused the file, e.g. because the family
                is already in the project and overwriting is disabled.
        """
        if not self.overwrite:
            return revit.doc.LoadFamily(self.path)
        loaded, _ = revit.create.load_family_with_result(self.path)
        return loaded

    def _load_symbol(self, symbol_name):
        """Loads a single family symbol, honoring self.overwrite.

        Args:
            symbol_name (str): name of the family type to load

        Returns:
            bool: False if Revit refused the type
        """
        if not self.overwrite:
            return revit.doc.LoadFamilySymbol(self.path, symbol_name)
        return revit.create.load_family_symbol(self.path, symbol_name)

    @property
    def is_loaded(self):
        """Whether a family with this name is already in the document."""
        return self.name in get_loaded_family_names()

    def get_symbols(self):
        """Types the family file offers, sorted with numbers compared as numbers.

        The family is loaded in a transaction that is rolled back, so the
        document is left unchanged.

        Returns:
            list[SmartSortableFamilySymbol]: the type names of the file
        """
        logger.debug("Fake loading family: {}".format(self.name))
        symbol_set = set()
        with revit.ErrorSwallower():
            # DryTransaction will rollback all the changes
            with revit.DryTransaction("Fake load"):
                for symbol in revit.create.load_family(self.path):
                    symbol_name = revit.query.get_name(symbol)
                    sortable_sym = SmartSortableFamilySymbol(symbol_name)
                    logger.debug("Importable Symbol: {}".format(sortable_sym))
                    symbol_set.add(sortable_sym)
        return sorted(symbol_set)

    def load_selective(self):
        """Loads the family and selected symbols.

        Returns:
            bool: False if the user cancelled the type selection, or if
                Revit refused any of the selected types. The family is
                left untouched in the first case, partially loaded in the
                second.
        """
        symbols = self.get_symbols()

        # Dont prompt if only 1 symbol available
        if len(symbols) == 1:
            return self.load_all()

        # User input -> Select family symbols
        selected_symbols = forms.SelectFromList.show(
            symbols,
            title=self.name,
            button_name=_t("load_types_button"),
            multiselect=True,
        )
        if not selected_symbols:
            logger.debug("No family symbols selected.")
            return False
        logger.debug("Selected symbols are: {}".format(selected_symbols))

        # Load family with selected symbols
        with revit.Transaction(_t("transaction").format(self.name)):
            try:
                loaded = True
                for symbol in selected_symbols:
                    logger.debug("Loading symbol: {}".format(symbol))
                    if not self._load_symbol(symbol.symbol_name):
                        logger.error(
                            "Revit refused to load symbol {} from {}".format(
                                symbol, self.path
                            )
                        )
                        loaded = False
                return loaded
            except Exception as load_err:
                logger.error(
                    "Error loading family symbol from {} | {}".format(
                        self.path, load_err
                    )
                )
                raise load_err

    def load_all(self):
        """Loads family and all its symbols.

        Returns:
            bool: False if Revit refused the file
        """
        with revit.Transaction(_t("transaction").format(self.name)):
            try:
                if not self._load_family():
                    logger.error(
                        "Revit refused to load family from {}".format(self.path)
                    )
                    return False
                logger.debug("Successfully loaded family: {}".format(self.name))
                return True
            except Exception as load_err:
                logger.error(
                    "Error loading family symbol from {} | {}".format(
                        self.path, load_err
                    )
                )
                raise load_err


class SmartSortableFamilySymbol:
    """Family type name that sorts by the numbers it contains.

    Names with numbers compare by the list of their numbers, so "Door 900"
    comes before "Door 1000"; names without numbers compare alphabetically.
    Copied from Ehsan Iran-Nejad's SmartSortableFamilyType in 'Load More Types'.
    """

    def __init__(self, symbol_name):
        self.symbol_name = symbol_name
        self.sort_alphabetically = False
        self.number_list = [int(x) for x in re.findall(r"\d+", self.symbol_name)]
        if not self.number_list:
            self.sort_alphabetically = True

    def __str__(self):
        return self.symbol_name

    def __repr__(self):
        return "<SmartSortableFamilySymbol Name:{} Values:{} StringSort:{}>".format(
            self.symbol_name, self.number_list, self.sort_alphabetically
        )

    def __eq__(self, other):
        return self.symbol_name == other.symbol_name

    def __hash__(self):
        return hash(self.symbol_name)

    def __lt__(self, other):
        if self.sort_alphabetically or other.sort_alphabetically:
            return self.symbol_name < other.symbol_name
        else:
            return self.number_list < other.number_list
