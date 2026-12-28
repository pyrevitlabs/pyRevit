# -*- coding: utf-8 -*-
"""Minify UI backend."""

# pylint: disable=E0401,C0103
from pyrevit import script
from pyrevit.coreutils import ribbon
from pyrevit.runtime import types


mlogger = script.get_logger()


MINIFYUI_ENV_VAR = "MINIFYUIACTIVE"


def set_minifyui_config(hidden_tabs_list, config):
    config.hidden_tabs = hidden_tabs_list
    script.save_config()


def get_minifyui_config(config):
    return config.get_option("hidden_tabs", [])


def is_state_remembered(config):
    return config.get_option("remember_state", False)


def save_minifyui_state(config):
    config.minifyui_active = bool(script.get_envvar(MINIFYUI_ENV_VAR))
    script.save_config()


def set_state_remembered(remember, config):
    config.remember_state = remember
    save_minifyui_state(config)


def restore_minifyui_state(config):
    if is_state_remembered(config):
        is_active = config.get_option("minifyui_active", False)
    else:
        is_active = types.RibbonTabVisibilityUtils.IsHidingTabs
    script.set_envvar(MINIFYUI_ENV_VAR, is_active)
    return is_active


def config_minifyui_options(config):
    from pyrevit import forms

    select_tabs = "Select Tabs to Hide"
    remember = is_state_remembered(config)
    toggle_remember = "Turn {} Remember State".format("Off" if remember else "On")
    selected = forms.CommandSwitchWindow.show(
        [select_tabs, toggle_remember],
        title="Minify UI Config",
        message="Select option:",
    )
    if selected == select_tabs:
        config_minifyui(config)
    elif selected == toggle_remember:
        set_state_remembered(not remember, config)


def hides_every_native_tab(tabs, hidden_titles, hidden_by_minify):
    shown = [
        t for t in tabs if t.is_native() and (t.visible or t.name in hidden_by_minify)
    ]
    return bool(shown) and all(t.name in hidden_titles for t in shown)


def config_minifyui(config):
    from pyrevit import forms

    class TabOption(forms.TemplateListItem):
        def __init__(self, uitab, hidden_tabs_list):
            super(TabOption, self).__init__(uitab)
            self.state = self.name in hidden_tabs_list

        @property
        def name(self):
            return self.item.name

    this_ext_name = script.get_extension_name()
    hidden_tabs = get_minifyui_config(config)
    current_tabs = list(ribbon.get_current_ui())
    tabs = forms.SelectFromList.show(
        [
            TabOption(x, hidden_tabs)
            for x in current_tabs
            if x.name not in this_ext_name
        ],
        title="Minify UI Config",
        button_name="Hide Selected Tabs in Minified Mode",
        multiselect=True,
    )

    if tabs:
        selected = [x.name for x in tabs if x]
        hidden_by_minify = hidden_tabs if script.get_envvar(MINIFYUI_ENV_VAR) else []
        if hides_every_native_tab(current_tabs, selected, hidden_by_minify):
            forms.alert("Keep at least one Revit tab visible.")
            return
        set_minifyui_config(selected, config)


def update_ui(config):
    hidden_tabs = get_minifyui_config(config)
    is_active = script.get_envvar(MINIFYUI_ENV_VAR)

    if is_active:
        types.RibbonTabVisibilityUtils.StartHidingTabs(hidden_tabs)
    else:
        types.RibbonTabVisibilityUtils.StopHidingTabs()


def toggle_minifyui(config):
    new_state = not script.get_envvar(MINIFYUI_ENV_VAR)
    script.set_envvar(MINIFYUI_ENV_VAR, new_state)
    if is_state_remembered(config):
        save_minifyui_state(config)
    script.toggle_icon(new_state)
    update_ui(config)
