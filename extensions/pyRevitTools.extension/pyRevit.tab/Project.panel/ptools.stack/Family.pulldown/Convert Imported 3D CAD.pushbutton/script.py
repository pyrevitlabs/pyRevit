# -*- coding: utf-8 -*-
"""Convert the solids and meshes of an imported CAD instance to FreeForm and DirectShape elements."""

from pyrevit import forms, script
from pyrevit import revit, DB
from pyrevit.coreutils import applocales
from pyrevit.framework import to_clr_list

logger = script.get_logger()

RESOURCES = script.get_bundle_file("resources.xaml")
DIRECTSHAPE_APPLICATION_ID = "B39107C3-A1D7-47F4-A5A1-532DDF6EDB5D"


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


def get_cad_import():
    selection = revit.get_selection()
    if not selection:
        cad_import = revit.pick_element(_t("pick_prompt"))
        if not cad_import:
            script.exit()
        if not isinstance(cad_import, DB.ImportInstance):
            forms.alert(_t("not_cad_import"), exitscript=True)
        return cad_import

    cad_imports = [
        element for element in selection if isinstance(element, DB.ImportInstance)
    ]
    if not cad_imports:
        forms.alert(_t("no_cad_import_selected"), exitscript=True)
    if len(cad_imports) > 1:
        forms.alert(_t("multiple_cad_imports"))
    return cad_imports[0]


def get_symbol_geometry(cad_import):
    geometry_objects = []
    for geometry in cad_import.get_Geometry(DB.Options()):
        logger.debug(geometry)
        if isinstance(geometry, DB.GeometryInstance):
            geometry_objects.extend(geometry.GetSymbolGeometry())
    return geometry_objects


def build_mesh_shape(mesh, transform):
    builder = DB.TessellatedShapeBuilder()
    builder.OpenConnectedFaceSet(False)
    for index in range(mesh.NumTriangles):
        triangle = mesh.Triangle[index]
        points = [transform.OfPoint(triangle.Vertex[corner]) for corner in range(3)]
        builder.AddFace(
            DB.TessellatedFace(
                to_clr_list(DB.XYZ, points), DB.ElementId.InvalidElementId
            )
        )
    builder.CloseConnectedFaceSet()
    builder.Target = DB.TessellatedShapeBuilderTarget.AnyGeometry
    builder.Fallback = DB.TessellatedShapeBuilderFallback.Mesh
    builder.Build()
    return builder.GetBuildResult().GetGeometricalObjects()


def create_direct_shape(shape, category_id, name):
    direct_shape = DB.DirectShape.CreateElement(revit.doc, category_id)
    direct_shape.ApplicationId = DIRECTSHAPE_APPLICATION_ID
    direct_shape.ApplicationDataId = ""
    direct_shape.SetShape(shape)
    direct_shape.Name = name


def main():
    forms.check_familydoc(exitscript=True)
    cad_import = get_cad_import()
    cad_transform = cad_import.GetTransform()
    cad_name = revit.query.get_name(revit.doc.GetElement(cad_import.GetTypeId()))
    family_category_id = revit.doc.OwnerFamily.FamilyCategory.Id

    solid_count = 0
    mesh_count = 0
    with revit.Transaction(_t("transaction")):
        for geometry in get_symbol_geometry(cad_import):
            logger.debug(geometry)
            if isinstance(geometry, DB.Solid):
                # if hasattr(gel, 'Volume') and gel.Volume > 0.0:
                DB.FreeFormElement.Create(revit.doc, geometry)
                solid_count += 1
            elif isinstance(geometry, DB.Mesh):
                shape = build_mesh_shape(geometry, cad_transform)
                create_direct_shape(shape, family_category_id, cad_name)
                mesh_count += 1

    if not solid_count and not mesh_count:
        forms.alert(_t("nothing_converted"), exitscript=True)
    logger.info(
        "Converted {} solids and {} meshes from {}".format(
            solid_count, mesh_count, cad_name
        )
    )


if __name__ == "__main__":
    main()
