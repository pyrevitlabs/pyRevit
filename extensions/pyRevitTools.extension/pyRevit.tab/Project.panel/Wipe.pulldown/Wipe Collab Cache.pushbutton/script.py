# -*- coding: utf-8 -*-
# pylint: disable=import-error,invalid-name,broad-except,superfluous-parens
import os.path as op

from pyrevit import forms, script
from pyrevit.coreutils import applocales, escape_for_output
from pyrevit.revit import bim360

logger = script.get_logger()
output = script.get_output()

RESOURCES = script.get_bundle_file("resources.xaml")


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


class CacheModelItem(forms.TemplateListItem):
    def __init__(self, item, linked=False):
        super(CacheModelItem, self).__init__(item)
        self.linked = linked

    def unwrap(self):
        return self

    @property
    def name(self):
        label = _t("item_label").format(self.item.project, self.item.product)
        if self.linked:
            return "{} {}".format(label, _t("linked_suffix"))
        return label


def collect_cache_models():
    cache_models = []
    for collab_cache in bim360.get_collab_caches():
        cache_models.extend(CacheModelItem(x) for x in collab_cache.cache_models)
        cache_models.extend(
            CacheModelItem(x, linked=True) for x in collab_cache.cache_linked_models
        )
    return sorted(cache_models, key=lambda cache_model: cache_model.name)


def is_cleared(cache_model):
    return not any(
        op.exists(path)
        for path in (
            cache_model.model_path,
            cache_model.model_backup_path,
            cache_model.central_cache_model_path,
        )
    )


def main():
    cache_models = collect_cache_models()
    if not cache_models:
        forms.alert(_t("no_caches"), exitscript=True)

    selected_cmodels = forms.SelectFromList.show(
        cache_models,
        title=_t("picker_title"),
        button_name=_t("picker_button"),
        multiselect=True,
    )
    if not selected_cmodels:
        script.exit()

    rows = []
    for cache_model_item in selected_cmodels:
        cache_model = cache_model_item.item
        logger.debug("Deleting %s", cache_model)
        bim360.clear_model_cache(cache_model)
        rows.append(
            [
                escape_for_output(cache_model.project),
                escape_for_output(cache_model.product),
                _t("yes") if cache_model_item.linked else "",
                _t("result_deleted")
                if is_cleared(cache_model)
                else _t("result_not_deleted"),
            ]
        )

    output.print_table(
        rows,
        title=_t("table_title"),
        columns=[
            _t("column_model"),
            _t("column_revit"),
            _t("column_linked"),
            _t("column_result"),
        ],
    )


if __name__ == "__main__":
    main()
