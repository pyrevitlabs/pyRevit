"""Cycle family types."""

# pylint: disable=E0401
from pyrevit import forms, script
from pyrevit import revit
from pyrevit.coreutils import applocales

RESOURCES = script.get_bundle_file("resources.xaml")


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


family_manager = revit.doc.FamilyManager
current_type = family_manager.CurrentType
if not current_type:
    forms.alert(_t("no_types"), exitscript=True)

family_types = sorted(family_manager.Types, key=lambda family_type: family_type.Name)
type_names = [family_type.Name for family_type in family_types]
next_type = family_types[(type_names.index(current_type.Name) + 1) % len(family_types)]

with revit.Transaction(_t("transaction_name")):
    family_manager.CurrentType = next_type
    revit.ui.set_statusbar_text(next_type.Name)
