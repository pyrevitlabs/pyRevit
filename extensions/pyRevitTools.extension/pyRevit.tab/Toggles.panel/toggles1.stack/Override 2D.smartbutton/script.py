from time import sleep
from pyrevit import DB, script, revit
from pyrevit.coreutils import get_exception_message
from pyrevit.framework import List
from pyrevit.revit import ui
import pyrevit.extensions as exts

op = script.get_output()
op.close_others()

config = script.get_config("twoDhighlight")

doc = revit.doc
active_view = revit.active_view

SLEEP_TIME = 0.8

THI = DB.TemporaryViewMode.TemporaryHideIsolate
TVP = DB.TemporaryViewMode.TemporaryViewProperties


def set_config(state, config):
    config.twoDhighlight = state
    script.toggle_icon(state)
    script.save_config()


def __selfinit__(script_cmp, ui_button_cmp, __rvt__):
    off_icon = ui.resolve_icon_file(script_cmp.directory, exts.DEFAULT_OFF_ICON_FILE)
    ui_button_cmp.set_icon(off_icon)


def set_override(r=255, g=0, b=0):
    src_style = DB.OverrideGraphicSettings()
    # constructing RGB value from list
    color = DB.Color(r, g, b)
    src_style.SetProjectionLineColor(color)
    return src_style


@revit.carryout("Override 2D elements")
def override_projection_lines(elements_set):
    from pyrevit import forms

    count = 0
    if len(elements_set) > 0:
        try:
            src_style = set_override()
            for element in elements_set:
                active_view.SetElementOverrides(element.Id, src_style)
                count += 1
        except Exception as e:
            forms.alert("Error: %s" % get_exception_message(e), exitscript=True)
        return str(count)
    else:
        forms.alert("No 2D elements in view", exitscript=True)
        return str(count)


@revit.carryout("Clear overrides")
def clear_overrides(elements_set):
    if len(elements_set) > 0:
        # erase overrides
        src_style = DB.OverrideGraphicSettings().Dispose()
        # get clear graphics without overrides
        src_style = DB.OverrideGraphicSettings()
        for element in elements_set:
            active_view.SetElementOverrides(element.Id, src_style)


def collect_view_specific_elements():
    elements_in_view = revit.query.get_all_elements_in_view(active_view)
    viewspecific_elements = []
    for x in elements_in_view:
        if x.ViewSpecific:
            viewspecific_elements.append(x)
    elements_id_set = List[DB.ElementId](i.Id for i in viewspecific_elements)
    return viewspecific_elements, elements_id_set


@revit.carryout("Disable temporary isolation")
def disable_temp_isolation(view=active_view):
    if (
        active_view.ViewType == DB.ViewType.DrawingSheet
        and view.IsTemporaryHideIsolateActive
    ):
        view.DisableTemporaryViewMode(THI)
    else:
        view.DisableTemporaryViewMode(TVP)


@revit.carryout("Enable temporary isolation")
def enable_temp_isolation(view=active_view):
    if (
        view.ViewType == DB.ViewType.DrawingSheet
        and view.IsTemporaryHideIsolateActive() == False
    ):
        view.DisableTemporaryViewMode(THI)
    else:
        view.EnableTemporaryViewPropertiesMode(view.Id)


if __name__ == "__main__":
    from pyrevit import forms

    elements_set, elements_id_set = collect_view_specific_elements()
    overrides = active_view.GetElementOverrides(elements_set[0].Id)
    plcolor = overrides.ProjectionLineColor
    with revit.TransactionGroup("Override 2D elements"):
        if plcolor.IsValid:
            if plcolor.Red == 255 and plcolor.Green == 0 and plcolor.Blue == 0:
                with forms.WarningBar(title="Clearing 2D Elements Highlights"):
                    disable_temp_isolation()
                    clear_overrides(elements_set)
                    set_config(False, config)
                    sleep(SLEEP_TIME)
        else:
            with forms.WarningBar(title="Highlight 2D Elements"):
                enable_temp_isolation()
                element_count = override_projection_lines(elements_set)
                set_config(True, config)
                sleep(SLEEP_TIME)
