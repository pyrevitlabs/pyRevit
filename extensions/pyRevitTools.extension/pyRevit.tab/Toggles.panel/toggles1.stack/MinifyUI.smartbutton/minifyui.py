# -*- coding: utf-8 -*-
"""Minify UI backend."""

# pylint: disable=E0401,C0103
from pyrevit import HOST_APP, script
from pyrevit.coreutils import ribbon
from pyrevit.runtime import types


mlogger = script.get_logger()


MINIFYUI_ENV_VAR = "MINIFYUIACTIVE"
MODIFY_TAB_IDS = ("Modify", "Second_Modify")
REVIT_TAB_IDS_WITH_API_PANELS = ("Add-Ins", "Analyze")
TAB_KIND_REVIT = "Revit"
TAB_KIND_PYREVIT = "pyRevit"
TAB_KIND_ADDIN = "Add-in"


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


def is_modify_tab(tab):
    return tab.get_rvtapi_object().Id in MODIFY_TAB_IDS


def get_tab_kind(tab):
    if not tab.is_native():
        return TAB_KIND_PYREVIT
    tab_id = tab.get_rvtapi_object().Id
    if tab_id in REVIT_TAB_IDS_WITH_API_PANELS:
        return TAB_KIND_REVIT
    try:
        HOST_APP.uiapp.GetRibbonPanels(tab_id)
    except Exception:
        return TAB_KIND_REVIT
    return TAB_KIND_ADDIN


def keep_one_revit_tab(tabs, hidden_names):
    shown = [
        t.name
        for t in tabs
        if t.visible and not is_modify_tab(t) and get_tab_kind(t) == TAB_KIND_REVIT
    ]
    if shown and all(name in hidden_names for name in shown):
        return [x for x in hidden_names if x != shown[0]]
    return list(hidden_names)


def config_minifyui(config):
    from pyrevit import forms
    from pyrevit.forms import utils

    class TabOption(forms.TemplateListItem):
        def __init__(self, uitab, hidden_tabs_list):
            super(TabOption, self).__init__(uitab)
            self.state = self.name in hidden_tabs_list
            self._kind = get_tab_kind(uitab)

        @property
        def name(self):
            return self.item.name

        @property
        def kind(self):
            return self._kind

    this_ext_name = script.get_extension_name()
    hidden_tabs = get_minifyui_config(config)
    types.RibbonTabVisibilityUtils.StopHidingTabs()
    current_tabs = [x for x in ribbon.get_current_ui() if not is_modify_tab(x)]
    tabs = forms.SelectFromList.show(
        [
            TabOption(x, hidden_tabs)
            for x in current_tabs
            if x.name not in this_ext_name
        ],
        title="Minify UI Config",
        button_name="Hide Selected Tabs in Minified Mode",
        multiselect=True,
        item_template=utils.load_ctrl_template(
            script.get_bundle_file("TabItemTemplate.xaml")
        ),
    )

    if tabs:
        selected = [x.name for x in tabs if x]
        if keep_one_revit_tab(current_tabs, selected) != selected:
            forms.alert("Keep at least one Revit tab visible.")
            return
        set_minifyui_config(selected, config)


def update_ui(config):
    types.RibbonTabVisibilityUtils.StopHidingTabs()
    if script.get_envvar(MINIFYUI_ENV_VAR):
        tabs = list(ribbon.get_current_ui())
        types.RibbonTabVisibilityUtils.StartHidingTabs(
            keep_one_revit_tab(tabs, get_minifyui_config(config))
        )


def toggle_minifyui(config):
    new_state = not script.get_envvar(MINIFYUI_ENV_VAR)
    script.set_envvar(MINIFYUI_ENV_VAR, new_state)
    if is_state_remembered(config):
        save_minifyui_state(config)
    script.toggle_icon(new_state)
    update_ui(config)
