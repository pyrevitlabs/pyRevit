"""Database objects creation functions.

The model, view and drawing helpers accept points as ``DB.XYZ`` or
``(x, y[, z])`` tuples, and lengths as feet or as strings that
``units.parse_length`` reads, such as ``32'-6"`` or ``900mm``.

Note:
    Every helper that changes the document must be called inside a
    transaction.
"""

import math
import sys

from pyrevit import HOST_APP, DOCS, PyRevitException
from pyrevit import framework
from pyrevit import automation
from pyrevit.framework import clr
from pyrevit import coreutils
from pyrevit.coreutils.logger import get_logger
from pyrevit import DB
from pyrevit.revit.db import query
from pyrevit.revit import units
from pyrevit.compat import IRONPY, get_elementid_value_func

# pylint: disable=W0703,C0302,C0103
mlogger = get_logger(__name__)


# value evaluators for (str, numeric) values
PARAM_VALUE_EVALUATORS = {
    "startswith": (DB.FilterStringBeginsWith, DB.FilterStringBeginsWith),
    "contains": (DB.FilterStringContains, DB.FilterStringContains),
    "endswith": (DB.FilterStringEndsWith, DB.FilterStringEndsWith),
    "==": (DB.FilterStringEquals, DB.FilterNumericEquals),
    ">": (DB.FilterStringGreater, DB.FilterNumericGreater),
    ">=": (DB.FilterStringGreaterOrEqual, DB.FilterNumericGreaterOrEqual),
    "<": (DB.FilterStringLess, DB.FilterNumericLess),
    "<=": (DB.FilterStringLessOrEqual, DB.FilterNumericLessOrEqual),
}


class FamilyLoaderOptionsHandler(DB.IFamilyLoadOptions):
    """Family loader options handler."""

    # pythonnet requires a namespace to bake .NET interface implementations
    __namespace__ = "PyRevitLabs.Python"

    def __init__(self, overwriteParameterValues=True):
        self._overwriteParameterValues = overwriteParameterValues

    def OnFamilyFound(self, familyInUse, overwriteParameterValues):  # pylint: disable=W0613
        """A method called when the family was found in the target document.

        The interface declares ref parameters: IronPython passes a
        StrongBox to mutate; pythonnet expects the updated values returned
        in a tuple after the return value.
        """
        if IRONPY:
            overwriteParameterValues.Value = self._overwriteParameterValues
            return True
        return (True, self._overwriteParameterValues)

    def OnSharedFamilyFound(
        self,
        sharedFamily,  # pylint: disable=W0613
        familyInUse,  # pylint: disable=W0613
        source,  # pylint: disable=W0613
        overwriteParameterValues,
    ):  # pylint: disable=W0613
        if IRONPY:
            source.Value = DB.FamilySource.Family
            overwriteParameterValues.Value = self._overwriteParameterValues
            return True
        return (True, DB.FamilySource.Family, self._overwriteParameterValues)


class CopyUseDestination(DB.IDuplicateTypeNamesHandler):
    """Handle copy and paste errors."""

    __namespace__ = "pyrevit.revit.db.create"

    def OnDuplicateTypeNamesFound(self, args):  # pylint: disable=unused-argument
        """Use destination model types if duplicate."""
        return DB.DuplicateTypeAction.UseDestinationTypes


def create_param_from_definition(
    param_def,
    category_list,
    builtin_param_group,
    type_param=False,
    allow_vary_betwen_groups=False,  # pylint: disable=unused-argument
    doc=None,
):
    doc = doc or DOCS.doc
    # verify and create category set
    if category_list:
        category_set = query.get_category_set(category_list, doc=doc)
    else:
        category_set = query.get_all_category_set(doc=doc)

    if not category_set:
        raise PyRevitException("Can not create category set.")

    # create binding
    if type_param:
        new_binding = HOST_APP.app.Create.NewTypeBinding(category_set)
    else:
        new_binding = HOST_APP.app.Create.NewInstanceBinding(category_set)

    # FIXME: set allow_vary_betwen_groups
    # param_def.SetAllowVaryBetweenGroups(doc, allow_vary_betwen_groups)
    # insert the binding
    doc.ParameterBindings.Insert(param_def, new_binding, builtin_param_group)
    return True


def create_shared_param(
    param_id_or_name,
    category_list,
    builtin_param_group,
    type_param=False,
    allow_vary_betwen_groups=False,
    doc=None,
):
    doc = doc or DOCS.doc
    # get define shared parameters
    # this is where we grab the ExternalDefinition for the parameter
    msp_list = query.get_defined_sharedparams()
    param_def = None
    for msp in msp_list:
        if msp == param_id_or_name:
            param_def = msp.param_def
    if not param_def:
        raise PyRevitException("Can not find shared parameter.")

    # now create the binding for this definition
    return create_param_from_definition(
        param_def,
        category_list,
        builtin_param_group=builtin_param_group,
        type_param=type_param,
        allow_vary_betwen_groups=allow_vary_betwen_groups,
        doc=doc,
    )


# def create_project_parameter(param_name,
#                              param_type,
#                              category_list,
#                              builtin_param_group,
#                              type_param=False,
#                              allow_vary_betwen_groups=False,
#                              doc=None):
#     doc = doc or DOCS.doc
#     # setup the stupid hacky way to create the project parameter
#     # https://forums.autodesk.com/t5/revit-api-forum/create-project-parameter-not-shared-parameter/td-p/5150182
#     # record the existing shared param file
#     existing_spfile = HOST_APP.app.SharedParametersFilename
#     # go thru creating a temp param file, creating the ext definition
#     temp_spfile = appdata.get_instance_data_file('newpparam')
#     coreutils.touch(temp_spfile)
#     HOST_APP.app.SharedParametersFilename = temp_spfile
#     # create param definition
#     edco = DB.ExternalDefinitionCreationOptions(param_name, param_type)
#     temp_groups = HOST_APP.app.OpenSharedParameterFile().Groups
#     temp_group = temp_groups.Create("ProjectParams")
#     param_def = temp_group.Definitions.Create(edco)
#     # reset shared param file to original
#     HOST_APP.app.SharedParametersFilename = existing_spfile
#     appdata.garbage_data_file(temp_spfile)

#     # now create the binding for this definition
#     return create_param_from_definition(
#         param_def,
#         category_list,
#         builtin_param_group=builtin_param_group,
#         type_param=type_param,
#         allow_vary_betwen_groups=allow_vary_betwen_groups,
#         doc=doc)


def create_new_project(template=None, imperial=True):
    if template:
        return HOST_APP.app.NewProjectDocument(template)
    else:
        units = DB.UnitSystem.Imperial if imperial else DB.UnitSystem.Metric
        return HOST_APP.app.NewProjectDocument(units)


def _find_revision_numbering_sequence(doc, number_type):
    if HOST_APP.is_older_than(2023):
        return None
    if number_type == coreutils.get_enum_none(DB.RevisionNumberType):
        return DB.ElementId.InvalidElementId
    for sequence in DB.FilteredElementCollector(doc).OfClass(
        DB.RevisionNumberingSequence
    ):
        if sequence.NumberType == number_type:
            return sequence.Id
    raise PyRevitException(
        "The document has no {} revision numbering sequence.".format(number_type)
    )


def _set_revision_number_type(revision, number_type, sequence_id):
    if HOST_APP.is_older_than(2023):
        revision.NumberType = number_type
        return
    revision.RevisionNumberingSequenceId = sequence_id


def create_revision(
    description=None, by=None, to=None, date=None, alphanum=False, nonum=False, doc=None
):
    """Create a revision.

    Note:
        On Revit 2023+, numbering comes from a RevisionNumberingSequence, so
        ``alphanum`` assigns the document's first alphanumeric sequence and
        ``nonum`` clears the sequence.

    Raises:
        PyRevitException: ``alphanum`` is set on Revit 2023+ and the document
            has no alphanumeric numbering sequence.
    """
    doc = doc or DOCS.doc
    number_type = None
    if alphanum:
        number_type = DB.RevisionNumberType.Alphanumeric
    if nonum:
        number_type = coreutils.get_enum_none(DB.RevisionNumberType)
    sequence_id = (
        _find_revision_numbering_sequence(doc, number_type)
        if number_type is not None
        else None
    )
    new_rev = DB.Revision.Create(doc)
    new_rev.Description = description
    new_rev.IssuedBy = by or ""
    new_rev.IssuedTo = to or ""
    if number_type is not None:
        _set_revision_number_type(new_rev, number_type, sequence_id)
    new_rev.RevisionDate = date or ""
    return new_rev


def copy_elements(element_ids, src_doc, dest_doc, return_ids=False):
    cp_options = DB.CopyPasteOptions()
    cp_options.SetDuplicateTypeNamesHandler(CopyUseDestination())

    if element_ids:
        copied_ids = DB.ElementTransformUtils.CopyElements(
            src_doc,
            framework.to_clr_list(DB.ElementId, element_ids),
            dest_doc,
            None,
            cp_options,
        )

    if return_ids:
        return copied_ids
    return True


def copy_revisions(revisions, src_doc, dest_doc):
    if revisions is None:
        all_src_revs = query.get_revisions(doc=src_doc)
    else:
        all_src_revs = revisions

    for src_rev in all_src_revs:
        # get an updated list of revisions
        if any(
            [
                query.compare_revisions(x, src_rev)
                for x in query.get_revisions(doc=dest_doc)
            ]
        ):
            mlogger.debug(
                "Revision already exists: %s %s",
                src_rev.RevisionDate,
                src_rev.Description,
            )
        else:
            mlogger.debug(
                "Creating revision: %s %s", src_rev.RevisionDate, src_rev.Description
            )
            create_revision(
                description=src_rev.Description,
                by=src_rev.IssuedBy,
                to=src_rev.IssuedTo,
                date=src_rev.RevisionDate,
                doc=dest_doc,
            )


def copy_all_revisions(src_doc, dest_doc):
    copy_revisions(None, src_doc=src_doc, dest_doc=dest_doc)


def copy_viewtemplates(viewtemplates, src_doc, dest_doc):
    if viewtemplates is None:
        all_viewtemplates = query.get_all_view_templates(doc=src_doc)
    else:
        all_viewtemplates = viewtemplates

    vtemp_ids = [x.Id for x in all_viewtemplates]
    copy_elements(vtemp_ids, src_doc=src_doc, dest_doc=dest_doc)


def create_sheet(
    sheet_num, sheet_name, titleblock_id=DB.ElementId.InvalidElementId, doc=None
):
    """Create a sheet with a number and a name.

    Must run inside a transaction. Raises if the sheet number is already used.

    Args:
        sheet_num (str): sheet number, unique in the document.
        sheet_name (str): sheet name.
        titleblock_id (DB.ElementId): title block type id; the default
            creates a sheet without a title block.
        doc (DB.Document): target document; defaults to the active one.

    Returns:
        DB.ViewSheet: the new sheet.
    """
    doc = doc or DOCS.doc
    mlogger.debug("Creating sheet: %s - %s", sheet_num, sheet_name)
    mlogger.debug("Titleblock id is: %s", titleblock_id)
    newsheet = DB.ViewSheet.Create(doc, titleblock_id)
    newsheet.Name = sheet_name
    newsheet.SheetNumber = sheet_num
    return newsheet


def create_3d_view(view_name, isometric=True, doc=None):
    doc = doc or DOCS.doc
    nview = query.get_view_by_name(view_name, doc=doc)
    if not nview:
        default_3dview_type = doc.GetDefaultElementTypeId(
            DB.ElementTypeGroup.ViewType3D
        )
        if isometric:
            nview = DB.View3D.CreateIsometric(doc, default_3dview_type)
        else:
            nview = DB.View3D.CreatePerspective(doc, default_3dview_type)

    nview.Name = view_name

    nview.CropBoxActive = False
    nview.CropBoxVisible = False
    if nview.CanToggleBetweenPerspectiveAndIsometric():
        if isometric:
            nview.ToggleToIsometric()
        else:
            nview.ToggleToPerspective()
    return nview


def create_revision_sheetset(
    revisions, name_format="Revision {}", match_any=True, doc=None
):
    doc = doc or DOCS.doc
    # get printed printmanager
    printmanager = doc.PrintManager
    printmanager.PrintRange = DB.PrintRange.Select
    viewsheetsetting = printmanager.ViewSheetSetting

    # collect data
    sheetsnotsorted = (
        DB.FilteredElementCollector(doc)
        .OfCategory(DB.BuiltInCategory.OST_Sheets)
        .WhereElementIsNotElementType()
        .ToElements()
    )

    sheets = sorted(sheetsnotsorted, key=lambda x: x.SheetNumber)
    viewsheetsets = (
        DB.FilteredElementCollector(doc)
        .OfClass(DB.ViewSheetSet)
        .WhereElementIsNotElementType()
        .ToElements()
    )

    allviewsheetsets = {vss.Name: vss for vss in viewsheetsets}
    revnums = [str(query.get_rev_number(x)) for x in revisions]
    sheetsetname = name_format.format(", ".join(revnums))

    # find revised sheets
    myviewset = DB.ViewSet()
    check_func = any if match_any else all
    get_elementid_value = get_elementid_value_func()
    for sheet in sheets:
        revs = sheet.GetAllRevisionIds()
        sheet_revids = [get_elementid_value(x) for x in revs]
        if check_func([get_elementid_value(x.Id) in sheet_revids for x in revisions]):
            myviewset.Insert(sheet)
    # needs transaction
    # delete existing sheet set if any
    # create new sheet set
    if sheetsetname in allviewsheetsets.keys():
        viewsheetsetting.CurrentViewSheetSet = allviewsheetsets[sheetsetname]
        viewsheetsetting.Delete()

    viewsheetsetting.CurrentViewSheetSet.Views = myviewset
    viewsheetsetting.SaveAs(sheetsetname)
    return myviewset


def _drain_finalizers_before_family_load():
    """Run pending .NET finalizers before a family load on Revit 2024 and older.

    Important:
        Call this immediately before every Revit family load. These releases
        discard posted messages while a family loads, so a finalizer that needs
        the UI thread to release a COM object then waits forever, and Revit
        freezes in its end-of-command garbage collection (pyRevit #4391).
    """
    if HOST_APP.is_older_than(2025):
        framework.System.GC.Collect()
        framework.System.GC.WaitForPendingFinalizers()


def load_family(family_file, doc=None):
    """Loads Family from specified file.

    Args:
        family_file (str): Required. Fully qualified filename of the Family file, usually ending in .rfa.
        doc (DB.Document): Optional. If not specified DOCS.doc used.

    Returns:
        list[DB.FamilySymbol]: list of all Family symbols. Returns symbols whether the family
        was just loaded or already existed in the document. Returns empty list only if the
        family file cannot be loaded and the family is not found in the document.

    WARNING! This function MUST be used within a transaction!

    Important:
        A non-empty list does not prove Revit loaded the file; it can contain
        symbols from a matching family already in the document. Call
        :func:`load_family_with_result` when the direct Revit load result is
        required.

    Example:
        from pyrevit.revit.db import create, transaction

        family_path = r"C:\\Families\\MyFamily.rfa"
        with transaction.Transaction('Load Family'):
            symbols = create.load_family(family_path)
            if symbols:
                print("Found {} symbol(s)".format(len(symbols)))
                for symbol in symbols:
                    print("  - {}".format(symbol.Family.Name))
            else:
                print("Family file not found or failed to load")

    """
    _, fam_symbols = load_family_with_result(family_file, doc=doc)
    return fam_symbols


def load_family_with_result(family_file, doc=None):
    """Load a family and return Revit's result with its available symbols.

    Args:
        family_file (str): Fully qualified path to the family file.
        doc (DB.Document): Target document. Defaults to the active document.

    Returns:
        tuple[bool, list[DB.FamilySymbol]]: The direct Revit load result and
        symbols from the loaded or matching existing family.

    Important:
        A false result can still include symbols when Revit refuses the file
        because a matching family is already present. Callers that report an
        overwrite must use the boolean result rather than symbol-list truthiness.
    """
    doc = doc or DOCS.doc
    mlogger.debug("Loading family from: %s", family_file)

    fam_symbols = []
    _drain_finalizers_before_family_load()
    # LoadFamily's out-param needs engine-specific marshaling: an explicit
    # clr.Reference under IronPython, a return tuple under pythonnet
    if IRONPY:
        ret_ref = clr.Reference[DB.Family]()
        loaded = doc.LoadFamily(family_file, FamilyLoaderOptionsHandler(), ret_ref)
        fam = ret_ref.Value
    else:
        loaded, fam = doc.LoadFamily(family_file, FamilyLoaderOptionsHandler(), None)

    if not loaded:
        # Family may already be loaded - check if the out-param has it
        if fam:
            mlogger.debug(
                "Family already loaded, retrieving symbols from document: %s",
                family_file,
            )
        else:
            # Try to find existing family by name from file path
            family_name = coreutils.get_file_name(family_file)
            mlogger.debug(
                "Family may already be loaded, attempting to retrieve by name: %s",
                family_name,
            )
            existing_families = query.get_family(family_name, doc=doc)
            if existing_families:
                # get_family returns FamilySymbol elements, which is what we need
                return False, list(existing_families)
            mlogger.debug(
                "Cannot load Family from file=%s and family not found in document.",
                family_file,
            )
            return False, fam_symbols

    # Collect symbols from the family
    for fam_symbol_id in fam.GetFamilySymbolIds():
        fam_symbol = doc.GetElement(fam_symbol_id)
        if fam_symbol:
            fam_symbols.append(fam_symbol)
    return bool(loaded), fam_symbols


def load_family_symbol(family_file, symbol_name, doc=None):
    """Load one family symbol through the engine-specific out-param bridge.

    Args:
        family_file (str): Fully qualified path to the family file.
        symbol_name (str): Family type name to load.
        doc (DB.Document): Target document. Defaults to the active document.

    Returns:
        bool: True when Revit loads the requested symbol.

    Important:
        The caller must have an open Revit transaction.
    """
    doc = doc or DOCS.doc
    load_options = FamilyLoaderOptionsHandler()
    _drain_finalizers_before_family_load()
    if IRONPY:
        symbol_ref = clr.Reference[DB.FamilySymbol]()
        return doc.LoadFamilySymbol(family_file, symbol_name, load_options, symbol_ref)
    loaded, _ = doc.LoadFamilySymbol(family_file, symbol_name, load_options, None)
    return loaded


def enable_worksharing(
    levels_workset_name="Shared Levels and Grids",
    default_workset_name="Workset1",
    doc=None,
):
    doc = doc or DOCS.doc
    if not doc.IsWorkshared:
        if doc.CanEnableWorksharing:
            doc.EnableWorksharing(levels_workset_name, default_workset_name)
        else:
            raise PyRevitException(
                "Worksharing can not be enabled. (CanEnableWorksharing is False)"
            )


def create_workset(workset_name, doc=None):
    doc = doc or DOCS.doc
    if not doc.IsWorkshared:
        raise PyRevitException("Document is not workshared.")

    return DB.Workset.Create(doc, workset_name)


def create_filledregion(filledregion_name, fillpattern_element, doc=None):
    doc = doc or DOCS.doc
    filledregion_types = DB.FilteredElementCollector(doc).OfClass(DB.FilledRegionType)
    for filledregion_type in filledregion_types:
        if query.get_name(filledregion_type) == filledregion_name:
            raise PyRevitException(
                'Filled Region matching "{}" already exists.'.format(filledregion_name)
            )
    source_filledregion = filledregion_types.FirstElement()
    new_filledregion = source_filledregion.Duplicate(filledregion_name)
    new_filledregion.ForegroundPatternId = fillpattern_element.Id
    return new_filledregion


def create_text_type(
    name,
    font_name=None,
    font_size=0.01042,
    tab_size=0.02084,
    bold=False,
    italic=False,
    underline=False,
    width_factor=1.0,
    doc=None,
):
    doc = doc or DOCS.doc
    tnote_typeid = doc.GetDefaultElementTypeId(DB.ElementTypeGroup.TextNoteType)
    tnote_type = doc.GetElement(tnote_typeid)
    spec_tnote_type = tnote_type.Duplicate(name)
    if font_name:
        spec_tnote_type.get_Parameter(DB.BuiltInParameter.TEXT_FONT).Set(font_name)
    spec_tnote_type.get_Parameter(DB.BuiltInParameter.TEXT_SIZE).Set(font_size)
    spec_tnote_type.get_Parameter(DB.BuiltInParameter.TEXT_TAB_SIZE).Set(tab_size)
    spec_tnote_type.get_Parameter(DB.BuiltInParameter.TEXT_STYLE_BOLD).Set(
        1 if bold else 0
    )
    spec_tnote_type.get_Parameter(DB.BuiltInParameter.TEXT_STYLE_ITALIC).Set(
        1 if italic else 0
    )
    spec_tnote_type.get_Parameter(DB.BuiltInParameter.TEXT_STYLE_UNDERLINE).Set(
        1 if underline else 0
    )
    spec_tnote_type.get_Parameter(DB.BuiltInParameter.TEXT_WIDTH_SCALE).Set(
        width_factor
    )
    return spec_tnote_type


def create_param_value_filter(
    filter_name,
    param_id,
    param_values,
    evaluator,
    match_any=True,
    case_sensitive=False,
    exclude=False,
    category_list=None,
    doc=None,
):
    doc = doc or DOCS.doc

    rules = None
    param_prov = DB.ParameterValueProvider(param_id)

    # decide how to combine the rules
    logical_merge = DB.LogicalOrFilter if match_any else DB.LogicalAndFilter

    # create the rule set
    get_elementid_value = get_elementid_value_func()
    for pvalue in param_values:
        # grab the evaluator
        param_eval = PARAM_VALUE_EVALUATORS.get(evaluator, None)
        if not param_eval:
            raise PyRevitException("Unknown evaluator")

        # if value is str, eval is expected to be str
        str_eval, num_eval = param_eval
        if isinstance(pvalue, str):
            if HOST_APP.is_newer_than(2022):
                rule = DB.FilterStringRule(param_prov, str_eval(), pvalue)
            else:
                rule = DB.FilterStringRule(
                    param_prov, str_eval(), pvalue, case_sensitive
                )
        # if num_eval is for str, e.g. "contains", or "startswith"
        # convert numeric values to str
        elif isinstance(num_eval, DB.FilterStringRuleEvaluator):
            if isinstance(pvalue, (int, float)):
                if HOST_APP.is_newer_than(2022):
                    rule = DB.FilterStringRule(param_prov, num_eval(), str(pvalue))
                else:
                    rule = DB.FilterStringRule(
                        param_prov, num_eval(), str(pvalue), False
                    )
            elif isinstance(pvalue, DB.ElementId):
                p_id = str(get_elementid_value(pvalue))
                if HOST_APP.is_newer_than(2022):
                    rule = DB.FilterStringRule(param_prov, num_eval(), p_id)
                else:
                    rule = DB.FilterStringRule(param_prov, num_eval(), p_id, False)
        # if value is int, eval is expected to be numeric
        elif isinstance(pvalue, int):
            rule = DB.FilterIntegerRule(param_prov, num_eval(), pvalue)
        # if value is float, eval is expected to be numeric
        elif isinstance(pvalue, float):
            rule = DB.FilterDoubleRule(
                param_prov, num_eval(), pvalue, sys.float_info.epsilon
            )
        # if value is element id, eval is expected to be numeric
        elif isinstance(pvalue, DB.ElementId):
            rule = DB.FilterElementIdRule(param_prov, num_eval(), pvalue)
        if exclude:
            rule = DB.FilterInverseRule(rule)

        if rules:
            rules = logical_merge(rules, DB.ElementParameterFilter(rule))
        else:
            rules = DB.ElementParameterFilter(rule)

    # collect applicable categories
    if category_list:
        category_set = query.get_category_set(category_list, doc=doc)
    else:
        category_set = query.get_all_category_set(doc=doc)

    # filter the applicable categories
    filter_cats = []
    for cat in category_set:
        if DB.ParameterFilterElement.AllRuleParametersApplicable(
            doc, framework.to_clr_list(DB.ElementId, [cat.Id]), rules
        ):
            filter_cats.append(cat.Id)

    # create filter
    return DB.ParameterFilterElement.Create(
        doc, filter_name, framework.to_clr_list(DB.ElementId, filter_cats), rules
    )


ELEVATION_SIDES = {
    "south": (0.0, -1.0),
    "north": (0.0, 1.0),
    "east": (1.0, 0.0),
    "west": (-1.0, 0.0),
}

_PLAN_VIEW_FAMILIES = {
    "floor": DB.ViewFamily.FloorPlan,
    "ceiling": DB.ViewFamily.CeilingPlan,
    "structural": DB.ViewFamily.StructuralPlan,
}


@automation.operation(
    "pyrevit.geometry.point",
    PlainEnglish="Convert a point tuple with drawing units to a Revit XYZ point.",
    mode="pure",
    context="none",
)
def to_xyz(point, z=None):
    """Return a DB.XYZ from an XYZ or an (x, y[, z]) tuple.

    Args:
        point (DB.XYZ | tuple): point; tuple values may be length strings.
        z (float, optional): elevation that replaces the point's own Z.

    Returns:
        (DB.XYZ): the point.
    """
    if isinstance(point, DB.XYZ):
        return point if z is None else DB.XYZ(point.X, point.Y, z)
    values = [units.parse_length(value) for value in point]
    own_z = values[2] if len(values) > 2 else 0.0
    return DB.XYZ(values[0], values[1], own_z if z is None else z)


@automation.operation(
    "pyrevit.geometry.rectangle",
    PlainEnglish="Create counter-clockwise rectangle corners from opposite drawing points.",
    mode="pure",
    context="none",
    inputs=("x1: scalar", "y1: scalar", "x2: scalar", "y2: scalar"),
)
def rectangle_points(x1, y1, x2, y2):
    """Return the corners of an axis-aligned rectangle, counter-clockwise.

    The two points may be any pair of opposite corners; the corners are
    returned from the south-west one. Edge 0 is the south edge, edge 1 the
    east, edge 2 the north and edge 3 the west; the roof functions refer to
    edges by index.
    """
    x1, y1, x2, y2 = [units.parse_length(v) for v in (x1, y1, x2, y2)]
    west, east = min(x1, x2), max(x1, x2)
    south, north = min(y1, y2), max(y1, y2)
    return [(west, south), (east, south), (east, north), (west, north)]


def _point_pairs(points, closed):
    points = list(points)
    count = len(points) if closed else len(points) - 1
    return [(points[i], points[(i + 1) % len(points)]) for i in range(count)]


@automation.operation(
    "pyrevit.geometry.curve-loop",
    PlainEnglish="Create a closed Revit curve loop from drawing points.",
    mode="pure",
    context="none",
)
def create_curve_loop(points, z=0.0):
    """Return a closed DB.CurveLoop of lines through ``points`` at elevation ``z``.

    With ``z`` None, each DB.XYZ point keeps its own Z.
    """
    loop = DB.CurveLoop()
    for start, end in _point_pairs(points, closed=True):
        loop.Append(DB.Line.CreateBound(to_xyz(start, z), to_xyz(end, z)))
    return loop


@automation.operation(
    "pyrevit.geometry.curve-array",
    PlainEnglish="Create Revit line curves from drawing points.",
    mode="pure",
    context="none",
)
def create_curve_array(points, z=0.0, closed=True):
    """Return a DB.CurveArray of lines through ``points`` at elevation ``z``."""
    curves = DB.CurveArray()
    for start, end in _point_pairs(points, closed):
        curves.Append(DB.Line.CreateBound(to_xyz(start, z), to_xyz(end, z)))
    return curves


def _require_transaction(doc, action):
    if not doc.IsModifiable:
        raise PyRevitException(
            "To {}, start a transaction first "
            "(with revit.Transaction('name'): ...).".format(action)
        )


def _activate(symbol, doc):
    if not symbol.IsActive:
        symbol.Activate()
        doc.Regenerate()
    return symbol


@automation.operation(
    "pyrevit.walls.create",
    PlainEnglish="Create a straight wall using a wall type, level and endpoints.",
    mode="modify",
    effects=("model.write",),
    transaction="caller",
    inputs=(
        "start: point",
        "end: point",
        "wall_type: string",
        "level: string?",
        "height: scalar?",
        "top_level: string?",
        "base_offset: scalar?",
        "structural: boolean?",
    ),
)
def create_wall(
    start,
    end,
    wall_type,
    level=None,
    height=10.0,
    top_level=None,
    base_offset=0.0,
    structural=False,
    doc=None,
):
    """Create a straight wall along its location line.

    Args:
        start (DB.XYZ | tuple): location line start (plan point).
        end (DB.XYZ | tuple): location line end.
        wall_type (DB.WallType | str): wall type or its name.
        level (DB.Level | str, optional): base level, defaults to the active
            plan's level or the lowest level.
        height (float | str, optional): unconnected height.
        top_level (DB.Level | str, optional): make the top follow this level
            instead of an unconnected height.
        base_offset (float | str, optional): offset from the base level.
        structural (bool, optional): structural wall.
        doc (DB.Document, optional): document, defaults to the active one.

    Returns:
        (DB.Wall): the wall.

    Raises:
        PyRevitException: when no transaction is open, or a name doesn't
            match (the message lists the valid names).
    """
    doc = doc or DOCS.doc
    _require_transaction(doc, "create walls")
    level = query.find_level(level, doc=doc)
    wall_type = query.find_type(DB.WallType, wall_type, doc=doc)
    wall = DB.Wall.Create(
        doc,
        DB.Line.CreateBound(
            to_xyz(start, level.Elevation), to_xyz(end, level.Elevation)
        ),
        wall_type.Id,
        level.Id,
        units.parse_length(height),
        units.parse_length(base_offset),
        False,
        structural,
    )
    if top_level is not None:
        wall.get_Parameter(DB.BuiltInParameter.WALL_HEIGHT_TYPE).Set(
            query.find_level(top_level, doc=doc).Id
        )
    return wall


@automation.operation(
    "pyrevit.walls.create-polyline",
    PlainEnglish="Create walls along the segments of a polyline.",
    mode="modify",
    effects=("model.write",),
    transaction="caller",
    inputs=(
        "points: points",
        "wall_type: string",
        "level: string?",
        "height: scalar?",
        "closed: boolean?",
        "top_level: string?",
    ),
)
def create_walls(
    points, wall_type, level=None, height=10.0, closed=True, top_level=None, doc=None
):
    """Create walls along a polyline, one wall per pair of consecutive points.

    Args:
        points (list): plan points as DB.XYZ or (x, y) tuples.
        wall_type (DB.WallType | str): wall type or its name.
        level (DB.Level | str, optional): base level, defaults as in create_wall.
        height (float | str, optional): unconnected height.
        closed (bool, optional): also join the last point to the first.
        top_level (DB.Level | str, optional): make the tops follow this level.
        doc (DB.Document, optional): document, defaults to the active one.

    Returns:
        (list[DB.Wall]): walls, in the order of the points.
    """
    return [
        create_wall(start, end, wall_type, level, height, top_level, doc=doc)
        for start, end in _point_pairs(points, closed)
    ]


def create_profile_wall(
    profile_points, wall_type, level=None, structural=False, doc=None
):
    """Create a wall from a closed outline drawn in its vertical plane.

    For walls that aren't rectangles in elevation, such as gable ends,
    stepped parapets or walls under a sloped ceiling. The wall is native, so
    it keeps its type's layers and materials, joins, and hosts openings.

    Args:
        profile_points (list): (x, y, z) points of the outline, in order, not
            repeating the first; all in one vertical plane. The first two
            points should be the bottom edge.
        wall_type (DB.WallType | str): wall type or its name.
        level (DB.Level | str, optional): level the wall is associated with,
            defaults as in create_wall. Elevations in the points are absolute.
        structural (bool, optional): structural wall.
        doc (DB.Document, optional): document, defaults to the active one.

    Returns:
        (DB.Wall): the wall.

    Raises:
        PyRevitException: when the points aren't in one vertical plane.
    """
    doc = doc or DOCS.doc
    _require_transaction(doc, "create walls")
    level = query.find_level(level, doc=doc)
    wall_type = query.find_type(DB.WallType, wall_type, doc=doc)
    points = [to_xyz(point) for point in profile_points]
    if len(points) < 3:
        raise PyRevitException("A wall profile needs at least three points.")
    base = points[1] - points[0]
    if abs(base.Z) > 1e-6 or base.IsZeroLength():
        raise PyRevitException(
            "The first two profile points must be a horizontal bottom edge."
        )
    normal = base.Normalize().CrossProduct(DB.XYZ.BasisZ)
    if any(abs((point - points[0]).DotProduct(normal)) > 1e-6 for point in points):
        raise PyRevitException("All profile points must lie in one vertical plane.")
    curves = framework.List[DB.Curve]()
    for start, end in _point_pairs(points, closed=True):
        curves.Add(DB.Line.CreateBound(start, end))
    return DB.Wall.Create(doc, curves, wall_type.Id, level.Id, structural)


def create_gable_wall(
    start,
    end,
    wall_type,
    eave_height,
    pitch=None,
    ridge_height=None,
    level=None,
    doc=None,
):
    """Create a gable end wall: rectangular to the eave, triangular above it.

    Use it for the end walls under a gable roof on Revit versions where walls
    can't attach to roofs (update.attach_wall_tops), instead of filling the
    gable with DirectShape.

    Args:
        start (DB.XYZ | tuple): plan point at one eave end of the wall.
        end (DB.XYZ | tuple): plan point at the other eave end.
        wall_type (DB.WallType | str): wall type or its name.
        eave_height (float | str): height of the wall's two eave corners
            above the level.
        pitch (float | str, optional): roof pitch (``"8:12"``); the ridge is
            at the wall's midpoint, half its length times the pitch above the
            eave. Give this or ``ridge_height``.
        ridge_height (float | str, optional): height of the peak above the
            level, at the wall's midpoint.
        level (DB.Level | str, optional): base level, defaults as in create_wall.
        doc (DB.Document, optional): document, defaults to the active one.

    Returns:
        (DB.Wall): the wall.

    Note:
        The rake follows the roof's slope from the wall's own ends. A roof
        whose eave outline overhangs the wall sits higher over the wall by
        ``overhang * pitch``; add that to ``eave_height`` to close the gap.
    """
    doc = doc or DOCS.doc
    level = query.find_level(level, doc=doc)
    a, b = to_xyz(start, level.Elevation), to_xyz(end, level.Elevation)
    eave = level.Elevation + units.parse_length(eave_height)
    if ridge_height is not None:
        ridge = level.Elevation + units.parse_length(ridge_height)
    elif pitch is not None:
        ridge = eave + a.DistanceTo(b) / 2.0 * units.parse_slope(pitch)
    else:
        raise PyRevitException("Give the gable's pitch or its ridge_height.")
    middle = DB.XYZ((a.X + b.X) / 2.0, (a.Y + b.Y) / 2.0, ridge)
    return create_profile_wall(
        [a, b, DB.XYZ(b.X, b.Y, eave), middle, DB.XYZ(a.X, a.Y, eave)],
        wall_type,
        level,
        doc=doc,
    )


def create_floor(
    points, floor_type, level=None, offset=0.0, structural=False, doc=None
):
    """Create a floor on a closed outline.

    Args:
        points (list): outline plan points, in order, not repeating the first.
        floor_type (DB.FloorType | str): floor type or its name.
        level (DB.Level | str, optional): level, defaults as in create_wall.
        offset (float | str, optional): height above the level.
        structural (bool, optional): structural floor.
        doc (DB.Document, optional): document, defaults to the active one.

    Returns:
        (DB.Floor): the floor.
    """
    doc = doc or DOCS.doc
    _require_transaction(doc, "create floors")
    level = query.find_level(level, doc=doc)
    floor_type = query.find_type(DB.FloorType, floor_type, doc=doc)
    if hasattr(DB.Floor, "Create"):
        loops = framework.to_clr_list(
            DB.CurveLoop, [create_curve_loop(points, level.Elevation)]
        )
        floor = DB.Floor.Create(
            doc, loops, floor_type.Id, level.Id, bool(structural), None, 0.0
        )
    else:
        floor = doc.Create.NewFloor(
            create_curve_array(points, level.Elevation), floor_type, level, structural
        )
    if offset:
        floor.get_Parameter(DB.BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM).Set(
            units.parse_length(offset)
        )
    return floor


def create_ceiling(points, ceiling_type, level=None, offset=8.0, doc=None):
    """Create a ceiling on a closed outline (Revit 2022 and later).

    Args:
        points (list): outline plan points.
        ceiling_type (DB.CeilingType | str): ceiling type or its name.
        level (DB.Level | str, optional): level, defaults as in create_wall.
        offset (float | str, optional): height above the level.
        doc (DB.Document, optional): document, defaults to the active one.

    Returns:
        (DB.Ceiling): the ceiling.

    Raises:
        PyRevitException: on Revit 2021, which has no ceiling creation API.
    """
    if HOST_APP.is_older_than(2022):
        raise PyRevitException("Creating ceilings requires Revit 2022 or later.")
    doc = doc or DOCS.doc
    _require_transaction(doc, "create ceilings")
    level = query.find_level(level, doc=doc)
    ceiling_type = query.find_type(DB.CeilingType, ceiling_type, doc=doc)
    loops = framework.to_clr_list(
        DB.CurveLoop, [create_curve_loop(points, level.Elevation)]
    )
    ceiling = DB.Ceiling.Create(doc, loops, ceiling_type.Id, level.Id)
    ceiling.get_Parameter(DB.BuiltInParameter.CEILING_HEIGHTABOVELEVEL_PARAM).Set(
        units.parse_length(offset)
    )
    return ceiling


def _new_footprint_roof(footprint, level, roof_type, doc):
    method = doc.Create.GetType().GetMethod("NewFootPrintRoof")
    arguments = framework.Array[framework.System.Object](
        [footprint, level, roof_type, DB.ModelCurveArray()]
    )
    roof = method.Invoke(doc.Create, arguments)
    return roof, arguments[3]


def _nearest_edge(curve, edges):
    start, end = curve.GetEndPoint(0), curve.GetEndPoint(1)

    def distance(p, q):
        return ((p.X - q.X) ** 2 + (p.Y - q.Y) ** 2) ** 0.5

    best, best_distance = None, None
    for index, (a, b) in enumerate(edges):
        a, b = to_xyz(a), to_xyz(b)
        gap = min(
            distance(start, a) + distance(end, b), distance(start, b) + distance(end, a)
        )
        if best_distance is None or gap < best_distance:
            best, best_distance = index, gap
    return best


def create_footprint_roof(
    points, roof_type, level=None, slopes=None, offset=0.0, doc=None
):
    """Create a footprint roof with slopes on chosen edges.

    Args:
        points (list): eave outline plan points, overhangs included.
        roof_type (DB.RoofType | str): roof type or its name.
        level (DB.Level | str, optional): level, defaults as in create_wall.
        slopes (dict, optional): edge index to pitch, where edge ``i`` runs
            from ``points[i]`` to ``points[i + 1]``. A pitch is anything
            units.parse_slope reads (``"8:12"``, ``"30deg"``, rise/run).
            Edges not listed don't define a slope.
        offset (float | str, optional): eave height above the level.
        doc (DB.Document, optional): document, defaults to the active one.

    Returns:
        (tuple[DB.FootPrintRoof, list[DB.ModelCurve]]): the roof and the
        model curve of each footprint edge.

    Note:
        Calls NewFootPrintRoof through reflection with a pre-filled
        argument array, because IronPython 3.4 passes null for its out
        parameter and Revit rejects null.
    """
    doc = doc or DOCS.doc
    _require_transaction(doc, "create roofs")
    level = query.find_level(level, doc=doc)
    roof_type = query.find_type(DB.RoofType, roof_type, doc=doc)
    footprint = create_curve_array(points, level.Elevation)
    roof, model_curves = _new_footprint_roof(footprint, level, roof_type, doc)
    if offset:
        roof.get_Parameter(DB.BuiltInParameter.ROOF_LEVEL_OFFSET_PARAM).Set(
            units.parse_length(offset)
        )
    edges = _point_pairs(points, closed=True)
    slopes = slopes or {}
    for model_curve in model_curves:
        pitch = slopes.get(_nearest_edge(model_curve.GeometryCurve, edges))
        roof.set_DefinesSlope(model_curve, pitch is not None)
        if pitch is not None:
            roof.set_SlopeAngle(model_curve, units.parse_slope(pitch))
    doc.Regenerate()
    return roof, list(model_curves)


def _check_roof_rise(roof, level, offset, expected_rise, doc):
    base = query.find_level(level, doc=doc).Elevation + units.parse_length(offset)
    measured = roof.get_BoundingBox(None).Max.Z - base
    if measured < expected_rise * 0.8 - 0.5 or measured > expected_rise * 1.25 + 2.5:
        raise PyRevitException(
            "Roof rise is {:.2f} ft but the pitch and span give {:.2f} ft: the "
            "slopes are on the wrong edges or the pitch is wrong.".format(
                measured, expected_rise
            )
        )


def create_gable_roof(
    x1, y1, x2, y2, roof_type, pitch, ridge="x", level=None, offset=0.0, doc=None
):
    """Create a rectangular gable roof and check its rise.

    Args:
        x1 (float | str): eave outline corner X, overhangs included.
        y1 (float | str): eave outline corner Y.
        x2 (float | str): opposite corner X.
        y2 (float | str): opposite corner Y.
        roof_type (DB.RoofType | str): roof type or its name.
        pitch (float | str): ``"8:12"``, ``"30deg"`` or rise/run.
        ridge (str, optional): ``"x"`` runs the ridge along X (the edges
            parallel to X are the eaves), ``"y"`` along Y.
        level (DB.Level | str, optional): level, defaults as in create_wall.
        offset (float | str, optional): eave height above the level.
        doc (DB.Document, optional): document, defaults to the active one.

    Returns:
        (DB.FootPrintRoof): the roof.

    Raises:
        PyRevitException: when the built roof's rise doesn't match the
            pitch, which means the slopes landed on the wrong edges.
    """
    doc = doc or DOCS.doc
    points = rectangle_points(x1, y1, x2, y2)
    eaves = (0, 2) if ridge == "x" else (1, 3)
    roof, _ = create_footprint_roof(
        points, roof_type, level, dict((edge, pitch) for edge in eaves), offset, doc=doc
    )
    (ax, ay), (bx, by) = points[0], points[2]
    span = abs(by - ay) if ridge == "x" else abs(bx - ax)
    _check_roof_rise(roof, level, offset, span / 2.0 * units.parse_slope(pitch), doc)
    return roof


def create_hip_roof(x1, y1, x2, y2, roof_type, pitch, level=None, offset=0.0, doc=None):
    """Create a rectangular hip roof, the same pitch on all four edges; see create_gable_roof."""
    doc = doc or DOCS.doc
    points = rectangle_points(x1, y1, x2, y2)
    roof, _ = create_footprint_roof(
        points,
        roof_type,
        level,
        dict((edge, pitch) for edge in range(4)),
        offset,
        doc=doc,
    )
    (ax, ay), (bx, by) = points[0], points[2]
    span = min(abs(by - ay), abs(bx - ax))
    _check_roof_rise(roof, level, offset, span / 2.0 * units.parse_slope(pitch), doc)
    return roof


def create_shed_roof(
    x1, y1, x2, y2, roof_type, pitch, low_side="south", level=None, offset=0.0, doc=None
):
    """Create a rectangular shed roof sloping down toward one side, and check its rise.

    Args:
        x1 (float | str): eave outline corner X, overhangs included.
        y1 (float | str): eave outline corner Y.
        x2 (float | str): opposite corner X.
        y2 (float | str): opposite corner Y.
        roof_type (DB.RoofType | str): roof type or its name.
        pitch (float | str): ``"4:12"``, ``"15deg"`` or rise/run.
        low_side (str, optional): south, east, north or west.
        level (DB.Level | str, optional): level, defaults as in create_wall.
        offset (float | str, optional): height of the low eave above the level.
        doc (DB.Document, optional): document, defaults to the active one.

    Returns:
        (DB.FootPrintRoof): the roof.
    """
    doc = doc or DOCS.doc
    edge = {"south": 0, "east": 1, "north": 2, "west": 3}[low_side]
    points = rectangle_points(x1, y1, x2, y2)
    roof, _ = create_footprint_roof(
        points, roof_type, level, {edge: pitch}, offset, doc=doc
    )
    (ax, ay), (bx, by) = points[0], points[2]
    span = abs(by - ay) if low_side in ("south", "north") else abs(bx - ax)
    _check_roof_rise(roof, level, offset, span * units.parse_slope(pitch), doc)
    return roof


def place_hosted_instance(symbol, host, point, level=None, sill_height=None, doc=None):
    """Place a door, window or other hosted family on a host such as a wall.

    Args:
        symbol (DB.FamilySymbol | str): family type or its name; activated
            when needed.
        host (DB.Element): host element, usually a wall.
        point (DB.XYZ | tuple): plan point on the host's location line.
        level (DB.Level | str, optional): level, defaults to the host's level.
        sill_height (float | str, optional): sill height for windows.
        doc (DB.Document, optional): document, defaults to the active one.

    Returns:
        (DB.FamilyInstance): the instance.
    """
    doc = doc or DOCS.doc
    _require_transaction(doc, "place doors and windows")
    symbol = _activate(query.find_family_symbol(symbol, doc=doc), doc)
    level = (
        query.find_level(level, doc=doc)
        if level is not None
        else doc.GetElement(host.LevelId)
    )
    instance = doc.Create.NewFamilyInstance(
        to_xyz(point, level.Elevation),
        symbol,
        host,
        level,
        DB.Structure.StructuralType.NonStructural,
    )
    if sill_height is not None:
        instance.get_Parameter(DB.BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM).Set(
            units.parse_length(sill_height)
        )
    return instance


def place_family_instance(
    symbol, point, level=None, structural_type=None, rotation=0.0, doc=None
):
    """Place a level-based family instance such as furniture, fixtures or columns.

    Args:
        symbol (DB.FamilySymbol | str): family type or its name; activated
            when needed.
        point (DB.XYZ | tuple): plan insertion point.
        level (DB.Level | str, optional): level, defaults as in create_wall.
        structural_type (DB.Structure.StructuralType, optional): defaults to
            NonStructural.
        rotation (float, optional): rotation in degrees around the insertion
            point.
        doc (DB.Document, optional): document, defaults to the active one.

    Returns:
        (DB.FamilyInstance): the instance.
    """
    doc = doc or DOCS.doc
    _require_transaction(doc, "place family instances")
    symbol = _activate(query.find_family_symbol(symbol, doc=doc), doc)
    level = query.find_level(level, doc=doc)
    location = to_xyz(point, level.Elevation)
    instance = doc.Create.NewFamilyInstance(
        location,
        symbol,
        level,
        structural_type or DB.Structure.StructuralType.NonStructural,
    )
    if rotation:
        axis = DB.Line.CreateBound(location, location + DB.XYZ.BasisZ)
        DB.ElementTransformUtils.RotateElement(
            doc, instance.Id, axis, rotation * 3.141592653589793 / 180.0
        )
    return instance


def create_column(symbol, point, level=None, top_level=None, structural=True, doc=None):
    """Place a column from ``level`` up to ``top_level``.

    Args:
        symbol (DB.FamilySymbol | str): column type or its name.
        point (DB.XYZ | tuple): plan insertion point.
        level (DB.Level | str, optional): base level, defaults as in create_wall.
        top_level (DB.Level | str, optional): top level; must be above the
            base. Adjust heights afterwards with FAMILY_BASE_LEVEL_OFFSET_PARAM
            and FAMILY_TOP_LEVEL_OFFSET_PARAM.
        structural (bool, optional): structural column (else architectural).
        doc (DB.Document, optional): document, defaults to the active one.

    Returns:
        (DB.FamilyInstance): the column.

    Raises:
        PyRevitException: when the top level isn't above the base level,
            which would make a zero-height column.
    """
    doc = doc or DOCS.doc
    if top_level is not None:
        base = query.find_level(level, doc=doc)
        top = query.find_level(top_level, doc=doc)
        if top.Elevation <= base.Elevation:
            raise PyRevitException(
                "top_level {!r} is not above level {!r}; a column needs height. "
                "Use a higher top level, or set the top offset afterwards.".format(
                    top.Name, base.Name
                )
            )
    column = place_family_instance(
        symbol,
        point,
        level,
        DB.Structure.StructuralType.Column
        if structural
        else DB.Structure.StructuralType.NonStructural,
        doc=doc,
    )
    if top_level is not None:
        column.get_Parameter(DB.BuiltInParameter.FAMILY_TOP_LEVEL_PARAM).Set(
            query.find_level(top_level, doc=doc).Id
        )
    return column


def create_room(
    point, level=None, name=None, number=None, require_enclosed=True, doc=None
):
    """Place a room at a plan point.

    Args:
        point (DB.XYZ | DB.UV | tuple): plan point inside the room.
        level (DB.Level | str, optional): level, defaults as in create_wall.
        name (str, optional): room name.
        number (str, optional): room number.
        require_enclosed (bool, optional): raise when the room isn't
            enclosed. Placing rooms right after the walls is a cheap check
            for gaps in a layout.
        doc (DB.Document, optional): document, defaults to the active one.

    Returns:
        (DB.Architecture.Room): the room.

    Raises:
        PyRevitException: when ``require_enclosed`` and the point isn't
            enclosed by room-bounding elements.
    """
    doc = doc or DOCS.doc
    _require_transaction(doc, "create rooms")
    level = query.find_level(level, doc=doc)
    if isinstance(point, DB.UV):
        uv = point
    else:
        xyz = to_xyz(point)
        uv = DB.UV(xyz.X, xyz.Y)
    room = doc.Create.NewRoom(level, uv)
    if name:
        room.Name = name
    if number:
        room.Number = str(number)
    doc.Regenerate()
    if require_enclosed and room.Area <= 0:
        raise PyRevitException(
            "Room {!r} at ({:.2f}, {:.2f}) is not enclosed: a wall or separation "
            "line around it is missing or doesn't meet its neighbour.".format(
                name or "", uv.U, uv.V
            )
        )
    return room


def create_room_separation_lines(points, level=None, view=None, closed=False, doc=None):
    """Create room separation lines, to divide an open plan without walls.

    Args:
        points (list): plan points of the polyline.
        level (DB.Level | str, optional): level, defaults as in create_wall.
        view (DB.ViewPlan, optional): plan view to create them in, defaults
            to a floor plan of the level.
        closed (bool, optional): also join the last point to the first.
        doc (DB.Document, optional): document, defaults to the active one.

    Returns:
        (list[DB.ModelCurve]): the separation lines.
    """
    doc = doc or DOCS.doc
    _require_transaction(doc, "create room separation lines")
    level = query.find_level(level, doc=doc)
    view = view or query.find_plan_view(level, doc=doc)
    plane = DB.Plane.CreateByNormalAndOrigin(
        DB.XYZ.BasisZ, DB.XYZ(0, 0, level.Elevation)
    )
    sketch_plane = DB.SketchPlane.Create(doc, plane)
    curves = create_curve_array(points, level.Elevation, closed)
    return list(doc.Create.NewRoomBoundaryLines(sketch_plane, curves, view))


def create_model_lines(points, level=None, closed=False, doc=None):
    """Create model lines along a polyline at a level's elevation.

    Returns:
        (list[DB.ModelCurve]): the model lines.
    """
    doc = doc or DOCS.doc
    _require_transaction(doc, "create model lines")
    level = query.find_level(level, doc=doc)
    plane = DB.Plane.CreateByNormalAndOrigin(
        DB.XYZ.BasisZ, DB.XYZ(0, 0, level.Elevation)
    )
    sketch_plane = DB.SketchPlane.Create(doc, plane)
    return [
        doc.Create.NewModelCurve(
            DB.Line.CreateBound(
                to_xyz(start, level.Elevation), to_xyz(end, level.Elevation)
            ),
            sketch_plane,
        )
        for start, end in _point_pairs(points, closed)
    ]


def _view_family_type(family, doc):
    for view_type in DB.FilteredElementCollector(doc).OfClass(DB.ViewFamilyType):
        if view_type.ViewFamily == family:
            return view_type
    raise PyRevitException("The document has no {} view type.".format(family))


def unique_view_name(view_name, doc=None):
    """Return ``view_name``, or ``"view_name (2)"`` and so on if it is taken."""
    doc = doc or DOCS.doc
    taken = set(view.Name for view in DB.FilteredElementCollector(doc).OfClass(DB.View))
    candidate, counter = view_name, 2
    while candidate in taken:
        candidate = "{} ({})".format(view_name, counter)
        counter += 1
    return candidate


def _name_view(view, view_name, template, doc):
    view.Name = unique_view_name(view_name, doc=doc)
    if template:
        view.ViewTemplateId = query.find_view(template, doc=doc).Id


def create_plan_view(
    level=None, view_name=None, plan_type="floor", template=None, doc=None
):
    """Create a floor, ceiling or structural plan of a level.

    Args:
        level (DB.Level | str, optional): level, defaults as in create_wall.
        view_name (str, optional): name, made unique; defaults to
            ``"<level> - <plan_type>"``.
        plan_type (str, optional): floor, ceiling or structural.
        template (str | DB.View, optional): view template to apply.
        doc (DB.Document, optional): document, defaults to the active one.

    Returns:
        (DB.ViewPlan): the view.
    """
    doc = doc or DOCS.doc
    _require_transaction(doc, "create views")
    level = query.find_level(level, doc=doc)
    if plan_type not in _PLAN_VIEW_FAMILIES:
        raise PyRevitException(
            "plan_type must be floor, ceiling or structural, not {!r}.".format(
                plan_type
            )
        )
    view = DB.ViewPlan.Create(
        doc, _view_family_type(_PLAN_VIEW_FAMILIES[plan_type], doc).Id, level.Id
    )
    _name_view(
        view, view_name or "{} - {}".format(level.Name, plan_type), template, doc
    )
    return view


def create_model_3d_view(
    view_name=None,
    direction="southeast",
    elements=None,
    model_only=True,
    template=None,
    doc=None,
):
    """Create a new isometric 3D view framed on elements or the whole model.

    Unlike create_3d_view, which reuses a view with the same name, this
    always creates a view (with a unique name), hides annotation and fits a
    section box.

    Args:
        view_name (str, optional): name, made unique; defaults to "3D".
        direction (str, optional): where the viewer stands: southeast,
            southwest, northeast, northwest, south, north, east, west, top.
        elements (list, optional): elements to frame with the section box;
            defaults to query.get_model_elements().
        model_only (bool, optional): hide levels, grids and annotation,
            whose extents otherwise dwarf the model in the view.
        template (str | DB.View, optional): view template to apply.
        doc (DB.Document, optional): document, defaults to the active one.

    Returns:
        (DB.View3D): the view.
    """
    from pyrevit.revit.db import update

    doc = doc or DOCS.doc
    _require_transaction(doc, "create views")
    view = DB.View3D.CreateIsometric(
        doc, _view_family_type(DB.ViewFamily.ThreeDimensional, doc).Id
    )
    _name_view(view, view_name or "3D", template, doc)
    if model_only:
        update.hide_non_model_categories(view, doc=doc)
    update.orient_3d_view(view, direction)
    update.set_section_box(view, elements, doc=doc)
    return view


def create_section_view(
    start,
    end,
    view_name=None,
    bottom=None,
    top=None,
    depth=10.0,
    template=None,
    doc=None,
):
    """Create a section along a plan line, looking to the left of start -> end.

    A line drawn west to east looks north.

    Args:
        start (DB.XYZ | tuple): section line start.
        end (DB.XYZ | tuple): section line end.
        view_name (str, optional): name, made unique; defaults to "Section".
        bottom (float | str, optional): bottom elevation, defaults to 1 ft
            below the lowest level.
        top (float | str, optional): top elevation, defaults to 10 ft above
            the highest level.
        depth (float | str, optional): far clip distance.
        template (str | DB.View, optional): view template to apply.
        doc (DB.Document, optional): document, defaults to the active one.

    Returns:
        (DB.ViewSection): the view.
    """
    doc = doc or DOCS.doc
    _require_transaction(doc, "create views")
    start, end = to_xyz(start), to_xyz(end)
    elevations = sorted(
        level.Elevation for level in DB.FilteredElementCollector(doc).OfClass(DB.Level)
    ) or [0.0]
    bottom = units.parse_length(bottom) if bottom is not None else elevations[0] - 1.0
    top = units.parse_length(top) if top is not None else elevations[-1] + 10.0
    along = DB.XYZ(end.X - start.X, end.Y - start.Y, 0.0)
    if along.IsZeroLength():
        raise PyRevitException("The section's start and end are the same point.")
    half_length = along.GetLength() / 2.0
    direction = along.Normalize()
    transform = DB.Transform.Identity
    transform.Origin = DB.XYZ((start.X + end.X) / 2.0, (start.Y + end.Y) / 2.0, 0.0)
    transform.BasisX = direction.Negate()
    transform.BasisY = DB.XYZ.BasisZ
    transform.BasisZ = DB.XYZ.BasisZ.CrossProduct(direction)
    box = DB.BoundingBoxXYZ()
    box.Transform = transform
    box.Min = DB.XYZ(-half_length, bottom, 0.0)
    box.Max = DB.XYZ(half_length, top, units.parse_length(depth))
    view = DB.ViewSection.CreateSection(
        doc, _view_family_type(DB.ViewFamily.Section, doc).Id, box
    )
    _name_view(view, view_name or "Section", template, doc)
    return view


def create_elevation_view(
    side="south", view_name=None, plan=None, offset=10.0, template=None, doc=None
):
    """Create an exterior elevation of the whole model seen from one side.

    Args:
        side (str, optional): south, north, east or west.
        view_name (str, optional): name, made unique; defaults to
            ``"<Side> Elevation"``.
        plan (DB.ViewPlan | str, optional): plan to host the marker, defaults
            to a floor plan of the lowest level.
        offset (float | str, optional): distance of the marker outside the
            model's extents.
        template (str | DB.View, optional): view template to apply.
        doc (DB.Document, optional): document, defaults to the active one.

    Returns:
        (DB.ViewSection): the elevation view.
    """
    doc = doc or DOCS.doc
    _require_transaction(doc, "create views")
    if side not in ELEVATION_SIDES:
        raise PyRevitException(
            "side must be one of {}.".format(", ".join(sorted(ELEVATION_SIDES)))
        )
    if plan is None:
        lowest = sorted(
            DB.FilteredElementCollector(doc).OfClass(DB.Level),
            key=lambda l: l.Elevation,
        )[0]
        plan = query.find_plan_view(lowest, doc=doc)
    else:
        plan = query.find_view(plan, doc=doc)
    box = query.get_elements_bounding_box(query.get_model_elements(doc=doc))
    if box is None:
        raise PyRevitException("The model has no elements to elevate.")
    dx, dy = ELEVATION_SIDES[side]
    reach = (
        abs(box.Max.X - box.Min.X) * abs(dx) + abs(box.Max.Y - box.Min.Y) * abs(dy)
    ) / 2.0 + units.parse_length(offset)
    center_x, center_y = (box.Min.X + box.Max.X) / 2.0, (box.Min.Y + box.Max.Y) / 2.0
    location = DB.XYZ(center_x + dx * reach, center_y + dy * reach, 0.0)
    marker = DB.ElevationMarker.CreateElevationMarker(
        doc,
        _view_family_type(DB.ViewFamily.Elevation, doc).Id,
        location,
        plan.Scale,
    )
    wanted = DB.XYZ(dx, dy, 0.0)
    name = view_name or "{} Elevation".format(side.title())
    for index in range(marker.MaximumViewCount):
        if not marker.IsAvailableIndex(index):
            continue
        view = marker.CreateElevation(doc, plan.Id, index)
        if (
            not view.ViewDirection.IsAlmostEqualTo(wanted)
            and marker.MaximumViewCount == 1
        ):
            current = view.ViewDirection
            angle = math.atan2(
                current.X * wanted.Y - current.Y * wanted.X,
                current.X * wanted.X + current.Y * wanted.Y,
            )
            axis = DB.Line.CreateBound(location, location + DB.XYZ.BasisZ)
            DB.ElementTransformUtils.RotateElement(doc, marker.Id, axis, angle)
            doc.Regenerate()
        if view.ViewDirection.IsAlmostEqualTo(wanted):
            _name_view(view, name, template, doc)
            return view
        doc.Delete(view.Id)
    raise PyRevitException(
        "Couldn't create a {}-facing elevation: the elevation marker type offers "
        "no view slot facing that way.".format(side)
    )


SHEET_ANCHORS = ("top_left", "top_right", "bottom_left", "bottom_right", "center")


def create_dimension(view, references, axis="x", position=0.0, doc=None):
    """Create a linear dimension through references in a plan view.

    Args:
        view (DB.View): view to draw the dimension in.
        references (list[DB.Reference]): at least two references, such as
            face references from query.get_face_references.
        axis (str, optional): ``"x"`` measures along X with the dimension line
            at ``Y = position``; ``"y"`` measures along Y at ``X = position``.
        position (float | str, optional): where the dimension line sits.
        doc (DB.Document, optional): document, defaults to the active one.

    Returns:
        (DB.Dimension): the dimension.

    Raises:
        PyRevitException: with fewer than two references, an unknown axis, or
            a model with no elements to span.
    """
    doc = doc or DOCS.doc
    _require_transaction(doc, "create dimensions")
    if len(references) < 2:
        raise PyRevitException("A dimension needs at least two references.")
    if axis not in ("x", "y"):
        raise PyRevitException("axis must be 'x' or 'y', not {!r}.".format(axis))
    box = query.get_elements_bounding_box(
        query.get_model_elements(doc=doc), padding=20.0
    )
    if box is None:
        raise PyRevitException(
            "Nothing to dimension across: the model has no elements with a bounding box."
        )
    position = units.parse_length(position)
    level = view.GenLevel
    if level is None:
        raise PyRevitException("A dimension view needs an associated level.")
    elevation = level.Elevation
    if axis == "x":
        line = DB.Line.CreateBound(
            DB.XYZ(box.Min.X, position, elevation),
            DB.XYZ(box.Max.X, position, elevation),
        )
    else:
        line = DB.Line.CreateBound(
            DB.XYZ(position, box.Min.Y, elevation),
            DB.XYZ(position, box.Max.Y, elevation),
        )
    reference_array = DB.ReferenceArray()
    for reference in references:
        reference_array.Append(reference)
    return doc.Create.NewDimension(view, line, reference_array)


def _tag_point(element, offset):
    location = element.Location
    if isinstance(location, DB.LocationPoint):
        point = location.Point
    elif isinstance(location, DB.LocationCurve):
        point = location.Curve.Evaluate(0.5, True)
    else:
        box = element.get_BoundingBox(None)
        point = (box.Min + box.Max).Divide(2.0)
    facing = getattr(element, "FacingOrientation", None)
    if offset and facing is not None:
        point = point + facing.Multiply(offset)
    return point


def tag_elements(view, elements, offset=0.0, tag_type=None, leader=False, doc=None):
    """Tag elements by category in a view.

    Args:
        view (DB.View): view to tag in.
        elements (list[DB.Element]): elements to tag.
        offset (float | str, optional): move each tag this far along the
            element's facing direction (doors and windows); negative moves
            it the other way, into the room.
        tag_type (DB.FamilySymbol | str, optional): tag type or its name;
            defaults to the category's default tag.
        leader (bool, optional): draw a leader.
        doc (DB.Document, optional): document, defaults to the active one.

    Returns:
        (list[DB.IndependentTag]): the tags.
    """
    doc = doc or DOCS.doc
    _require_transaction(doc, "tag elements")
    tag_type = (
        query.find_family_symbol(tag_type, doc=doc) if tag_type is not None else None
    )
    offset = units.parse_length(offset)
    tags = []
    for element in elements:
        tag = DB.IndependentTag.Create(
            doc,
            view.Id,
            DB.Reference(element),
            leader,
            DB.TagMode.TM_ADDBY_CATEGORY,
            DB.TagOrientation.Horizontal,
            _tag_point(element, offset),
        )
        if tag_type is not None:
            tag.ChangeTypeId(tag_type.Id)
        tags.append(tag)
    return tags


def create_room_tags(view, rooms=None, tag_type=None, doc=None):
    """Tag rooms at their location points in a plan view.

    Args:
        view (DB.ViewPlan): plan view.
        rooms (list[DB.Architecture.Room], optional): rooms to tag, defaults
            to the placed rooms visible in the view.
        tag_type (DB.FamilySymbol | str, optional): room tag type or its name,
            such as ``"Room Tag With Area"``.
        doc (DB.Document, optional): document, defaults to the active one.

    Returns:
        (list[DB.Architecture.RoomTag]): the tags.
    """
    doc = doc or DOCS.doc
    _require_transaction(doc, "tag rooms")
    if rooms is None:
        rooms = [
            room
            for room in DB.FilteredElementCollector(doc, view.Id).OfCategory(
                DB.BuiltInCategory.OST_Rooms
            )
            if room.Location is not None
        ]
    tag_type = (
        query.find_family_symbol(tag_type, category="OST_RoomTags", doc=doc)
        if tag_type is not None
        else None
    )
    tags = []
    for room in rooms:
        point = room.Location.Point
        tag = doc.Create.NewRoomTag(
            DB.LinkElementId(room.Id), DB.UV(point.X, point.Y), view.Id
        )
        if tag_type is not None:
            tag.ChangeTypeId(tag_type.Id)
        tags.append(tag)
    return tags


def _schedulable_fields_by_name(definition, doc):
    """Index schedulable fields by display name and by locale-invariant name.

    Built-in parameter fields are also reachable by their ``BuiltInParameter``
    name (``ROOM_AREA``), which does not change with the Revit UI language.
    Display names win when both spell the same key.
    """
    available = {}
    get_elementid_value = get_elementid_value_func()
    for field in definition.GetSchedulableFields():
        parameter_id = field.ParameterId
        if parameter_id is not None and get_elementid_value(parameter_id) < -1:
            try:
                available[
                    str(DB.BuiltInParameter(get_elementid_value(parameter_id)))
                ] = field
            except Exception:
                pass
    for field in definition.GetSchedulableFields():
        available[field.GetName(doc)] = field
    return available


def create_schedule(
    category,
    fields,
    view_name=None,
    sort_by=None,
    totals=None,
    itemized=True,
    grand_total=True,
    doc=None,
):
    """Create a schedule of a category with the named fields.

    Args:
        category (str | DB.BuiltInCategory | DB.Category): category, such as
            ``"OST_Rooms"``.
        fields (list[str]): field names in column order, as shown in Revit's
            schedule properties (``"Number"``, ``"Name"``, ``"Area"``).
        view_name (str, optional): schedule name, made unique.
        sort_by (list[str], optional): field names to sort by, in order. A
            field missing from ``fields`` is added as a hidden column.
        totals (list[str], optional): numeric fields to total. A field
            missing from ``fields`` is added as a column after them.
        itemized (bool, optional): list every element instead of grouping.
        grand_total (bool, optional): show a grand total row with a count.
        doc (DB.Document, optional): document, defaults to the active one.

    Returns:
        (DB.ViewSchedule): the schedule.

    Raises:
        PyRevitException: when a field name isn't schedulable for the
            category; the message lists the available fields.
    """
    doc = doc or DOCS.doc
    _require_transaction(doc, "create schedules")
    category = query.get_category(category, doc=doc)
    if category is None:
        raise PyRevitException("No such category.")
    schedule = DB.ViewSchedule.CreateSchedule(doc, category.Id)
    if view_name:
        schedule.Name = unique_view_name(view_name, doc=doc)
    definition = schedule.Definition
    available = _schedulable_fields_by_name(definition, doc)
    wanted = list(fields) + [
        name for name in (sort_by or []) + (totals or []) if name not in fields
    ]
    missing = [name for name in wanted if name not in available]
    if missing:
        raise PyRevitException(
            "Fields not schedulable for {}: {}. Available: {}.".format(
                category.Name, ", ".join(missing), ", ".join(sorted(available))
            )
        )
    columns = list(fields) + [total for total in totals or [] if total not in fields]
    added = {}
    for name in columns:
        if name not in added:
            added[name] = definition.AddField(available[name])
    for name in sort_by or []:
        if name not in added:
            added[name] = definition.AddField(available[name])
            added[name].IsHidden = True
        definition.AddSortGroupField(DB.ScheduleSortGroupField(added[name].FieldId))
    for name in totals or []:
        added[name].DisplayType = DB.ScheduleFieldDisplayType.Totals
    definition.IsItemized = itemized
    definition.ShowGrandTotal = grand_total
    definition.ShowGrandTotalTitle = grand_total
    definition.ShowGrandTotalCount = grand_total
    return schedule


def _sheet_area(sheet, doc):
    titleblock = (
        DB.FilteredElementCollector(doc, sheet.Id)
        .OfCategory(DB.BuiltInCategory.OST_TitleBlocks)
        .FirstElement()
    )
    if titleblock is not None:
        box = titleblock.get_BoundingBox(sheet)
        return box.Min, box.Max
    outline = sheet.Outline
    return (
        DB.XYZ(outline.Min.U, outline.Min.V, 0),
        DB.XYZ(outline.Max.U, outline.Max.V, 0),
    )


def place_on_sheet(
    sheet, view, anchor="top_left", margin=0.1, doc=None, right_margin=0.0
):
    """Place a view or schedule on a sheet, aligned to a corner of the title block.

    Args:
        sheet (DB.ViewSheet): sheet.
        view (DB.View | DB.ViewSchedule): view or schedule to place. A view
            can be on one sheet only; schedules can repeat.
        anchor (str, optional): top_left, top_right, bottom_left,
            bottom_right or center of the title block (the sheet outline
            when it has none).
        margin (float | str, optional): gap between the placed box and the
            title block edge, in sheet feet (0.1 ft is 1.2 in).
        doc (DB.Document, optional): document, defaults to the active one.
        right_margin (float | str, optional): width of the title block's
            right-hand information strip, in sheet feet, which right anchors
            and center keep clear. The title block's bounding box includes
            the strip and its width is not exposed by the API, so measure it
            on the sheet.

    Returns:
        (DB.Viewport | DB.ScheduleSheetInstance): the placed viewport or
        schedule instance.

    Raises:
        PyRevitException: when ``view`` is a sheet, or can't be added to the
            sheet, for example because it is already on another sheet.
    """
    doc = doc or DOCS.doc
    _require_transaction(doc, "place views on sheets")
    if anchor not in SHEET_ANCHORS:
        raise PyRevitException(
            "anchor must be one of {}.".format(", ".join(SHEET_ANCHORS))
        )
    margin = units.parse_length(margin)
    right_margin = units.parse_length(right_margin)
    is_schedule = isinstance(view, DB.ViewSchedule)
    if is_schedule:
        placed = DB.ScheduleSheetInstance.Create(doc, sheet.Id, view.Id, DB.XYZ.Zero)
    else:
        if isinstance(view, DB.ViewSheet):
            raise PyRevitException(
                "{!r} is the sheet {}, not a view; pass the view to place.".format(
                    view.Name, view.SheetNumber
                )
            )
        if not DB.Viewport.CanAddViewToSheet(doc, sheet.Id, view.Id):
            raise PyRevitException(
                "View {!r} can't be placed on sheet {}; it may already be on a sheet.".format(
                    view.Name, sheet.SheetNumber
                )
            )
        placed = DB.Viewport.Create(doc, sheet.Id, view.Id, DB.XYZ.Zero)
    doc.Regenerate()
    if is_schedule:
        box = placed.get_BoundingBox(sheet)
        low, high = box.Min, box.Max
    else:
        outline = placed.GetBoxOutline()
        low, high = outline.MinimumPoint, outline.MaximumPoint
    area_low, area_high = _sheet_area(sheet, doc)
    area_high = DB.XYZ(area_high.X - right_margin, area_high.Y, area_high.Z)
    width, height = high.X - low.X, high.Y - low.Y
    if anchor == "center":
        target_x = (area_low.X + area_high.X - width) / 2.0
        target_y = (area_low.Y + area_high.Y - height) / 2.0
    else:
        target_x = (
            area_low.X + margin
            if anchor.endswith("left")
            else area_high.X - margin - width
        )
        target_y = (
            area_high.Y - margin - height
            if anchor.startswith("top")
            else area_low.Y + margin
        )
    move = DB.XYZ(target_x - low.X, target_y - low.Y, 0)
    if is_schedule:
        placed.Point = placed.Point + move
    else:
        placed.SetBoxCenter(placed.GetBoxCenter() + move)
    doc.Regenerate()
    return placed


def _annotation_point(view, x, y):
    x, y = units.parse_length(x), units.parse_length(y)
    if abs(view.ViewDirection.Z) > 1.0 - 1e-9:
        return DB.XYZ(x, y, 0.0)
    return view.RightDirection.Multiply(x).Add(view.UpDirection.Multiply(y))


@automation.operation(
    "pyrevit.text-notes.create",
    PlainEnglish="Create a left-aligned text note with its top-left corner at a point in a view.",
    mode="modify",
    effects=("model.write",),
    transaction="caller",
    inputs=(
        "view: element",
        "x: scalar",
        "y: scalar",
        "text: string",
        "text_type_id: element_id",
    ),
)
def create_text_note(
    view,
    x,
    y,
    text,
    text_type_id,
    horizontal_align=DB.HorizontalTextAlignment.Left,
    doc=None,
):
    """Create a text note at (x, y) in a view.

    In a view that looks along the model Z axis (plan, drafting, legend or
    sheet), x and y are model X and Y. In any other view, such as a section or
    elevation, they run along the view's right and up directions from the model
    origin.

    ``DB.TextNote.Create`` puts the note's top-left corner at the point only
    for left-aligned text, and does not fix the alignment of the new note. The
    alignment is therefore set explicitly, after regenerating the document so
    the note can be read.

    Args:
        view (DB.View): view that accepts annotation, such as a legend or plan.
        x (float | str): horizontal position of the note's left edge.
        y (float | str): vertical position of the note's top edge.
        text (str): content of the note, not empty.
        text_type_id (DB.ElementId): TextNoteType to use.
        horizontal_align (DB.HorizontalTextAlignment, optional): alignment to
            enforce; (x, y) is the top-left corner only for Left.
        doc (DB.Document, optional): document, defaults to the view's.

    Returns:
        (DB.TextNote): the note.

    Raises:
        PyRevitException: when no transaction is open, or ``text`` is empty,
            for which ``DB.TextNote.Create`` creates no note.
    """
    doc = doc or view.Document
    _require_transaction(doc, "create text notes")
    if not text:
        raise PyRevitException("A text note needs text; got an empty string.")
    point = _annotation_point(view, x, y)
    note = DB.TextNote.Create(doc, view.Id, point, text, text_type_id)
    doc.Regenerate()
    if note.HorizontalAlignment != horizontal_align:
        note.HorizontalAlignment = horizontal_align
    return note


@automation.operation(
    "pyrevit.filled-regions.create-swatch",
    PlainEnglish="Create a rectangular filled region in a view, such as a color swatch.",
    mode="modify",
    effects=("model.write",),
    transaction="caller",
    inputs=(
        "view: element",
        "x: scalar",
        "y: scalar",
        "width: scalar",
        "height: scalar",
        "region_type_id: element_id?",
    ),
)
def create_swatch_region(view, x, y, width, height, region_type_id=None, doc=None):
    """Create a rectangular filled region used as a color swatch.

    x and y are read as in :func:`create_text_note`; width and height run along
    the same two directions.

    Args:
        view (DB.View): view to draw in.
        x (float | str): horizontal position of the bottom-left corner.
        y (float | str): vertical position of the bottom-left corner.
        width (float | str): width, greater than zero.
        height (float | str): height, greater than zero.
        region_type_id (DB.ElementId, optional): FilledRegionType to use,
            defaults to the first one in the document. A default type suits
            swatches whose look comes from ``View.SetElementOverrides``; pass
            a type when the overrides leave the type's own pattern visible.
        doc (DB.Document, optional): document, defaults to the view's.

    Returns:
        (DB.FilledRegion): the region.

    Raises:
        PyRevitException: when no transaction is open.
        ValueError: when the document has no FilledRegionType.
    """
    doc = doc or view.Document
    _require_transaction(doc, "create filled regions")
    region_type_id = region_type_id or (
        DB.FilteredElementCollector(doc).OfClass(DB.FilledRegionType).FirstElementId()
    )
    if region_type_id is None or region_type_id == DB.ElementId.InvalidElementId:
        raise ValueError("No FilledRegionType found in the project.")
    x, y, width, height = [units.parse_length(v) for v in (x, y, width, height)]
    corners = rectangle_points(x, y, x + width, y + height)
    loop = create_curve_loop(
        [_annotation_point(view, *corner) for corner in corners], z=None
    )
    return DB.FilledRegion.Create(
        doc, region_type_id, view.Id, framework.to_clr_list(DB.CurveLoop, [loop])
    )


@automation.operation(
    "pyrevit.detail-groups.create-type",
    PlainEnglish="Group view-specific elements into a named detail group type.",
    mode="modify",
    effects=("model.write",),
    transaction="caller",
    inputs=("element_ids: element_ids", "name: string"),
)
def create_detail_group_type(element_ids, name, doc=None):
    """Group detail elements and name the new group type.

    The group instance made from the elements stays in their view, to be the
    master that ``place_detail_group`` copies. It is the only instance in the
    returned type's ``Groups``.

    Args:
        element_ids (list[DB.ElementId]): view-specific elements of one view,
            such as detail curves, filled regions and text notes.
        name (str): name of the group type.
        doc (DB.Document, optional): document, defaults to the active one.

    Returns:
        (DB.GroupType): the new detail group type.

    Raises:
        PyRevitException: when no transaction is open, a group type already
            has the name, or an element is not view-specific.

    Note:
        The document is regenerated before grouping. Without that, grouping
        newly styled curves fails the transaction with "changes to groups are
        allowed only in group edit mode" once the type has a second instance.
    """
    doc = doc or DOCS.doc
    _require_transaction(doc, "create detail groups")
    group_types = DB.FilteredElementCollector(doc).OfClass(DB.GroupType)
    if any(query.get_name(group_type) == name for group_type in group_types):
        raise PyRevitException("A group type named '{}' already exists.".format(name))
    element_ids = list(element_ids)
    if not all(doc.GetElement(x).ViewSpecific for x in element_ids):
        raise PyRevitException(
            "A detail group takes view-specific elements only, such as detail "
            "curves, filled regions and text notes."
        )
    doc.Regenerate()
    group = doc.Create.NewGroup(framework.to_clr_list(DB.ElementId, element_ids))
    group.GroupType.Name = name
    return group.GroupType


@automation.operation(
    "pyrevit.detail-groups.place",
    PlainEnglish="Copy a detail group into a view at a point, optionally mirrored and rotated.",
    mode="modify",
    effects=("model.write",),
    transaction="caller",
    inputs=(
        "master_group: element",
        "view: element",
        "point: point",
        "angle: number?",
        "mirror: boolean?",
    ),
)
def place_detail_group(master_group, view, point, angle=0.0, mirror=False):
    """Place a copy of a detail group in a view.

    ``Document.Create.PlaceGroup`` places into the active view, whichever view
    is meant, so the new instance is copied from an existing one.

    Args:
        master_group (DB.Group): detail group instance to copy; it stays where
            it is.
        view (DB.View): view of the same document to place the copy in.
        point (DB.XYZ | tuple): where the group's origin goes; the distance
            along the view direction is ignored.
        angle (float, optional): degrees counter-clockwise around ``point``, as
            seen in the view.
        mirror (bool, optional): mirror left to right about ``point``, before
            rotating.

    Returns:
        (DB.Group): the new instance.

    Raises:
        PyRevitException: when no transaction is open, or ``master_group`` is
            not a detail group.
    """
    doc = master_group.Document
    _require_transaction(doc, "place detail groups")
    if not master_group.ViewSpecific:
        raise PyRevitException("master_group is not a detail group.")
    copied_ids = DB.ElementTransformUtils.CopyElements(
        doc.GetElement(master_group.OwnerViewId),
        framework.to_clr_list(DB.ElementId, [master_group.Id]),
        view,
        DB.Transform.Identity,
        DB.CopyPasteOptions(),
    )
    copies = (doc.GetElement(x) for x in copied_ids)
    group = next(x for x in copies if isinstance(x, DB.Group))
    doc.Regenerate()
    location = group.Location.Point
    normal = view.ViewDirection
    offset = to_xyz(point) - location
    offset = offset - normal * offset.DotProduct(normal)
    origin = location + offset
    DB.ElementTransformUtils.MoveElement(doc, group.Id, offset)
    if mirror:
        DB.ElementTransformUtils.MirrorElements(
            doc,
            framework.to_clr_list(DB.ElementId, [group.Id]),
            DB.Plane.CreateByNormalAndOrigin(view.RightDirection, origin),
            False,
        )
    if angle:
        DB.ElementTransformUtils.RotateElement(
            doc,
            group.Id,
            DB.Line.CreateBound(origin, origin + normal),
            math.radians(angle),
        )
    return group


def _require_family_document(doc, action):
    if not doc.IsFamilyDocument:
        raise PyRevitException("To {}, use a family document.".format(action))
    _require_transaction(doc, action)


def create_reference_plane(
    name, start, end, view, cut_vector=None, reference=None, doc=None
):
    """Create a named reference plane in a family document.

    Args:
        name (str): plane name, unique within the family.
        start (DB.XYZ | tuple): bubble end of the plane.
        end (DB.XYZ | tuple): free end of the plane.
        view (DB.View): plan or elevation view the plane is drawn in.
        cut_vector (DB.XYZ, optional): direction normal to the drawn line in
            the view, defaults to the view direction.
        reference (str, optional): "Is Reference" setting, a key of
            ``query.REFERENCE_PLANE_REFERENCES`` such as ``"left"`` or ``"strong"``.
            Required for a plane that a host family aligns to.
        doc (DB.Document, optional): family document, defaults to the active one.

    Returns:
        (DB.ReferencePlane): the plane.

    Raises:
        PyRevitException: outside a family document or transaction, or for an
            unknown ``reference``.

    Important:
        Revit keeps ``"left"``, ``"center_left_right"``, ``"right"``,
        ``"front"``, ``"center_front_back"``, ``"back"``, ``"bottom"``,
        ``"center_elevation"`` and ``"top"`` on one plane per family. Giving one
        to a new plane resets the plane that had it to ``"not_a_reference"``
        without an error. ``"strong"``, ``"weak"`` and ``"not_a_reference"`` can
        be on many planes.

    Note:
        The ``query.REFERENCE_PLANE_REFERENCES`` values were checked in Revit
        2024 and 2026.
    """
    doc = doc or DOCS.doc
    _require_family_document(doc, "create reference planes")
    if reference is not None and reference not in query.REFERENCE_PLANE_REFERENCES:
        raise PyRevitException(
            "reference must be one of {}.".format(
                ", ".join(sorted(query.REFERENCE_PLANE_REFERENCES))
            )
        )
    plane = doc.FamilyCreate.NewReferencePlane(
        to_xyz(start), to_xyz(end), cut_vector or view.ViewDirection, view
    )
    plane.Name = name
    if reference is not None:
        plane.get_Parameter(DB.BuiltInParameter.ELEM_REFERENCE_NAME).Set(
            query.REFERENCE_PLANE_REFERENCES[reference]
        )
    return plane


def create_labelled_dimension(
    view, planes, start, end, label=None, equal_segments=False, doc=None
):
    """Dimension reference planes in a family, optionally driving a parameter.

    Args:
        view (DB.View): view the dimension is drawn in.
        planes (list[DB.ReferencePlane]): at least two planes, in dimension order.
        start (DB.XYZ | tuple): start of the dimension line.
        end (DB.XYZ | tuple): end of the dimension line.
        label (DB.FamilyParameter, optional): parameter that drives the
            distance between the two planes.
        equal_segments (bool, optional): keep the segments equal, which holds
            a plane centred between two others.
        doc (DB.Document, optional): family document, defaults to the active one.

    Returns:
        (DB.Dimension): the dimension.

    Raises:
        PyRevitException: outside a family document or transaction, with fewer
            than two planes, when ``label`` is given for more than two planes,
            or when ``equal_segments`` is set for fewer than three.

    Important:
        A label on a dimension of three or more planes labels every segment,
        so the family ends up twice as wide as the parameter. Label a
        two-plane dimension and add a second, unlabelled dimension through the
        centre plane with ``equal_segments=True``.
    """
    doc = doc or DOCS.doc
    _require_family_document(doc, "create dimensions")
    if len(planes) < 2:
        raise PyRevitException("A dimension needs at least two reference planes.")
    if equal_segments and len(planes) < 3:
        raise PyRevitException("equal_segments needs at least three reference planes.")
    if label is not None and len(planes) > 2:
        raise PyRevitException(
            "Label a two-plane dimension; add a separate dimension with "
            "equal_segments=True for the centre plane."
        )
    references = DB.ReferenceArray()
    for plane in planes:
        references.Append(plane.GetReference())
    line = DB.Line.CreateBound(to_xyz(start), to_xyz(end))
    dimension = doc.FamilyCreate.NewDimension(view, line, references)
    if equal_segments:
        dimension.AreSegmentsEqual = True
    if label is not None:
        dimension.FamilyLabel = label
    return dimension


def align_faces_to_planes(element, view, planes, tolerance=1e-6, doc=None):
    """Lock the planar faces of a family element to coincident reference planes.

    Every planar face that lies in one of ``planes`` gets an alignment
    constraint, so the element follows the planes when their dimensions change.

    Args:
        element (DB.Element): form such as an extrusion.
        view (DB.View): view the alignments are made in. A plan view reaches
            vertical faces, an elevation view reaches horizontal ones.
        planes (list[DB.ReferencePlane]): candidate planes.
        tolerance (float, optional): distance in feet within which a face counts
            as lying in a plane.
        doc (DB.Document, optional): family document, defaults to the active one.

    Returns:
        (list[str]): names of the planes that were aligned to a face.

    Note:
        A face that no plane contains is skipped. A point where two sloped
        faces meet has no face to align; give it a short flat edge longer than
        ``Application.ShortCurveTolerance``.
    """
    doc = doc or DOCS.doc
    _require_family_document(doc, "align faces")
    options = DB.Options()
    options.ComputeReferences = True
    options.View = view
    plane_geometry = [(plane, plane.GetPlane()) for plane in planes]
    aligned = []
    for geometry in element.get_Geometry(options):
        if not isinstance(geometry, DB.Solid):
            continue
        for face in geometry.Faces:
            if not isinstance(face, DB.PlanarFace):
                continue
            for plane, plane_def in plane_geometry:
                parallel = abs(abs(face.FaceNormal.DotProduct(plane_def.Normal)) - 1.0)
                distance = abs(
                    (face.Origin - plane_def.Origin).DotProduct(plane_def.Normal)
                )
                if parallel < tolerance and distance < tolerance:
                    doc.FamilyCreate.NewAlignment(
                        view, plane.GetReference(), face.Reference
                    )
                    aligned.append(plane.Name)
                    break
    return aligned


def load_family_document(family_doc, doc=None, name=None):
    """Load an open family document into a project or another family.

    A family document that was never saved loads under its document title,
    such as ``Family24``; pass ``name`` to rename the loaded family.

    Args:
        family_doc (DB.Document): the family document to load.
        doc (DB.Document, optional): target document, defaults to the active one.
        name (str, optional): name for the loaded family.

    Returns:
        (DB.Family): the loaded family, in ``doc``.

    Raises:
        PyRevitException: when ``family_doc`` is not a family document, when
            ``doc`` has an open transaction, when another family in ``doc``
            already has the requested ``name``, or when ``doc`` already has a
            family named like ``family_doc`` and ``name`` would rename it. The
            names are checked before loading, so nothing is loaded in those
            cases.

    Important:
        Call it without an open transaction on ``doc``: ``LoadFamily`` manages
        its own. The rename runs in a transaction of its own, which is rolled
        back if Revit rejects the name.
        Reloading replaces the ``Family`` object, so a ``Family`` kept from an
        earlier load is no longer valid.

    Note:
        Revit matches an incoming family by its document title, not by the
        name it was renamed to. Loading the same unsaved document again does
        not update the renamed family; it adds a new family under the title.
        The name check refuses that case instead of leaving the duplicate.
    """
    doc = doc or DOCS.doc
    if not family_doc.IsFamilyDocument:
        raise PyRevitException("load_family_document needs a family document.")
    if doc.IsModifiable:
        raise PyRevitException(
            "Loading a family document must run outside a transaction on the target."
        )
    if name and name != family_doc.Title:
        taken = set(
            existing.Name
            for existing in DB.FilteredElementCollector(doc).OfClass(DB.Family)
        )
        if name in taken:
            raise PyRevitException(
                "A family named {!r} already exists in the target document.".format(
                    name
                )
            )
        if family_doc.Title in taken:
            raise PyRevitException(
                "Loading would overwrite the existing family {!r} and rename it. "
                "Load without a name to update that family.".format(family_doc.Title)
            )
    _drain_finalizers_before_family_load()
    family = family_doc.LoadFamily(doc, FamilyLoaderOptionsHandler())
    if name and family.Name != name:
        rename = DB.Transaction(doc, "Rename loaded family")
        rename.Start()
        try:
            family.Name = name
            status = rename.Commit()
            if status != DB.TransactionStatus.Committed:
                raise PyRevitException(
                    "Revit did not apply the name {!r} to the loaded family "
                    "(transaction {}).".format(name, status)
                )
        except Exception:
            if rename.GetStatus() == DB.TransactionStatus.Started:
                rename.RollBack()
            raise
    return family
