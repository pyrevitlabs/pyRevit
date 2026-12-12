# -*- coding: utf-8 -*-
"""Choose the options of Create Workset For Linked Element, then run it."""

from pyrevit import forms, script
from pyrevit.coreutils import applocales

from ws4links_script import DEFAULT_DWG_PREFIX, DEFAULT_RVT_PREFIX
from ws4links_script import main as create_worksets

my_config = script.get_config()

RESOURCES = script.get_bundle_file("resources.xaml")
OPTION_KEYS = [
    "set_type_ws",
    "set_all",
    "custom_prefix_for_rvt",
    "custom_prefix_for_dwg",
]
PREFIX_OPTIONS = [
    (
        "custom_prefix_for_rvt",
        "custom_prefix_rvt_value",
        DEFAULT_RVT_PREFIX,
        "prompt_prefix_rvt",
    ),
    (
        "custom_prefix_for_dwg",
        "custom_prefix_dwg_value",
        DEFAULT_DWG_PREFIX,
        "prompt_prefix_dwg",
    ),
]


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


class ConfigOption(forms.TemplateListItem):
    @property
    def name(self):
        return _t("option_" + self.item)


def ask_prefix(value_option, default, prompt_key):
    prefix = forms.ask_for_string(
        default=my_config.get_option(value_option, default), prompt=_t(prompt_key)
    )
    if prefix is not None:
        my_config.set_option(value_option, prefix)


def main():
    options = [
        ConfigOption(key, my_config.get_option(key, False)) for key in OPTION_KEYS
    ]
    results = forms.SelectFromList.show(
        options,
        multiselect=True,
        title=_t("config_title"),
        button_name=_t("config_button"),
        return_all=True,
        width=330,
        height=300,
    )
    if not results:
        return
    states = {result.item: result.state for result in results}
    for key in OPTION_KEYS:
        my_config.set_option(key, states.get(key, False))
    for enabled_option, value_option, default, prompt_key in PREFIX_OPTIONS:
        if states.get(enabled_option, False):
            ask_prefix(value_option, default, prompt_key)
    script.save_config()
    create_worksets()


if __name__ == "__main__":
    main()
