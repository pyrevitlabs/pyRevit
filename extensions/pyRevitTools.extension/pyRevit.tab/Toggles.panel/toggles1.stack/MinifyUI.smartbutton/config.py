"""Minify UI tool config"""

# pylint: disable=E0401,C0103
from pyrevit import script

import minifyui

config = script.get_config()


try:
    minifyui.config_minifyui_options(config)
finally:
    minifyui.update_ui(config)
