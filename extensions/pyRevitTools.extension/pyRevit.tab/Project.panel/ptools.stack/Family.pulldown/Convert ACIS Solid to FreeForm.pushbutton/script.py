# -*- coding: utf-8 -*-
"""Create FreeForm elements from the solids of the selected imported ACIS (SAT) geometry.

FreeForm elements can be turned into voids, take materials and expose shape
handles, which an imported solid does not. The imported elements are kept.

Copyright (c) 2019 Frederic Beaupere
github.com/hdm-dt-fb
"""

from pyrevit import forms, script
from pyrevit import revit, DB
from pyrevit.coreutils import applocales

RESOURCES = script.get_bundle_file("resources.xaml")
ACIS_CLASSES = (DB.DirectShape, DB.ImportInstance)


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


def get_solids(element):
    return [
        geometry
        for geometry in revit.query.get_geometry(element) or []
        if isinstance(geometry, DB.Solid) and geometry.Volume > 0.0
    ]


def main():
    forms.check_familydoc(exitscript=True)
    selection = revit.get_selection()
    if not all(isinstance(element, ACIS_CLASSES) for element in selection):
        forms.alert(_t("not_acis"), exitscript=True)

    solids = [solid for element in selection for solid in get_solids(element)]
    if not solids:
        forms.alert(_t("no_solids"), exitscript=True)

    with revit.Transaction(_t("transaction")):
        for solid in solids:
            DB.FreeFormElement.Create(revit.doc, solid)


if __name__ == "__main__":
    main()
