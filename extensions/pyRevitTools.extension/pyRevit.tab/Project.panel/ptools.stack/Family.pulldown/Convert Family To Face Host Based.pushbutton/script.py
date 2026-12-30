# -*- coding: utf-8 -*-
"""Convert the families of the selected instances to face-hosted families.

Revit only converts a family without instances, so every instance is deleted
first. A family Revit does not convert keeps its instances.
"""

from pyrevit import forms, script
from pyrevit import revit, DB
from pyrevit.coreutils import (
    applocales,
    escape_for_output,
    get_exception_message,
)
from pyrevit.framework import to_clr_list

logger = script.get_logger()
output = script.get_output()

RESOURCES = script.get_bundle_file("resources.xaml")


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


def get_selected_families():
    families = {}
    for element in revit.get_selection():
        if isinstance(element, DB.FamilyInstance):
            family = element.Symbol.Family
            families[family.Id] = family
    return sorted(families.values(), key=lambda family: family.Name)


class ConversionRefused(Exception):
    """Raised inside the conversion transaction to bring the deleted instances back."""

    def __init__(self, result_key):
        super(ConversionRefused, self).__init__(result_key)
        self.result_key = result_key


def get_instance_ids(family):
    instance_ids = []
    for symbol_id in family.GetFamilySymbolIds():
        instance_ids.extend(
            DB.FilteredElementCollector(revit.doc)
            .WherePasses(DB.FamilyInstanceFilter(revit.doc, symbol_id))
            .ToElementIds()
        )
    return instance_ids


def convert(family):
    """Delete the instances of the family and convert it, in one transaction.

    Revit only accepts a family without instances, so the instances are deleted
    first. When Revit refuses the family, or accepts it but leaves its
    placement unchanged (non-hosted families), the transaction is rolled back
    and the instances stay.

    Returns:
        (str): the localized result for the report
    """
    instance_ids = get_instance_ids(family)
    placement_before = family.FamilyPlacementType
    try:
        with revit.Transaction(family.Name, log_errors=False) as transaction:
            if instance_ids:
                revit.doc.Delete(to_clr_list(DB.ElementId, instance_ids))
            if not DB.FamilyUtils.FamilyCanConvertToFaceHostBased(revit.doc, family.Id):
                raise ConversionRefused("result_not_supported")
            DB.FamilyUtils.ConvertFamilyToFaceHostBased(revit.doc, family.Id)
            converted = revit.doc.GetElement(family.Id)
            if converted.FamilyPlacementType == placement_before:
                raise ConversionRefused("result_unchanged")
    except ConversionRefused as refused:
        return _t(refused.result_key)
    except Exception as error:
        logger.debug("Conversion of %s failed: %s", family.Name, error)
        message = escape_for_output(get_exception_message(error))
        return _t("result_failed").format(message)
    if not transaction.committed:
        return _t("result_rolled_back")
    return _t("result_converted").format(len(instance_ids))


def main():
    families = get_selected_families()
    if not families:
        forms.alert(_t("no_family_instance"), exitscript=True)
    if not forms.alert(
        _t("confirm"),
        sub_msg="\n".join(family.Name for family in families),
        cancel=True,
        yes=True,
    ):
        script.exit()

    rows = []
    with revit.TransactionGroup(_t("transaction")):
        for family in families:
            rows.append(
                [
                    escape_for_output(family.Name),
                    escape_for_output(family.FamilyCategory.Name),
                    convert(family),
                ]
            )
    output.print_table(
        rows,
        title=_t("report_title"),
        columns=[_t("column_family"), _t("column_category"), _t("column_result")],
    )


if __name__ == "__main__":
    main()
