"""Figure out who made specific changes in the model."""

from collections import OrderedDict

from pyrevit import forms
from pyrevit import revit, DB
from pyrevit.compat import get_elementid_value_func

from teamhistory import get_text

get_elementid_value = get_elementid_value_func()


def get_keynote_file_path(doc, keynote_table):
    if not DB.ExternalFileUtils.IsExternalFileReference(doc, keynote_table.Id):
        return ""
    file_reference = DB.ExternalFileUtils.GetExternalFileReference(
        doc, keynote_table.Id
    )
    return DB.ModelPathUtils.ConvertModelPathToUserVisiblePath(file_reference.GetPath())


def who_reloaded_keynotes():
    keynote_table = DB.KeynoteTable.GetKeynoteTable(revit.doc)
    if not keynote_table or not get_keynote_file_path(revit.doc, keynote_table):
        forms.alert(get_text("no_keynote_file"))
        return
    table_id_line = get_text("keynote_table_id").format(
        get_elementid_value(keynote_table.Id)
    )
    edited_by = keynote_table.get_Parameter(DB.BuiltInParameter.EDITED_BY)
    if edited_by and edited_by.AsString():
        forms.alert(
            "\n".join(
                [
                    get_text("keynotes_reloaded_by").format(edited_by.AsString()),
                    table_id_line,
                ]
            )
        )
    else:
        forms.alert("\n".join([get_text("keynotes_not_owned"), table_id_line]))


def who_created_selection():
    selection = revit.get_selection()
    if len(selection) != 1:
        forms.alert(get_text("select_one_element"))
        return
    history = revit.query.get_history(selection.first)
    forms.alert(
        "\n".join(
            [
                get_text("history_creator").format(history.creator),
                get_text("history_owner").format(history.owner),
                get_text("history_last_changed_by").format(history.last_changed_by),
            ]
        )
    )


def who_created_activeview():
    active_view = revit.active_view
    forms.alert(
        "\n".join(
            [
                get_text("view_name").format(active_view.Name),
                get_text("view_id").format(get_elementid_value(active_view.Id)),
                get_text("history_creator").format(
                    revit.query.get_history(active_view).creator
                ),
            ]
        )
    )


def main():
    if not revit.doc.IsWorkshared:
        forms.alert(get_text("not_workshared"), exitscript=True)

    options = OrderedDict(
        [
            (get_text("option_view_creator"), who_created_activeview),
            (get_text("option_element_creator"), who_created_selection),
            (get_text("option_keynotes"), who_reloaded_keynotes),
        ]
    )

    selected_option = forms.CommandSwitchWindow.show(
        list(options.keys()), message=get_text("options_message")
    )

    if selected_option:
        options[selected_option]()


if __name__ == "__main__":
    main()
