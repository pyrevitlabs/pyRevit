# -*- coding: utf-8 -*-
from pyrevit import forms, script
from pyrevit import revit, DB
from pyrevit.coreutils import (
    applocales,
    escape_for_output,
    get_exception_message,
)

logger = script.get_logger()
output = script.get_output()

RESOURCES = script.get_bundle_file("resources.xaml")


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


class DataSchemaItem(forms.TemplateListItem):
    @property
    def name(self):
        return "{} ({})".format(self.item.SchemaName, self.item.GUID)


def pick_schemas():
    schemas = sorted(
        DB.ExtensibleStorage.Schema.ListSchemas(),
        key=lambda schema: schema.SchemaName.lower(),
    )
    if not schemas:
        forms.alert(_t("no_schemas"), exitscript=True)
    return forms.SelectFromList.show(
        [DataSchemaItem(schema) for schema in schemas],
        title=_t("picker_title"),
        button_name=_t("picker_button"),
        multiselect=True,
    )


def erase(schema):
    row = [
        escape_for_output(schema.SchemaName),
        str(schema.GUID),
        escape_for_output(schema.VendorId),
    ]
    try:
        revit.doc.EraseSchemaAndAllEntities(schema)
        return row + [_t("result_erased")]
    except Exception as error:
        logger.exception("Failed erasing schema {}".format(row[1]))
        message = escape_for_output(get_exception_message(error))
        return row + [_t("result_failed").format(message)]


def main():
    selected_schemas = pick_schemas()
    if not selected_schemas:
        script.exit()

    with revit.Transaction(_t("transaction")) as transaction:
        rows = [erase(schema) for schema in selected_schemas]
    if not transaction.committed:
        forms.alert(_t("rolled_back"), exitscript=True)

    output.print_table(
        rows,
        title=_t("table_title"),
        columns=[
            _t("column_schema"),
            _t("column_guid"),
            _t("column_vendor"),
            _t("column_result"),
        ],
    )


if __name__ == "__main__":
    main()
