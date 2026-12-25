# -*- coding: utf-8 -*-
"""Wipe options: which elements each option of Wipe Model Components deletes.

Every option is a `WipeAction` whose `collect` returns the elements to delete
at the moment the option runs; the button script deletes them and reports.
Options in `ACTIONS` are listed in the order they run.
"""

from functools import partial

# pylint: disable=import-error,invalid-name,broad-except
from pyrevit import script
from pyrevit import HOST_APP
from pyrevit import revit, DB, UI
from pyrevit.compat import get_elementid_value_func

logger = script.get_logger()

READONLY_VIEWS = [
    DB.ViewType.ProjectBrowser,
    DB.ViewType.SystemBrowser,
    DB.ViewType.Undefined,
    DB.ViewType.DrawingSheet,
    DB.ViewType.Internal,
]

VIEWREF_PREFIX = {
    DB.ViewType.CeilingPlan: "Reflected Ceiling Plan: ",
    DB.ViewType.FloorPlan: "Floor Plan: ",
    DB.ViewType.EngineeringPlan: "Structural Plan: ",
    DB.ViewType.DraftingView: "Drafting View: ",
    DB.ViewType.Section: "Section: ",
    DB.ViewType.ThreeD: "3D View: ",
}

VIEW_KINDS = [
    ("floor_plans", DB.ViewPlan, DB.ViewType.FloorPlan),
    ("ceiling_plans", DB.ViewPlan, DB.ViewType.CeilingPlan),
    ("engineering_plans", DB.ViewPlan, DB.ViewType.EngineeringPlan),
    ("area_plans", DB.ViewPlan, DB.ViewType.AreaPlan),
    ("3d_views", DB.View3D, DB.ViewType.ThreeD),
    ("drafting_views", DB.ViewDrafting, None),
    ("sections", DB.ViewSection, DB.ViewType.Section),
    ("detail_views", DB.ViewSection, DB.ViewType.Detail),
    ("elevations", DB.ViewSection, DB.ViewType.Elevation),
]


class WipeSkipped(Exception):
    """Raised by a collector when its option cannot run; carries the message key."""

    def __init__(self, message_key):
        super(WipeSkipped, self).__init__(message_key)
        self.message_key = message_key


class WipeAction(object):
    """One option of the wipe list.

    Attributes:
        key (str): resource key of the option label; also identifies the option.
        collect (callable): returns the elements to delete when the option runs,
            or raises `WipeSkipped`. None for an option that deletes nothing.
        runs_first (bool): the option runs before every option without it,
            because those options act on what it leaves behind (for example,
            elevation markers become empty once the elevations are deleted).
        prepare (callable): run inside the delete transaction, before deleting.
        label_args (tuple): values formatted into the label.
    """

    def __init__(self, key, collect, runs_first=False, prepare=None, label_args=()):
        self.key = key
        self.collect = collect
        self.runs_first = runs_first
        self.prepare = prepare
        self.label_args = label_args


def keep_valid(elements, is_removable):
    """Return the elements `is_removable` accepts; one whose check raises is kept out."""
    removable = []
    for element in elements:
        try:
            if is_removable(element):
                removable.append(element)
        except Exception:
            logger.debug("Check failed for element %s.", element.Id, exc_info=True)
    return removable


def _elements_of_category(builtin_category):
    return list(
        DB.FilteredElementCollector(revit.doc)
        .OfCategory(builtin_category)
        .WhereElementIsNotElementType()
        .ToElements()
    )


def _open_view_ids():
    get_elementid_value = get_elementid_value_func()
    return {
        get_elementid_value(uiview.ViewId) for uiview in revit.uidoc.GetOpenUIViews()
    }


def _keynote_legend_category_id():
    return DB.Category.GetCategory(revit.doc, DB.BuiltInCategory.OST_KeynoteTags).Id


def _name(element):
    return revit.query.get_name(element)


def post_purge_unused():
    """Ask Revit to open Purge Unused once the running command has ended."""
    command_id = UI.RevitCommandId.LookupPostableCommandId(
        UI.PostableCommand.PurgeUnused
    )
    HOST_APP.uiapp.PostCommand(command_id)


def collect_constraints():
    return _elements_of_category(DB.BuiltInCategory.OST_Constraints)


def collect_view_constraints():
    return keep_valid(
        collect_constraints(), lambda constraint: constraint.View is not None
    )


def ungroup_all_groups():
    for group in revit.query.get_elements_by_class(DB.Group):
        group.UngroupMembers()


def collect_group_types():
    attached_detail_groups = DB.ElementId(
        DB.BuiltInCategory.OST_IOSAttachedDetailGroups
    )
    return keep_valid(
        revit.query.get_types_by_class(DB.GroupType),
        lambda group_type: group_type.Category.Id != attached_detail_groups,
    )


def collect_external_links():
    """Return the Revit and CAD link types listed in the saved model file.

    Raises:
        WipeSkipped: the model has no file yet, or its transmission data
            cannot be read.
    """
    if not revit.doc.PathName:
        raise WipeSkipped("message_links_need_saved_model")
    try:
        model_path = DB.ModelPathUtils.ConvertUserVisiblePathToModelPath(
            revit.doc.PathName
        )
        transmission_data = DB.TransmissionData.ReadTransmissionData(model_path)
        reference_ids = transmission_data.GetAllExternalFileReferenceIds()
    except Exception:
        logger.debug("Transmission data could not be read.", exc_info=True)
        raise WipeSkipped("message_links_need_saved_model")
    links = [revit.doc.GetElement(reference_id) for reference_id in reference_ids]
    return keep_valid(
        links, lambda link: isinstance(link, (DB.RevitLinkType, DB.CADLinkType))
    )


def collect_sheets():
    open_view_ids = _open_view_ids()
    get_elementid_value = get_elementid_value_func()
    return keep_valid(
        _elements_of_category(DB.BuiltInCategory.OST_Sheets),
        lambda sheet: (
            isinstance(sheet, DB.ViewSheet)
            and get_elementid_value(sheet.Id) not in open_view_ids
        ),
    )


def collect_unnamed_reference_planes():
    return [
        plane
        for plane in _elements_of_category(DB.BuiltInCategory.OST_CLines)
        if not plane.get_Parameter(DB.BuiltInParameter.DATUM_TEXT).AsString()
    ]


def collect_materials():
    return keep_valid(
        _elements_of_category(DB.BuiltInCategory.OST_Materials),
        lambda material: "poche" not in material.Name.lower(),
    )


def collect_render_materials():
    return [
        material
        for material in _elements_of_category(DB.BuiltInCategory.OST_Materials)
        if material.Name.startswith("Render Material")
    ]


def collect_imported_line_patterns():
    return [
        pattern
        for pattern in revit.query.get_types_by_class(DB.LinePatternElement)
        if pattern.Name.lower().startswith("import")
    ]


def get_referenced_view_names():
    """Return the target view names of every reference viewer, with type prefix."""
    viewers = _elements_of_category(DB.BuiltInCategory.OST_ReferenceViewer)
    return {
        viewer.get_Parameter(
            DB.BuiltInParameter.REFERENCE_VIEWER_TARGET_VIEW
        ).AsValueString()
        for viewer in viewers
    }


def get_sheeted_view_ids():
    return [
        viewport.ViewId for viewport in revit.query.get_elements_by_class(DB.Viewport)
    ]


def _is_referenced(view, referenced_view_names):
    referencing_sheet = view.get_Parameter(DB.BuiltInParameter.VIEW_REFERENCING_SHEET)
    referencing_detail = view.get_Parameter(DB.BuiltInParameter.VIEW_REFERENCING_DETAIL)
    if (
        referencing_sheet
        and referencing_detail
        and referencing_sheet.AsString() != ""
        and referencing_detail.AsString() != ""
    ):
        return True
    prefix = VIEWREF_PREFIX.get(view.ViewType, "")
    return (prefix + _name(view)) in referenced_view_names


def _is_sheeted(view, sheeted_view_ids):
    related_ids = [view.Id] + list(view.GetDependentViewIds())
    return any(view_id in sheeted_view_ids for view_id in related_ids)


def _is_protected_view(view, open_view_ids):
    get_elementid_value = get_elementid_value_func()
    return (
        view.ViewType in READONLY_VIEWS
        or view.IsTemplate
        or "<" in _name(view)
        or get_elementid_value(view.Id) in open_view_ids
    )


def collect_views(view_class, view_type, keep_referenced=False, keep_sheeted=False):
    """Return the views of a class and type that the option may delete.

    Open views, templates, browser and sheet views, the default `{3D}` view and
    views whose name holds `<` are always kept. `keep_referenced` also keeps
    views a sheet or a reference viewer points to; `keep_sheeted` keeps views
    placed on a sheet, directly or through a dependent view.
    """
    open_view_ids = _open_view_ids()
    referenced_view_names = get_referenced_view_names()
    sheeted_view_ids = get_sheeted_view_ids()

    def is_removable(view):
        if view_type and view.ViewType != view_type:
            return False
        if _is_protected_view(view, open_view_ids):
            return False
        if view.ViewType == DB.ViewType.ThreeD and _name(view) == "{3D}":
            return False
        if keep_referenced and _is_referenced(view, referenced_view_names):
            return False
        if keep_sheeted and _is_sheeted(view, sheeted_view_ids):
            return False
        return True

    return keep_valid(
        revit.query.get_elements_by_class(view_class),
        lambda view: isinstance(view, view_class) and is_removable(view),
    )


def _is_keynote_legend(view, keynote_category_id):
    return (
        isinstance(view, DB.ViewSchedule)
        and view.Definition.CategoryId == keynote_category_id
    )


def collect_schedules():
    open_view_ids = _open_view_ids()
    keynote_category_id = _keynote_legend_category_id()
    return keep_valid(
        revit.query.get_elements_by_class(DB.ViewSchedule),
        lambda schedule: (
            not _is_protected_view(schedule, open_view_ids)
            and not _is_keynote_legend(schedule, keynote_category_id)
        ),
    )


def collect_legends():
    """Return legends that are not open, and every keynote legend."""
    open_view_ids = _open_view_ids()
    keynote_category_id = _keynote_legend_category_id()

    def is_removable(view):
        if view.ViewType == DB.ViewType.Legend:
            return not _is_protected_view(view, open_view_ids)
        return _is_keynote_legend(view, keynote_category_id)

    return keep_valid(revit.query.get_elements_by_class(DB.View), is_removable)


def collect_view_templates():
    return keep_valid(
        revit.query.get_elements_by_class(DB.View),
        lambda view: view.IsTemplate and view.ViewType not in READONLY_VIEWS,
    )


def collect_empty_elevation_markers():
    return keep_valid(
        revit.query.get_elements_by_class(DB.ElevationMarker),
        lambda marker: marker.CurrentViewCount == 0,
    )


def collect_fill_patterns(target):
    return [
        pattern
        for pattern in revit.query.get_elements_by_class(DB.FillPatternElement)
        if pattern.GetFillPattern().Target == target
    ]


def collect_workset_elements(workset_id):
    workset_filter = DB.ElementWorksetFilter(workset_id, False)
    return list(
        DB.FilteredElementCollector(revit.doc).WherePasses(workset_filter).ToElements()
    )


def _view_actions():
    """Return the view options in the order they run.

    Important:
        Every unreferenced option, then every unsheeted one, must run before
        the options that delete all views of a kind. Deleting plans first
        removes the references that protect other views from the
        unreferenced options.
    """
    variants = [
        ("option_unreferenced_", {"keep_referenced": True}),
        ("option_unsheeted_", {"keep_sheeted": True}),
        ("option_views_", {}),
    ]
    actions = [
        WipeAction(
            prefix + kind,
            partial(collect_views, view_class, view_type, **keep),
            True,
        )
        for prefix, keep in variants
        for kind, view_class, view_type in VIEW_KINDS
    ]
    actions.append(
        WipeAction("option_views_all", partial(collect_views, DB.View, None), True)
    )
    return actions


PURGE_UNUSED = WipeAction("option_purge_unused", None)

ACTIONS = (
    [
        WipeAction("option_constraints", collect_constraints, True),
        WipeAction("option_view_constraints", collect_view_constraints, True),
        WipeAction("option_external_links", collect_external_links, True),
        WipeAction(
            "option_rooms",
            partial(_elements_of_category, DB.BuiltInCategory.OST_Rooms),
            True,
        ),
        WipeAction(
            "option_areas",
            partial(_elements_of_category, DB.BuiltInCategory.OST_Areas),
            True,
        ),
    ]
    + _view_actions()
    + [
        WipeAction("option_schedules", collect_schedules, True),
        WipeAction("option_legends", collect_legends, True),
        WipeAction("option_groups", collect_group_types, prepare=ungroup_all_groups),
        WipeAction("option_sheets", collect_sheets),
        WipeAction(
            "option_room_separation_lines",
            partial(_elements_of_category, DB.BuiltInCategory.OST_RoomSeparationLines),
        ),
        WipeAction(
            "option_area_separation_lines",
            partial(_elements_of_category, DB.BuiltInCategory.OST_AreaSchemeLines),
        ),
        WipeAction(
            "option_scope_boxes",
            partial(_elements_of_category, DB.BuiltInCategory.OST_VolumeOfInterest),
        ),
        WipeAction(
            "option_reference_planes",
            partial(_elements_of_category, DB.BuiltInCategory.OST_CLines),
        ),
        WipeAction("option_unnamed_reference_planes", collect_unnamed_reference_planes),
        WipeAction("option_materials", collect_materials),
        WipeAction("option_render_materials", collect_render_materials),
        WipeAction("option_imported_line_patterns", collect_imported_line_patterns),
        WipeAction("option_view_templates", collect_view_templates),
        WipeAction("option_elevation_markers", collect_empty_elevation_markers),
        WipeAction(
            "option_filters",
            partial(revit.query.get_elements_by_class, DB.FilterElement),
        ),
        WipeAction(
            "option_model_patterns",
            partial(collect_fill_patterns, DB.FillPatternTarget.Model),
        ),
        WipeAction(
            "option_drafting_patterns",
            partial(collect_fill_patterns, DB.FillPatternTarget.Drafting),
        ),
        PURGE_UNUSED,
    ]
)


def get_wipe_actions():
    """Return every wipe option in run order, plus one per user workset.

    The workset options exist only in a workshared model and are built from
    the worksets present when the button runs.
    """
    actions = list(ACTIONS)
    if revit.doc.IsWorkshared:
        worksets = DB.FilteredWorksetCollector(revit.doc).OfKind(
            DB.WorksetKind.UserWorkset
        )
        for workset in worksets:
            actions.insert(
                -1,
                WipeAction(
                    "option_workset_elements",
                    partial(collect_workset_elements, workset.Id),
                    label_args=(workset.Name,),
                ),
            )
    return actions
