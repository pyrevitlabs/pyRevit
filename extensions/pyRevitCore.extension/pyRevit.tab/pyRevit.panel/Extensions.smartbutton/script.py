# -*- coding: utf-8 -*-
"""Add or remove pyRevit extensions."""

# pylint: disable=E0401,W0703,W0613,C0103,C0111
from pyrevit import EXEC_PARAMS
from pyrevit.userconfig import user_config


# decide if the settings should load or not
def __selfinit__(script_cmp, ui_button_cmp, __rvt__):
    # do not load the tool if user should not config
    if not user_config.user_can_extend:
        return False


# handles tool click in Revit interface:
# if Shift-Click on the tool, opens the extension package destinations in
# windows explorer
# otherwise, will show the Extension manager user interface
if __name__ == "__main__":
    from extensions_ui import ExtensionsWindow, open_ext_dirs_in_explorer

    if EXEC_PARAMS.config_mode:
        open_ext_dirs_in_explorer(user_config.get_ext_root_dirs())
    else:
        ExtensionsWindow("ExtensionsWindow.xaml").show_dialog()
