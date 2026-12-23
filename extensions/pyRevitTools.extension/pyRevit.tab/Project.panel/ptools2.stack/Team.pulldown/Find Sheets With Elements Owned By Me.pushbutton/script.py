from pyrevit import forms, script
from pyrevit import revit, DB
from pyrevit.coreutils import escape_for_output

from teamhistory import get_shown_view_ids, get_text, is_owned_by_current_user

output = script.get_output()


def has_owned_view_specific_elements(doc, sheet):
    for view_id in get_shown_view_ids(doc, sheet):
        element_ids = (
            DB.FilteredElementCollector(doc)
            .OwnedByView(view_id)
            .WhereElementIsNotElementType()
            .ToElementIds()
        )
        if any(is_owned_by_current_user(doc, element_id) for element_id in element_ids):
            return True
    return False


def find_sheets(doc, sheets):
    """Return the sheets with owned elements, and whether the search was cancelled.

    A cancelled search returns the sheets found until then.
    """
    found_sheets = []
    with forms.ProgressBar(
        title=get_text("sheets_progress"), cancellable=True, step=5
    ) as progress:
        for index, sheet in enumerate(sheets):
            if progress.cancelled:
                return found_sheets, True
            progress.update_progress(index, len(sheets))
            if has_owned_view_specific_elements(doc, sheet):
                found_sheets.append(sheet)
    return found_sheets, False


def report(sheets):
    output.print_table(
        [
            [
                escape_for_output(sheet.SheetNumber),
                escape_for_output(sheet.Name),
                output.linkify(sheet.Id),
            ]
            for sheet in sheets
        ],
        title=get_text("sheets_title"),
        columns=[
            get_text("column_sheet_number"),
            get_text("column_sheet_name"),
            get_text("column_sheet"),
        ],
    )


def main():
    if not revit.doc.IsWorkshared:
        forms.alert(get_text("not_workshared"), exitscript=True)
    sheets = sorted(
        revit.query.get_sheets(doc=revit.doc), key=lambda sheet: sheet.SheetNumber
    )
    found_sheets, cancelled = find_sheets(revit.doc, sheets)
    if not found_sheets:
        if cancelled:
            script.exit()
        forms.alert(get_text("no_sheets_owned"), exitscript=True)
    report(found_sheets)
    if cancelled:
        output.print_md(get_text("sheets_search_cancelled"))


if __name__ == "__main__":
    main()
