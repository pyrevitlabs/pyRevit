"""Shows the preferences window for pyRevit"""

# pylint: disable=E0401,W0703,W0613,C0111,C0103
from pyrevit import EXEC_PARAMS
from pyrevit.userconfig import user_config


# decide if the settings should load or not
def __selfinit__(script_cmp, ui_button_cmp, __rvt__):
    # do not load the tool if user should not config
    if not user_config.user_can_config:
        return False


# handles tool click in Revit interface:
# if Shift-Click on the tool, opens the pyRevit config file in
# windows explorer
# otherwise, will show the Settings user interface
if __name__ == "__main__":
    from pyrevit import script
    from pyrevit import forms
    from settings_ui import SettingsWindow

    if EXEC_PARAMS.config_mode:
        script.show_file_in_explorer(user_config.config_file)
    elif user_config.is_readonly:
        forms.alert("pyRevit settings are set by your admin.", exitscript=True)
    else:
        SettingsWindow("SettingsWindow.xaml").show_dialog()
