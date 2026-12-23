# -*- coding: utf-8 -*-
"""Measuring, fitting and clearing of the elements drawn in legend views.

Text notes and swatches come from ``pyrevit.revit.db.create``. Every helper
measures what Revit actually rendered instead of assuming a font size, so
layouts stay aligned whatever TextNoteType a project uses.
``legend.table`` composes these into whole legend tables.
"""

from pyrevit import DB
from pyrevit.framework import List
from pyrevit.revit.db import create


def text_note_vertical_extent(note, view):
    """Measure a TextNote's *actual*, as-rendered vertical footprint.

    Font size, leading/line-spacing, and any text-background margin are
    all controlled by the TextNoteType, which varies per project. Rather
    than assume a fixed row height matches whatever type/size a given
    project happens to use, we measure the real bounding box of the note
    we just created and align everything else (swatch position, next
    row's Y) against that.

    Args:
        note: a just-created TextNote (must belong to `view`)
        view: the view the note was created in

    Returns:
        tuple: (top_y, bottom_y, height) in feet, or None if Revit can't
            report a bounding box for this note/view (e.g. hidden)
    """
    bbox = note.get_BoundingBox(view)

    if bbox is None:
        return None
    top_y = max(bbox.Min.Y, bbox.Max.Y)
    bottom_y = min(bbox.Min.Y, bbox.Max.Y)
    return top_y, bottom_y, top_y - bottom_y


def text_note_horizontal_extent(note, view):
    """Measure a TextNote's actual, as-rendered horizontal footprint.

    Mirrors text_note_vertical_extent, but for width. Character widths
    depend on the TextNoteType's font/size, which varies per project,
    so the real bounding box is measured rather than assumed.

    Args:
        note: a just-created TextNote (must belong to `view`)
        view: the view the note was created in

    Returns:
        tuple: (left_x, right_x, width) in feet, or None if Revit can't
            report a bounding box for this note/view.
    """
    bbox = note.get_BoundingBox(view)
    if bbox is None:
        return None
    left_x = min(bbox.Min.X, bbox.Max.X)
    right_x = max(bbox.Min.X, bbox.Max.X)
    return left_x, right_x, right_x - left_x


def autofit_column_widths(doc, view, notes_by_column, base_offsets, min_gap=0.0):
    """Widen overflowing columns, shifting every later column right.

    A column overflows when its widest rendered note exceeds its
    configured width.
    Must be called after *every* row (header + data) has been created --
    only then is the widest note in each column known. Moves notes in
    place via ElementTransformUtils rather than deleting/recreating
    them, so per-instance state (overrides etc.) is preserved.

    Args:
        doc: Document
        view: the Legend view the notes live in
        notes_by_column: list of lists of TextNote, one inner list per
            column, left to right, e.g. [name_notes, param_notes,
            value_notes]. Each inner list holds every note placed in
            that column across all rows.
        base_offsets: list of the X offsets (feet) each column was
            originally created at -- same length/order as
            notes_by_column.
        min_gap: minimum horizontal gap (feet) to leave after the
            widest note in a column before the next column starts.
            Only applied when that column actually overflows its
            configured width.

    Returns:
        list: the new X offsets actually applied, same length as
            base_offsets (offsets[0] is always unchanged -- nothing to
            the left of the first column to push into).
    """
    col_widths = []
    for notes in notes_by_column:
        widest = 0.0
        for note in notes:
            extent = text_note_horizontal_extent(note, view)
            if extent is not None:
                widest = max(widest, extent[2])
        col_widths.append(widest)

    new_offsets = [base_offsets[0]]
    for i in range(len(base_offsets) - 1):
        configured_width = base_offsets[i + 1] - base_offsets[i]
        needed_width = max(configured_width, col_widths[i] + min_gap)
        new_offsets.append(new_offsets[i] + needed_width)

    for i, notes in enumerate(notes_by_column):
        delta = new_offsets[i] - base_offsets[i]
        if abs(delta) < 1e-9:
            continue
        translation = DB.XYZ(delta, 0.0, 0.0)
        ids = List[DB.ElementId]([note.Id for note in notes])
        DB.ElementTransformUtils.MoveElements(doc, ids, translation)

    return new_offsets


def clear_legend_view(doc, view, managed_ids=None):
    """Delete a previously generated legend's own elements before a redraw.

    Annotations the user added to the legend by hand are left alone.

    Args:
        doc: Document
        view: Legend View to clear
        managed_ids: iterable of ElementId this tool previously
            recorded as its own for `view`. When None, falls back to deleting
            every TextNote and FilledRegion in the view

    Returns:
        int: number of elements deleted

    Must be called inside an open transaction.
    """
    if managed_ids is not None:
        to_delete = [eid for eid in managed_ids if doc.GetElement(eid) is not None]
    else:
        to_delete = []
        for cls in (DB.TextNote, DB.FilledRegion):
            collector = (
                DB.FilteredElementCollector(doc, view.Id)
                .OfClass(cls)
                .WhereElementIsNotElementType()
            )
            to_delete.extend(e.Id for e in collector)

    if to_delete:
        doc.Delete(List[DB.ElementId](to_delete))

    return len(to_delete)


def create_legend_row(
    doc,
    view,
    y_top,
    text_type_id,
    columns,
    swatch_col_width=None,
    swatch_height=None,
    min_row_height=0.0,
    region_type_id=None,
):
    """Create one row of left-aligned TextNotes, optionally with a swatch.

    Also reports how far the next row's top should be offset.

    All text columns are placed with their top at `y_top`. The row's
    real height is then measured from the first note's bounding box
    (every note in a row shares the same text type/size, so its height
    is representative), and the swatch -- if any -- is vertically
    *centered* on that measured text, rather than assumed to already
    line up with it. This is what keeps swatch and text aligned no
    matter which TextNoteType/font a given project uses.

    Args:
        doc: Document
        view: destination Legend view
        y_top: Y coordinate (feet) of the row's top edge
        text_type_id: ElementId of the TextNoteType to use for this row
        columns: list of (x, text) tuples, one per text column, left to
            right
        swatch_col_width: width in feet of the swatch column, or None to
            skip drawing a swatch for this row (e.g. a header row)
        swatch_height: desired swatch height in feet; defaults to the
            measured text height if not given
        min_row_height: minimum vertical advance regardless of measured
            text/swatch height (pass the user's configured row height
            here so short text/small fonts don't collapse row spacing)
        region_type_id: FilledRegionType for the swatch, see
            create.create_swatch_region

    Returns:
        tuple: (notes, swatch_or_None, row_height) -- row_height is how
            far (in feet, positive) the next row's y_top should move
            down from this one
    """
    notes = [
        create.create_text_note(view, x, y_top, text, text_type_id, doc=doc)
        for x, text in columns
    ]

    extent = text_note_vertical_extent(notes[0], view)
    if extent is not None:
        top_y, bottom_y, text_height = extent
    else:
        # Fall back to the configured minimum if Revit can't report a
        # bounding box for some reason -- keeps the tool from crashing,
        # at the cost of using the assumed height for just this row.
        top_y, bottom_y, text_height = y_top, y_top - min_row_height, min_row_height

    row_height = max(text_height, min_row_height)

    swatch = None
    if swatch_col_width is not None:
        swatch_h = swatch_height if swatch_height is not None else row_height
        center_y = (top_y + bottom_y) / 2.0
        swatch = create.create_swatch_region(
            view,
            0.0,
            center_y - swatch_h / 2.0,
            swatch_col_width,
            swatch_h,
            region_type_id=region_type_id,
            doc=doc,
        )
        row_height = max(row_height, swatch_h)

    return notes, swatch, row_height
