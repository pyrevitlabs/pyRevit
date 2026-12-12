# -*- coding: utf-8 -*-
"""Reads and writes grid cells through pyRevit's shared value codec.

:class:`pyrevit.revit.valuecodec.ValueCodec` owns how a parameter value is
shown, parsed, refused and written, including the three unit modes of the
grid. This module adds what only a grid needs: whether a cell fits its
column, which schedule field format applies, and refusals in the user's
language.
"""

from pyrevit import DB
from pyrevit.revit import units as revit_units
from pyrevit.revit.valuecodec import UNIT_DISPLAY, UNIT_MODES, ValueCodec

from attribute_columns import read_traits
from attribute_strings import t


class EditError(Exception):
    """An edit or page request that cannot be done; the message is for the user."""


class CellCodec(object):
    """Reads and writes grid cells for one document and unit mode.

    Every cell is converted with the unit of its own parameter, never with the
    column's: a name-keyed column can mix specs. A cell the column cannot
    represent in the current mode (see ``ColumnSpec.accepts``) reads as
    Revit's own text and is not editable.

    Note:
        Create one for each operation, because the shared codec caches the
        worksets and element names of the document.
    """

    def __init__(self, doc, unit_mode):
        self.doc = doc
        self.unit_mode = unit_mode if unit_mode in UNIT_MODES else UNIT_DISPLAY
        self.values = ValueCodec(doc, self.unit_mode, t("ui_yes"), t("ui_no"))
        self._trait_cache = {}

    def workset_names(self):
        """Return the names of the user worksets, sorted."""
        collector = DB.FilteredWorksetCollector(self.doc).OfKind(
            DB.WorksetKind.UserWorkset
        )
        return sorted(workset.Name for workset in collector)

    def traits_of(self, parameter):
        """Return the ``ParameterTraits`` of a live parameter."""
        return read_traits(parameter, self.doc, self._trait_cache)

    def describe(self, column, parameter):
        """Fill ``column``'s metadata from ``parameter``."""
        column.describe(parameter, self.doc, self._trait_cache)

    def is_editable(self, column, parameter):
        """Whether the grid may offer this cell for editing."""
        if parameter.IsReadOnly:
            return False
        return column.accepts(self.traits_of(parameter), self.unit_mode)

    def read(self, column, parameter):
        """Return the text of one cell."""
        if column.accepts(self.traits_of(parameter), self.unit_mode):
            return self.values.read(parameter, self._field_format(column))
        if not parameter.HasValue:
            return ""
        return parameter.AsValueString() or ""

    def write(self, column, parameter, text):
        """Write ``text`` into the parameter behind one cell.

        Raises:
            EditError: when the cell does not fit its column or the shared
                codec refuses the text. The parameter is then unchanged.
        """
        traits = self.traits_of(parameter)
        if not column.accepts(traits, self.unit_mode):
            if traits.cell_kind() != column.cell_kind():
                raise EditError(t("err_kind_differs"))
            raise EditError(t("err_spec_differs"))
        try:
            self.values.write(parameter, text, self._field_format(column))
        except revit_units.ValueRefused as refused:
            raise EditError(t("err_" + refused.reason))

    def _field_format(self, column):
        """Return the schedule field's format, which only With symbol mode uses.

        Number mode must stay in the project unit, because that is the unit
        the column heading names.
        """
        return column.field_format if self.unit_mode == UNIT_DISPLAY else None
