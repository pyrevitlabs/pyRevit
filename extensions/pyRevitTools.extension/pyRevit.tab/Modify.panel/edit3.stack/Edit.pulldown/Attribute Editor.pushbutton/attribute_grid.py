# -*- coding: utf-8 -*-
"""Reads a source into the rows and columns the Attribute Editor page shows."""

from pyrevit import script
from pyrevit import DB

from attribute_columns import (
    KIND_BOOL,
    KIND_CHOICE,
    KIND_INTEGER,
    KIND_REFERENCE,
    SCOPE_TYPE,
    ColumnSpec,
    id_value,
)
from attribute_values import CellCodec

logger = script.get_logger()


def _read_cell(codec, column, element):
    parameter = column.find(element)
    if parameter is None:
        return "", False
    try:
        return codec.read(column, parameter), codec.is_editable(column, parameter)
    except Exception as ex:
        logger.debug("Cannot read %s: %s", column.key, ex)
        return "", False


def _cell(codec, column, element, type_cache):
    if column.scope != SCOPE_TYPE or isinstance(element, DB.ElementType):
        return _read_cell(codec, column, element)
    cache_key = (column.key, id_value(element.GetTypeId()))
    if cache_key not in type_cache:
        type_cache[cache_key] = _read_cell(codec, column, element)
    return type_cache[cache_key]


def _category_name(element):
    category = element.Category
    return category.Name if category is not None else ""


def _choices_by_category(codec, column, elements):
    choices = {}
    for element in elements:
        category = _category_name(element)
        if category in choices:
            continue
        parameter = column.find(element)
        if parameter is None:
            continue
        try:
            if codec.is_editable(column, parameter):
                choices[category] = codec.values.named_choices(parameter)
        except Exception as ex:
            logger.debug("Cannot list the choices of %s: %s", column.key, ex)
    return choices


def _choices(codec, column, elements):
    kind = column.cell_kind()
    if kind == KIND_BOOL:
        return [codec.values.yes_label, codec.values.no_label]
    if kind == KIND_CHOICE:
        return codec.workset_names()
    if kind in (KIND_REFERENCE, KIND_INTEGER):
        return _choices_by_category(codec, column, elements)
    return None


def _type_id(element):
    if isinstance(element, DB.ElementType):
        return id_value(element.Id)
    return id_value(element.GetTypeId())


def build_grid(doc, source, column_keys, unit_mode):
    """Read ``source`` into a JSON-ready grid.

    Args:
        doc (DB.Document): document the source belongs to.
        source: a ``ScheduleSource`` or ``ScratchSource``.
        column_keys (list | None): column keys in display order; None takes the
            source's own columns.
        unit_mode (str): one of the ``attribute_values.UNIT_MODES``.

    Returns:
        (dict): ``source``, ``title``, ``unitMode``, ``decimal`` (the project's
        decimal symbol), ``columns``, ``rows`` and ``sort``. A row is
        ``{id, t, c, v, x}``: element id, type id (the element's own id for a
        type row), category name, cell texts and the indexes of cells that
        cannot be edited. A column's ``choices`` are the texts to offer in its
        cells: a list for all rows, a dict of lists by category name where they
        depend on the category, or None.
    """
    defaults = source.default_columns()
    if column_keys is None:
        columns = defaults
    else:
        headings = dict((column.key, column.heading) for column in defaults)
        formats = dict((column.key, column.field_format) for column in defaults)
        columns = [
            ColumnSpec(key, headings.get(key), formats.get(key)) for key in column_keys
        ]
    elements = source.elements()
    codec = CellCodec(doc, unit_mode)
    for column in columns:
        for element in elements:
            parameter = column.find(element)
            if parameter is not None:
                codec.describe(column, parameter)
                break
    type_cache = {}
    rows = []
    for element in elements:
        values = []
        locked = []
        for index, column in enumerate(columns):
            text, editable = _cell(codec, column, element, type_cache)
            values.append(text)
            if not editable:
                locked.append(index)
        rows.append(
            {
                "id": id_value(element.Id),
                "t": _type_id(element),
                "c": _category_name(element),
                "v": values,
                "x": locked,
            }
        )
    return {
        "source": source.to_json(),
        "title": source.title,
        "unitMode": codec.unit_mode,
        "decimal": codec.values.decimal,
        "columns": [
            column.to_json(_choices(codec, column, elements)) for column in columns
        ],
        "rows": rows,
        "sort": source.sort_hints([column.key for column in columns]),
    }
