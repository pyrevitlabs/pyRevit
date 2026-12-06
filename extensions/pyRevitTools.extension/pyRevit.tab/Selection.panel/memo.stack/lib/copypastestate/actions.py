# -*- coding: utf-8 -*-
"""Copy/Paste State actions, one class per view property that can be copied.

Note:
    The class name of an action is the slot name of its data file (see
    ``script.store_data``) and the data classes are pickled, so renaming either
    makes state copied before the change unreadable.
"""

# pylint: disable=import-error,invalid-name,broad-except,superfluous-parens
import math

from pyrevit import PyRevitException
from pyrevit import forms, script
from pyrevit import revit, DB, EXEC_PARAMS, framework
from pyrevit.coreutils import moduleutils
from pyrevit.coreutils import pyutils

from copypastestate import basetypes
from copypastestate.strings import text


logger = script.get_logger()


# =============================================================================


class ViewZoomPanStateData(object):
    """Pickled state of View Zoom/Pan State: view type, zoom corners and orientation."""

    def __init__(self, view_type, corner_pts, dir_orient):
        self._view_type = revit.serialize(view_type)
        self._corner_pts = [revit.serialize(x) for x in corner_pts]
        self._dir_orient = revit.serialize(dir_orient)

    @property
    def view_type(self):
        return self._view_type.deserialize()

    @property
    def corner_pts(self):
        return [x.deserialize() for x in self._corner_pts]

    @property
    def dir_orient(self):
        return self._dir_orient.deserialize()


@moduleutils.mark(basetypes.COPYPASTE_MARKER_PROPNAME)
class ViewZoomPanStateAction(basetypes.CopyPasteStateAction):
    """Copies and restores the active view's zoom, pan, and orientation.

    Supports plan, section, 3D, sheet, and drafting views.
    For 3D and section views, also stores the view orientation.
    """

    name = text("viewzoom_panstate_action_name")
    invalid_context_msg = "Type of active view is not supported"
    this_project = False

    def copy(self):
        active_view = revit.active_view
        active_ui_view = revit.uidoc.GetOpenUIViews()[0]

        dir_orient = None
        if isinstance(revit.active_view, DB.View3D):
            dir_orient = revit.active_view.GetOrientation()
        elif isinstance(revit.active_view, DB.ViewSection):
            dir_orient = revit.active_view.ViewDirection

        script.store_data(
            slot_name=self.__class__.__name__,
            data=ViewZoomPanStateData(
                view_type=active_view.ViewType,
                corner_pts=active_ui_view.GetZoomCorners(),
                dir_orient=dir_orient,
            ),
            this_project=False,
        )

    def paste(self):
        # load data
        vzps_data = script.load_data(
            slot_name=self.__class__.__name__, this_project=False
        )

        view_type = vzps_data.view_type
        vc1, vc2 = vzps_data.corner_pts
        dir_orient = vzps_data.dir_orient

        active_ui_view = revit.uidoc.GetOpenUIViews()[0]
        if not self.is_compatible_viewtype(revit.active_view, view_type):
            raise PyRevitException(
                text("view_type_mismatch").format(
                    vzps_data.view_type, revit.active_view.ViewType
                )
            )
        # load ViewOrientation3D
        if isinstance(revit.active_view, DB.View3D):
            if revit.active_view.IsLocked:
                raise PyRevitException(text("view_orientation_locked"))
            revit.active_view.SetOrientation(dir_orient)
        elif isinstance(revit.active_view, DB.ViewSection):
            angle = dir_orient.AngleTo(revit.active_view.ViewDirection)
            if not pyutils.almost_equal(angle, math.pi) and not pyutils.almost_equal(
                angle, 0
            ):
                raise PyRevitException(text("views_not_parallel"))
        active_ui_view.ZoomAndCenterRectangle(vc1, vc2)

    @staticmethod
    def validate_context():
        return revit.get_selection().is_empty and isinstance(
            revit.active_view,
            (DB.ViewPlan, DB.ViewSection, DB.View3D, DB.ViewSheet, DB.ViewDrafting),
        )


# =============================================================================


class SectionBox3DStateData(object):
    """Pickled state of 3D Section Box State: section box and view orientation."""

    def __init__(self, section_box, view_orientation):
        self._section_box = revit.serialize(section_box)
        self._view_orientation = revit.serialize(view_orientation)

    @property
    def section_box(self):
        return self._section_box.deserialize()

    @property
    def view_orientation(self):
        return self._view_orientation.deserialize()


@moduleutils.mark(basetypes.COPYPASTE_MARKER_PROPNAME)
class SectionBox3DStateAction(basetypes.CopyPasteStateAction):
    """Copies and restores the section box and orientation of a 3D view.

    Note:
        Revit refuses to reorient a locked 3D view, so pasting onto one applies
        only the section box and tells the user the orientation was kept.
    """

    name = text("sectionbox_3Dstate_action_name")
    invalid_context_msg = "You must be on a 3D view to copy and paste 3D section box."
    this_project = False

    def copy(self):
        section_box = revit.active_view.GetSectionBox()
        view_orientation = revit.active_view.GetOrientation()

        script.store_data(
            slot_name=self.__class__.__name__,
            data=SectionBox3DStateData(
                section_box=section_box, view_orientation=view_orientation
            ),
            this_project=False,
        )

    def paste(self):
        sb3d_data = script.load_data(
            slot_name=self.__class__.__name__, this_project=False
        )

        active_view = revit.active_view
        active_ui_view = revit.uidoc.GetOpenUIViews()[0]
        orientation_locked = active_view.IsLocked
        with revit.Transaction(text("paste_section_box")):
            active_view.SetSectionBox(sb3d_data.section_box)
            if not orientation_locked:
                active_view.SetOrientation(sb3d_data.view_orientation)
        active_ui_view.ZoomToFit()
        if orientation_locked:
            forms.alert(text("section_box_pasted_orientation_locked"))

    @staticmethod
    def validate_context():
        return isinstance(revit.active_view, DB.View3D)


# =============================================================================


class VisibilityGraphicsData(object):
    """Pickled state of Visibility Graphics: the view to take the settings from."""

    def __init__(self, source_viewid):
        self._source_viewid = revit.serialize(source_viewid)

    @property
    def source_viewid(self):
        return self._source_viewid.deserialize()


@moduleutils.mark(basetypes.COPYPASTE_MARKER_PROPNAME)
class VisibilityGraphicsAction(basetypes.CopyPasteStateAction):
    """Copies and applies visibility and graphics settings from another view.

    Uses the source view's parameters to update the active view.
    """

    name = text("visibility_graphics_action_name")
    invalid_context_msg = "View does not support Visibility Graphics settings"

    def copy(self):
        script.store_data(
            slot_name=self.__class__.__name__,
            data=VisibilityGraphicsData(
                source_viewid=revit.active_view.Id,
            ),
        )

    def paste(self):
        vg_data = script.load_data(slot_name=self.__class__.__name__)
        with revit.Transaction(text("paste_visibility_graphics")):
            revit.active_view.ApplyViewTemplateParameters(
                revit.doc.GetElement(vg_data.source_viewid)
            )

    @staticmethod
    def validate_context():
        return revit.get_selection().is_empty and not isinstance(
            revit.active_view, (DB.ViewSheet, DB.ViewSchedule)
        )


# =============================================================================


class CropRegionData(object):
    """Pickled state of Crop Region: crop shape or box and whether the crop is active.

    A split crop region is stored as the boundaries of all its regions and the
    fields of the `SplitCrop` needed to rebuild it. Data pickled by older releases
    has neither and reads as a crop that is not split.

    Important:
        Older releases unpickle this class from the same file and read the first
        boundary. The existing attributes must keep their names, and added ones
        must hold only values older releases can unpickle, not new classes.
    """

    def __init__(self, cropregion_curveloops, crop_bbox, is_active, split=None):
        first_loop = cropregion_curveloops[0] if cropregion_curveloops else None
        self._cropregion_curveloop = revit.serialize(first_loop)
        self._crop_bbox = revit.serialize(crop_bbox)
        self._is_active = is_active
        self._split_loops = None
        self._split = None
        if split:
            self._split = (split.is_horizontal, split.ranges, split.right_direction)
            self._split_loops = [revit.serialize(x) for x in cropregion_curveloops]

    @property
    def cropregion_curveloop(self):
        return self._cropregion_curveloop.deserialize()

    @property
    def split_loops(self):
        """Boundaries of all regions of a split crop, empty if it was not split."""
        return [x.deserialize() for x in getattr(self, "_split_loops", None) or []]

    @property
    def split(self):
        """`SplitCrop` of the copied crop, or None if it was not split."""
        fields = getattr(self, "_split", None)
        return SplitCrop(*fields) if fields else None

    @property
    def crop_bbox(self):
        return self._crop_bbox.deserialize()

    @property
    def is_active(self):
        return self._is_active


class SplitCrop(object):
    """Layout of a split crop region.

    Attributes:
        is_horizontal (bool): The regions sit side by side, not above each other.
        ranges (list[tuple[float, float]]): Start and end of each region as a
            fraction of the whole crop, in the order of the region indices.
        right_direction (tuple[float, float, float]): Model direction of the
            horizontal axis of the copied crop. The ranges only mean the same
            regions in a view whose crop has this axis.
    """

    def __init__(self, is_horizontal, ranges, right_direction):
        self.is_horizontal = is_horizontal
        self.ranges = ranges
        self.right_direction = right_direction


def read_split_crop(view):
    """Return the `SplitCrop` of a view, or None if its crop region is not split."""
    manager = view.GetCropRegionShapeManager()
    if not manager.Split:
        return None
    right = view.CropBox.Transform.BasisX
    return SplitCrop(
        is_horizontal=manager.IsSplitHorizontally,
        ranges=[
            (manager.GetSplitRegionMinimum(index), manager.GetSplitRegionMaximum(index))
            for index in range(manager.NumberOfSplitRegions)
        ],
        right_direction=(right.X, right.Y, right.Z),
    )


def fit_crop_box(view, points):
    """Resize the crop box of a view to enclose model ``points`` in its own plane."""
    crop_box = view.CropBox
    to_view = crop_box.Transform.Inverse
    local_points = [to_view.OfPoint(point) for point in points]
    crop_box.Min = DB.XYZ(
        min(p.X for p in local_points),
        min(p.Y for p in local_points),
        crop_box.Min.Z,
    )
    crop_box.Max = DB.XYZ(
        max(p.X for p in local_points),
        max(p.Y for p in local_points),
        crop_box.Max.Z,
    )
    view.CropBox = crop_box


def split_crop_region(manager, split):
    """Split an unsplit, rectangular crop region into the regions of ``split``.

    Important:
        Gaps are cut from the last to the first, so every call splits region 0.
        Revit 2026 does not place the fractions of a split of any later region
        relative to that region.
    """
    split_region = (
        manager.SplitRegionHorizontally
        if split.is_horizontal
        else manager.SplitRegionVertically
    )
    for index in range(len(split.ranges) - 1, 0, -1):
        remaining_end = split.ranges[index][1]
        split_region(
            0,
            split.ranges[index - 1][1] / remaining_end,
            split.ranges[index][0] / remaining_end,
        )


def paste_split_crop(view, loops, split):
    """Replace the crop of a view with a split crop region.

    The crop box carries the outline because Revit refuses to split a crop shape
    set with ``SetCropShape``. Must run inside a transaction.
    """
    view.CropBoxActive = True
    manager = view.GetCropRegionShapeManager()
    if manager.Split:
        manager.RemoveSplit()
    manager.RemoveCropRegionShape()
    view.Document.Regenerate()
    fit_crop_box(view, [curve.GetEndPoint(0) for loop in loops for curve in loop])
    view.Document.Regenerate()
    split_crop_region(manager, split)


def can_paste_crop(view, crop_data):
    """Tell whether the copied crop has the kind and orientation the view needs."""
    if isinstance(view, DB.View3D):
        return crop_data.crop_bbox is not None
    loop = crop_data.cropregion_curveloop
    if loop is None:
        return False
    if not loop.GetPlane().Normal.CrossProduct(view.ViewDirection).IsZeroLength():
        return False
    if not crop_data.split:
        return True
    copied_right = DB.XYZ(*crop_data.split.right_direction)
    return view.CropBox.Transform.BasisX.IsAlmostEqualTo(copied_right)


@moduleutils.mark(basetypes.COPYPASTE_MARKER_PROPNAME)
class CropRegionAction(basetypes.CopyPasteStateAction):
    """Copies and restores the crop region of views.

    Supports 3D views and other cropable views.
    Can apply the copied crop region to multiple selected views. Views the copied
    crop cannot go to (a 3D crop box in a 2D view, a 2D crop shape in a 3D view or
    in a view that is not parallel to it, a split crop in a view whose crop is
    rotated against the copied one) are left unchanged and listed.
    """

    name = text("crop_region_action_name")
    invalid_context_msg = "Activate a view or select at least one cropable viewport"
    this_project = False

    @staticmethod
    def get_cropable_views():
        """Return selected views that support crop regions.

        If no views are selected, return the active graphical view when it supports crop regions.
        """
        # py3 returns a filter object but py2 returns filtered list
        # list() makes it consistent
        # py2 filter does not support keyword arguments
        selected_views = revit.get_selection().only_views()
        if not selected_views:
            selected_views = [revit.uidoc.ActiveGraphicalView]
        return list(filter(revit.query.is_cropable_view, selected_views))

    @staticmethod
    def get_first_cropable_view():
        views = CropRegionAction.get_cropable_views()
        if views:
            return views[0]

    def copy(self):
        view = CropRegionAction.get_first_cropable_view()

        crop_bbox = cropregion_curve_loops = split = None
        if isinstance(view, DB.View3D):
            crop_bbox = view.CropBox
        else:
            cropregion_curve_loops = revit.query.get_crop_region(view)
            if cropregion_curve_loops:
                split = read_split_crop(view)

        if crop_bbox or cropregion_curve_loops:
            script.store_data(
                slot_name=self.__class__.__name__,
                data=CropRegionData(
                    cropregion_curveloops=cropregion_curve_loops,
                    crop_bbox=crop_bbox,
                    is_active=view.CropBoxActive,
                    split=split,
                ),
                this_project=False,
            )
        else:
            raise PyRevitException(text("crop_region_unreadable"))

    def paste(self):
        cr_data = script.load_data(
            slot_name=self.__class__.__name__, this_project=False
        )
        target_views, skipped_views = [], []
        for view in CropRegionAction.get_cropable_views():
            fits = can_paste_crop(view, cr_data)
            (target_views if fits else skipped_views).append(view)

        if target_views:
            with revit.Transaction(text("paste_crop_region")):
                for view in target_views:
                    CropRegionAction.apply_crop(view, cr_data)
            revit.uidoc.RefreshActiveView()

        if skipped_views:
            view_names = "\n".join(revit.query.get_name(v) for v in skipped_views)
            forms.alert("{}\n\n{}".format(text("crop_views_skipped"), view_names))

    @staticmethod
    def apply_crop(view, crop_data):
        """Apply the copied crop to a view that `can_paste_crop` accepts."""
        if isinstance(view, DB.View3D):
            view.CropBox = crop_data.crop_bbox
        elif crop_data.split:
            paste_split_crop(view, crop_data.split_loops, crop_data.split)
        else:
            manager = view.GetCropRegionShapeManager()
            if manager.Split:
                manager.RemoveSplit()
            revit.update.set_crop_region(view, crop_data.cropregion_curveloop)
        view.CropBoxActive = crop_data.is_active

    @staticmethod
    def validate_context():
        return CropRegionAction.get_first_cropable_view()


# =============================================================================


ALIGNMENT_CROPBOX = "Align to CROP BOX CORNER on Paste"
ALIGNMENT_BASEPOINT = "Align to BASE POINT on Paste"

ALIGNMENT_OPTIONS_COPY = [
    ALIGNMENT_CROPBOX,
    ALIGNMENT_BASEPOINT,
]

ALIGNMENT_CENTER = "Align to CENTER of Copied Crop Box"
ALIGNMENT_TOP_LEFT = "Align to TOP LEFT Corner of Copied Crop Box"
ALIGNMENT_TOP_RIGHT = "Align to TOP RIGHT Corner of Copied Crop Box"
ALIGNMENT_BOTTOM_LEFT = "Align to BOTTOM LEFT Corner of Copied Crop Box"
ALIGNMENT_BOTTOM_RIGHT = "Align to BOTTOM RIGHT Corner of Copied Crop Box"

ALIGNMENT_OPTIONS = [
    ALIGNMENT_CENTER,
    ALIGNMENT_TOP_LEFT,
    ALIGNMENT_TOP_RIGHT,
    ALIGNMENT_BOTTOM_LEFT,
    ALIGNMENT_BOTTOM_RIGHT,
]

ALIGNMENT_LABEL_KEYS = {
    ALIGNMENT_CROPBOX: "align_crop_box",
    ALIGNMENT_BASEPOINT: "align_base_point",
    ALIGNMENT_CENTER: "align_center",
    ALIGNMENT_TOP_LEFT: "align_top_left",
    ALIGNMENT_TOP_RIGHT: "align_top_right",
    ALIGNMENT_BOTTOM_LEFT: "align_bottom_left",
    ALIGNMENT_BOTTOM_RIGHT: "align_bottom_right",
}


def select_alignment(options):
    """Ask the user for one of the alignment ``options``.

    The options are English constants because the copied alignment is pickled and
    compared after pasting. Only their labels in the dialog are localized.

    Returns:
        str: The chosen option constant, or None when the dialog is cancelled.
    """
    option_by_label = {text(ALIGNMENT_LABEL_KEYS[option]): option for option in options}
    chosen_label = forms.CommandSwitchWindow.show(
        [text(ALIGNMENT_LABEL_KEYS[option]) for option in options],
        message=text("alignment_prompt"),
    )
    return option_by_label.get(chosen_label)


class ViewportPlacementData(object):
    """Pickled state of Viewport Placement: alignment mode, viewport center and offset."""

    def __init__(self, alignment, center, offset_uv):
        self._alignment = alignment
        self._center = revit.serialize(center)
        self._offset_uv = revit.serialize(offset_uv)

    @property
    def alignment(self):
        return self._alignment

    @property
    def center(self):
        return self._center.deserialize()

    @property
    def offset_uv(self):
        return self._offset_uv.deserialize()


@moduleutils.mark(basetypes.COPYPASTE_MARKER_PROPNAME)
class ViewportPlacementAction(basetypes.CopyPasteStateAction):
    """Copies and restores viewport placement on sheets.

    Supports alignment by crop box corners, center, and base point,
    with optional axis constraints.
    """

    name = text("viewport_placement_action_name")
    invalid_context_msg = "At least one viewport must be selected"
    this_project = False

    @staticmethod
    def calculate_offset(view, offset_uv, alignment):
        """Calculate the XY-distance between viewport center and specified corner.

        For usage in 'align by viewport corners' mode.

        Args:
            view (DB.View): view of the viewport to align
            offset_uv (DB.UV): half size of the view outline when it was copied
            alignment (str): alignment name (e.g. 'Top Left')

        Returns:
            DB.XYZ: distance between vp-center and specified corner
        """
        if alignment == ALIGNMENT_CENTER:
            return DB.XYZ.Zero
        else:
            outline = view.Outline
            current_offset = (outline.Max - outline.Min) / 2
            offset_uv = offset_uv - current_offset
            if alignment == ALIGNMENT_TOP_LEFT:
                return DB.XYZ(-offset_uv.U, offset_uv.V, 0)
            elif alignment == ALIGNMENT_TOP_RIGHT:
                return DB.XYZ(offset_uv.U, offset_uv.V, 0)
            elif alignment == ALIGNMENT_BOTTOM_RIGHT:
                return DB.XYZ(offset_uv.U, -offset_uv.V, 0)
            elif alignment == ALIGNMENT_BOTTOM_LEFT:
                return DB.XYZ(-offset_uv.U, -offset_uv.V, 0)

    @staticmethod
    def isolate_axis(viewport, new_center, mode=None):
        """Modify `new_center` so only one of the axes differs from the `viewport` center.

        Args:
            viewport (DB.Viewport): viewport to compare with
            new_center (DB.XYZ): a point to modify, in sheet coordinates like
                `viewport.GetBoxCenter()`, not relative to the title block
            mode (str, optional): 'X' or 'Y'. Defaults to None.

        Returns:
            DB.XYZ: modified point
        """
        if mode in ("X", "Y"):
            current_center = viewport.GetBoxCenter()
            if mode == "X":
                return DB.XYZ(new_center.X, current_center.Y, 0)
            else:
                return DB.XYZ(current_center.X, new_center.Y, 0)
        else:
            return new_center

    @staticmethod
    def hide_all_elements(view):
        """Hides all elements visible in provided view.

        Args:
            view (DB.View): view to search on

        Returns:
            list[DB.ElementId]: list of hidden element ids
        """
        # hide all elements in the view
        cl_view_elements = DB.FilteredElementCollector(
            view.Document, view.Id
        ).WhereElementIsNotElementType()
        elements_to_hide = [
            el.Id
            for el in cl_view_elements.ToElements()
            if not el.IsHidden(view) and el.CanBeHidden(view)
        ]
        if elements_to_hide:
            try:
                view.HideElements(framework.to_clr_list(DB.ElementId, elements_to_hide))
            except Exception as exc:
                logger.warning(exc)
        return elements_to_hide

    @staticmethod
    def unhide_elements(view, element_ids):
        """Unhide elements in a view.

        Args:
            view (DB.View): view to apply visibility changes
            element_ids (list[DB.ElementId]): list of element ids to unhide
        """
        if element_ids:
            try:
                view.UnhideElements(framework.to_clr_list(DB.ElementId, element_ids))
            except Exception as exc:
                logger.warning(exc)

    @staticmethod
    def activate_cropbox(view):
        """Make cropbox active and visible in a view.

        Args:
            view (DB.View): view to apply changes

        Returns:
            (bool, bool, int): previous values of CropBoxActive, CropBoxVisible
                               and "Annotation Crop Active"
        """
        cboxannoparam = view.get_Parameter(
            DB.BuiltInParameter.VIEWER_ANNOTATION_CROP_ACTIVE
        )
        current_active = view.CropBoxActive
        current_visible = view.CropBoxVisible
        current_annotations = cboxannoparam.AsInteger()
        # making sure the cropbox is active.
        view.CropBoxActive = True
        view.CropBoxVisible = True
        if not cboxannoparam.IsReadOnly:
            cboxannoparam.Set(0)
        return current_active, current_visible, current_annotations

    @staticmethod
    def recover_cropbox(view, saved_values):
        """Recover saved cropbox visibility.

        Args:
            view (DB.View): view to apply changes
            saved_values ((bool, bool, int)): saved values of CropBoxActive,
                CropBoxVisible and "Annotation Crop Active"
        """
        saved_active, saved_visible, saved_annotations = saved_values
        cboxannoparam = view.get_Parameter(
            DB.BuiltInParameter.VIEWER_ANNOTATION_CROP_ACTIVE
        )
        view.CropBoxActive = saved_active
        view.CropBoxVisible = saved_visible
        if not cboxannoparam.IsReadOnly:
            cboxannoparam.Set(saved_annotations)

    @staticmethod
    def get_title_block_placement(viewport):
        """Search for a TitleBlock on a viewport sheet.

        Returns TitleBlock location on sheet if there is exactly one.

        Args:
            viewport (DB.Viewport): viewport to get sheet from

        Returns:
            DB.XYZ: TitleBlock location or DB.XYZ.Zero
        """
        sheet = viewport.Document.GetElement(viewport.SheetId)
        cl = (
            DB.FilteredElementCollector(sheet.Document, sheet.Id)
            .WhereElementIsNotElementType()
            .OfCategory(DB.BuiltInCategory.OST_TitleBlocks)
        )
        title_blocks = cl.ToElements()
        if len(title_blocks) == 1:
            return title_blocks[0].Location.Point
        else:
            return DB.XYZ.Zero

    @staticmethod
    def detach_scope_box(view):
        """Detach the scope box that controls the crop of a view.

        Revit refuses to set a crop shape on a view whose crop is controlled
        by a scope box, so base point mode must detach it first.

        Args:
            view (DB.View): view to apply changes

        Returns:
            DB.ElementId: scope box to hand back to attach_scope_box,
                or None if the view has no detachable scope box
        """
        scope_box_param = view.get_Parameter(
            DB.BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP
        )
        if scope_box_param is None or scope_box_param.IsReadOnly:
            return None
        scope_box_id = scope_box_param.AsElementId()
        if scope_box_id == DB.ElementId.InvalidElementId:
            return None
        scope_box_param.Set(DB.ElementId.InvalidElementId)
        return scope_box_id

    @staticmethod
    def attach_scope_box(view, scope_box_id):
        """Re-attach a scope box detached by detach_scope_box.

        Removes the temporary crop shape first, because Revit keeps the scope
        box parameter read-only while a crop shape is set.

        Args:
            view (DB.View): view to apply changes
            scope_box_id (DB.ElementId): value returned by detach_scope_box
        """
        view.GetCropRegionShapeManager().RemoveCropRegionShape()
        view.get_Parameter(DB.BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP).Set(
            scope_box_id
        )

    @staticmethod
    def zero_cropbox(view):
        """Generate a rectangular curve loop parallel to a provided view.

        The loop is in model coordinates (0,0; 0,1; 1,1; 1,0).

        Args:
            view (DB.View): view, to which the curves should be projected

        Returns:
            DB.CurveLoop: result curve loop
        """
        # model points (lower left and upper right corners)
        p1 = DB.XYZ(0, 0, 0)
        p3 = DB.XYZ(1, 1, 1)
        # uv's of model points projected to a view
        uv1 = revit.units.project_to_viewport(p1, view)
        uv3 = revit.units.project_to_viewport(p3, view)
        # uv's of upper left and lower right corners of rectangle
        uv2 = DB.UV(uv1.U, uv3.V)
        uv4 = DB.UV(uv3.U, uv1.V)
        # project all points back to model coordinates
        p2 = revit.units.project_to_world(uv2, view)
        p4 = revit.units.project_to_world(uv4, view)
        p1 = revit.units.project_to_world(
            revit.units.project_to_viewport(p1, view), view
        )
        p3 = revit.units.project_to_world(
            revit.units.project_to_viewport(p3, view), view
        )
        # create lines between points
        l1 = DB.Line.CreateBound(p1, p2)
        l2 = DB.Line.CreateBound(p2, p3)
        l3 = DB.Line.CreateBound(p3, p4)
        l4 = DB.Line.CreateBound(p4, p1)
        # generate curve loop
        crv_loop = DB.CurveLoop()
        for crv in (l1, l2, l3, l4):
            crv_loop.Append(crv)
        return crv_loop

    def copy(self):
        viewports = revit.get_selection().include(DB.Viewport)
        if len(viewports) != 1:
            raise PyRevitException(text("one_viewport_required"))
        viewport = viewports[0]
        view = revit.doc.GetElement(viewport.ViewId)

        title_block_pt = ViewportPlacementAction.get_title_block_placement(viewport)

        if view.ViewType in [DB.ViewType.DraftingView, DB.ViewType.Legend]:
            alignment = ALIGNMENT_CROPBOX
        else:
            alignment = select_alignment(ALIGNMENT_OPTIONS_COPY)

        if not alignment:
            return

        with revit.DryTransaction("Activate & Read Cropbox, Copy Center"):
            if alignment == ALIGNMENT_BASEPOINT:
                ViewportPlacementAction.detach_scope_box(view)
                revit.update.set_crop_region(
                    view, ViewportPlacementAction.zero_cropbox(view)
                )
            # use cropbox as alignment if it active
            if alignment == ALIGNMENT_BASEPOINT or view.CropBoxActive:
                ViewportPlacementAction.activate_cropbox(view)
                ViewportPlacementAction.hide_all_elements(view)
                revit.doc.Regenerate()

            if alignment == ALIGNMENT_CROPBOX:
                outline = view.Outline
                offset_uv = (outline.Max - outline.Min) / 2
            center = viewport.GetBoxCenter() - title_block_pt

        script.store_data(
            slot_name=self.__class__.__name__,
            data=ViewportPlacementData(
                alignment=alignment,
                center=center,
                offset_uv=offset_uv if alignment == ALIGNMENT_CROPBOX else None,
            ),
            this_project=False,
        )

    def paste(self):
        vp_data = script.load_data(
            slot_name=self.__class__.__name__, this_project=False
        )

        viewports = revit.get_selection().include(DB.Viewport)
        align_axis = None
        if EXEC_PARAMS.config_mode:
            align_axis = forms.CommandSwitchWindow.show(
                ["X", "Y", "XY"], message=text("axis_prompt")
            )
        # read saved values
        alignment = vp_data.alignment
        center = vp_data.center
        offset_uv = vp_data.offset_uv
        if alignment == ALIGNMENT_CROPBOX:
            corner_alignment = select_alignment(ALIGNMENT_OPTIONS)

        with revit.TransactionGroup(text("paste_viewport_location")):
            for viewport in viewports:
                view = revit.doc.GetElement(viewport.ViewId)
                title_block_pt = ViewportPlacementAction.get_title_block_placement(
                    viewport
                )
                crop_region_current = None
                scope_box_id_current = None
                cropbox_values_current = None
                hidden_elements = None
                # set temporary settings: hide elements, set cropbox visibility
                #  if cropbox is not active, do nothing (use visible elements)
                if alignment == ALIGNMENT_BASEPOINT or view.CropBoxActive:
                    with revit.Transaction("Temporary settings"):
                        # 'base point' mode - set cropbox to 'zero' temporary
                        if alignment == ALIGNMENT_BASEPOINT:
                            crop_region_current = revit.query.get_crop_region(view)
                            scope_box_id_current = (
                                ViewportPlacementAction.detach_scope_box(view)
                            )
                            revit.update.set_crop_region(
                                view, ViewportPlacementAction.zero_cropbox(view)
                            )
                        cropbox_values_current = (
                            ViewportPlacementAction.activate_cropbox(view)
                        )
                        hidden_elements = ViewportPlacementAction.hide_all_elements(
                            view
                        )

                with revit.Transaction("Apply Viewport Placement"):
                    new_center = center
                    # 'crop box' mode - align to vp corner if necessary
                    if alignment == ALIGNMENT_CROPBOX and corner_alignment:
                        offset_xyz = ViewportPlacementAction.calculate_offset(
                            view, offset_uv, corner_alignment
                        )
                        new_center += offset_xyz
                    # isolate alignment by x- or y-axis if necessary
                    new_center = ViewportPlacementAction.isolate_axis(
                        viewport, new_center + title_block_pt, align_axis
                    )
                    # apply new viewport position
                    viewport.SetBoxCenter(new_center)
                # unset temporary values
                if crop_region_current:
                    with revit.Transaction("Recover crop region form"):
                        revit.update.set_crop_region(view, crop_region_current)
                if scope_box_id_current is not None:
                    with revit.Transaction("Recover scope box"):
                        ViewportPlacementAction.attach_scope_box(
                            view, scope_box_id_current
                        )
                if cropbox_values_current:
                    with revit.Transaction("Recover crop region values"):
                        ViewportPlacementAction.recover_cropbox(
                            view, cropbox_values_current
                        )
                if hidden_elements:
                    with revit.Transaction("Recover hidden elements"):
                        ViewportPlacementAction.unhide_elements(view, hidden_elements)

    @staticmethod
    def validate_context():
        return revit.get_selection().include(DB.Viewport)


# =============================================================================


class FilterOverridesData(object):
    """Pickled state of Filter Overrides: the source view and the filters to copy."""

    def __init__(self, source_viewid, filter_ids):
        self._source_viewid = revit.serialize(source_viewid)
        self._filter_ids = [revit.serialize(x) for x in filter_ids]

    @property
    def source_viewid(self):
        return self._source_viewid.deserialize()

    @property
    def filter_ids(self):
        return [x.deserialize() for x in self._filter_ids]


@moduleutils.mark(basetypes.COPYPASTE_MARKER_PROPNAME)
class FilterOverridesAction(basetypes.CopyPasteStateAction):
    """Copies and applies filter graphic overrides to views or view templates.

    Skips views where filter visibility and graphics are controlled
    by the applied view template.
    """

    name = text("filter_overrides_action_name")
    invalid_context_msg = ""

    @staticmethod
    def get_suitable_views():
        selected_views = revit.get_selection().only_views()
        if not selected_views:
            selected_views = [revit.uidoc.ActiveGraphicalView]
        return [view for view in selected_views if view.AreGraphicsOverridesAllowed()]

    @staticmethod
    def controlled_by_template(view):
        if view.ViewTemplateId != DB.ElementId.InvalidElementId:
            view_template = view.Document.GetElement(view.ViewTemplateId)
            non_controlled_params = view_template.GetNonControlledTemplateParameterIds()
            # check if filters are controlled by template
            if (
                DB.ElementId(DB.BuiltInParameter.VIS_GRAPHICS_FILTERS)
                not in non_controlled_params
            ):
                return True
        return False

    def copy(self):
        views = FilterOverridesAction.get_suitable_views()
        if views:
            view = views[0]
            view_filters = revit.query.get_view_filters(view)
            if not view_filters:
                raise PyRevitException(text("no_filters_on_view"))

            selected_filters = forms.SelectFromList.show(
                view_filters,
                name_attr="Name",
                title=text("filters_dialog_title"),
                button_name=text("filters_dialog_button"),
                multiselect=True,
            )

            if not selected_filters:
                raise PyRevitException(text("no_filters_selected"))

            script.store_data(
                slot_name=self.__class__.__name__,
                data=FilterOverridesData(
                    source_viewid=view.Id, filter_ids=[f.Id for f in selected_filters]
                ),
            )

    def paste(self):
        fo_data = script.load_data(slot_name=self.__class__.__name__)

        source_view = revit.doc.GetElement(fo_data.source_viewid)
        source_filter_ids = fo_data.filter_ids

        # to view template or to selected view
        paste_target = forms.CommandSwitchWindow.show(
            [text("paste_target_view"), text("paste_target_templates")],
            message=text("paste_target_prompt"),
        )
        if not paste_target:
            script.exit()
        if paste_target == text("paste_target_templates"):
            views = forms.select_viewtemplates()
        else:
            views = FilterOverridesAction.get_suitable_views()
            views = [view for view in views if view.Id != source_view.Id]
            views_controlled_by_template = [
                x for x in views if FilterOverridesAction.controlled_by_template(x)
            ]
            if views_controlled_by_template:
                forms.alert(text("views_with_template_skipped"))
        if not views:
            raise PyRevitException(text("no_suitable_views"))

        # check if there are views controlled by template
        with revit.TransactionGroup(text("paste_filter_overrides")):
            for view in views:
                with revit.Transaction("Paste filter"):
                    # check if filters are controlled by template
                    if FilterOverridesAction.controlled_by_template(view):
                        logger.warning(
                            "Skip view '{}'".format(revit.query.get_name(view))
                        )
                        continue

                    view_filters_ids = view.GetFilters()
                    for filter_id in source_filter_ids:
                        # remove filter override if exists
                        if filter_id in view_filters_ids:
                            view.RemoveFilter(filter_id)
                        # add new fitler override
                        filter_overrides = source_view.GetFilterOverrides(filter_id)
                        view.SetFilterOverrides(filter_id, filter_overrides)

    @staticmethod
    def validate_context():
        return bool(FilterOverridesAction.get_suitable_views())
