# -*- coding: utf-8 -*-
"""Delete the picked view templates that no view and no view type uses.

A view type uses a template as its default for new views. Templates with
"master" in their name are never offered.
"""

from pyrevit import forms, script
from pyrevit import revit, DB
from pyrevit.compat import get_elementid_value_func
from pyrevit.coreutils import applocales, escape_for_output

get_elementid_value = get_elementid_value_func()

logger = script.get_logger()
output = script.get_output()

RESOURCES = script.get_bundle_file("resources.xaml")
PROTECTED_NAME_PART = "master"


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


class ViewTemplateToPurge(forms.TemplateListItem):
    @property
    def name(self):
        return self.item.Name


def is_protected(view_template):
    return PROTECTED_NAME_PART in revit.query.get_name(view_template).lower()


def default_template_ids():
    view_types = revit.query.get_types_by_class(DB.ViewFamilyType, doc=revit.doc)
    return {
        get_elementid_value(view_type.DefaultTemplateId) for view_type in view_types
    }


def find_unused_templates():
    views = revit.query.get_all_views(doc=revit.doc, include_nongraphical=True)
    templates = []
    used_ids = default_template_ids()
    for view in views:
        if view.IsTemplate and not is_protected(view):
            templates.append(view)
        else:
            template_id = get_elementid_value(view.ViewTemplateId)
            if template_id > 0:
                used_ids.add(template_id)
    return [x for x in templates if get_elementid_value(x.Id) not in used_ids]


def delete_template(view_template):
    try:
        revit.doc.Delete(view_template.Id)
    except Exception as error:
        logger.debug("Could not delete view template %s: %s", view_template.Id, error)
        return _t("result_failed").format(escape_for_output(str(error)))
    return _t("result_deleted")


def main():
    unused_templates = find_unused_templates()
    if not unused_templates:
        forms.alert(_t("all_in_use"), exitscript=True)

    picked = forms.SelectFromList.show(
        sorted(
            (ViewTemplateToPurge(x) for x in unused_templates),
            key=lambda option: option.name,
        ),
        title=_t("select_title"),
        width=500,
        button_name=_t("select_button"),
        multiselect=True,
    )
    if not picked:
        script.exit()

    rows = []
    with revit.Transaction(_t("transaction")) as transaction:
        for view_template in picked:
            name = escape_for_output(view_template.Name)
            rows.append([name, delete_template(view_template)])
    if not transaction.committed:
        forms.alert(_t("rolled_back"), exitscript=True)

    output.print_table(
        rows,
        title=_t("report_title"),
        columns=[_t("column_template"), _t("column_result")],
    )


if __name__ == "__main__":
    main()
