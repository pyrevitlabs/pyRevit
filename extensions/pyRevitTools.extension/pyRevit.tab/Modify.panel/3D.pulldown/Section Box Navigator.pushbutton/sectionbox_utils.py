from pyrevit import revit
from pyrevit import DB
from pyrevit.compat import get_elementid_value_func, get_elementid_from_value_func
from pyrevit.coreutils import math

from sectionbox_viewrange import build_view_range, is_ceiling_plan, plane_elevations
from sectionbox_viewrange_rules import aligned_elevations

get_elementid_value = get_elementid_value_func()
get_elementid_from_value = get_elementid_from_value_func()

ALIGNMENT_TOLERANCE = 1e-6


def format_amount(value):
    """Format a length amount with up to three decimals, the same on every engine.

    ``str(round(value, 3))`` prints ``2.2970000000000002`` on IronPython 3.4.
    The value goes through ``float`` because IronPython 2.7 refuses a ``.3f``
    precision for an ``int``.
    """
    text = "{:.3f}".format(float(value)).rstrip("0")
    return text + "0" if text.endswith(".") else text


def is_2d_view(view, only_plan=False):
    """Check if a view is a 2D view (plan, elevation, section)."""

    if isinstance(view, DB.ViewPlan):
        return True

    if only_plan:
        return False

    return view.ViewType in (
        DB.ViewType.Section,
        DB.ViewType.Elevation,
    )


def get_view_range_and_crop(view, doc):
    """Extract view range and crop box information from a 2D view."""
    view_type = view.ViewType

    # For floor, ceiling, ... use view range
    if isinstance(view, DB.ViewPlan):
        view_range = view.GetViewRange()
        top_level_id = view_range.GetLevelId(DB.PlanViewPlane.TopClipPlane)
        top_offset = view_range.GetOffset(DB.PlanViewPlane.TopClipPlane)
        bottom_level_id = view_range.GetLevelId(DB.PlanViewPlane.BottomClipPlane)
        bottom_offset = view_range.GetOffset(DB.PlanViewPlane.BottomClipPlane)

        top_level = doc.GetElement(top_level_id)
        bottom_level = doc.GetElement(bottom_level_id)

        top_elevation = top_level.Elevation + top_offset if top_level else None
        bottom_elevation = (
            bottom_level.Elevation + bottom_offset if bottom_level else None
        )

        # Get crop box if active
        crop_box = None
        if view.CropBoxActive:
            crop_box = view.CropBox

        return {
            "top_elevation": top_elevation,
            "bottom_elevation": bottom_elevation,
            "crop_box": crop_box,
            "view": view,
            "is_section": False,
        }

    # For sections and elevations, just use the crop box directly
    elif view_type in [DB.ViewType.Section, DB.ViewType.Elevation]:
        if not view.CropBoxActive:
            return None

        crop_box = view.CropBox

        return {
            "crop_box": crop_box,
            "view": view,
            "is_section": True,
        }

    return None


def get_crop_element(doc, view):
    # https://jeremytammik.github.io/tbc/a/1622_get_crop_box_for_view.html
    provider = DB.ParameterValueProvider(DB.ElementId(DB.BuiltInParameter.ID_PARAM))
    rule = DB.FilterElementIdRule(provider, DB.FilterNumericEquals(), view.Id)
    param_filter = DB.ElementParameterFilter(rule)
    collector = (
        DB.FilteredElementCollector(doc).WherePasses(param_filter).ToElementIds()
    )
    if collector:
        for id in collector:
            if id != view.Id:
                return doc.GetElement(id)


def compute_rotation_angle(section_box, view):
    # 3D box X-axis projected to XY
    bx = section_box.Transform.BasisX
    angle_box = math.atan2(bx.Y, bx.X)

    # View X-axis in world
    vx = view.CropBox.Transform.BasisX
    angle_view = math.atan2(vx.Y, vx.X)

    # rotation needed to align view to box
    return angle_box - angle_view


def is_quarter_turn(angle, tolerance=ALIGNMENT_TOLERANCE):
    """Return True if ``angle`` (radians) is a whole number of quarter turns."""
    remainder = math.fmod(abs(angle), math.pi / 2)
    return min(remainder, math.pi / 2 - remainder) < tolerance


def crop_bounds_of_footprint(crop_transform, world_corners):
    """Return the ``(min_x, min_y, max_x, max_y)`` of points in a crop's frame."""
    to_crop = crop_transform.Inverse
    local = [to_crop.OfPoint(point) for point in world_corners]
    xs = [point.X for point in local]
    ys = [point.Y for point in local]
    return min(xs), min(ys), max(xs), max(ys)


def remove_crop_shape(view):
    """Remove a custom crop shape so the crop is a plain rectangle again."""
    crsm = view.GetCropRegionShapeManager()
    if crsm is not None and crsm.ShapeSet:
        crsm.RemoveCropRegionShape()


def fit_crop_to_footprint(view, section_box):
    """Set the view's rectangular crop box to the section box footprint.

    The crop keeps its own orientation and Z range. When the crop is not
    turned by a whole number of quarter turns against the section box, the
    crop covers the footprint's bounding rectangle in the crop's frame.
    """
    crop = view.CropBox
    min_x, min_y, max_x, max_y = crop_bounds_of_footprint(
        crop.Transform, get_section_box_footprint(section_box)
    )
    crop.Min = DB.XYZ(min_x, min_y, crop.Min.Z)
    crop.Max = DB.XYZ(max_x, max_y, crop.Max.Z)
    view.CropBox = crop


def align_plain_crop(doc, view, section_box):
    """Fit a plain rectangular crop to the section box and set the view range.

    Invariant:
        The crop ends without a custom crop shape, so the navigator's buttons
        and 3D preview can still resize it.
    """
    remove_crop_shape(view)
    fit_crop_to_footprint(view, section_box)
    apply_plan_viewrange_from_sectionbox(doc, view, section_box)


def align_crop_by_transform(doc, view, section_box):
    """Align a plan view to a 3D section box by rotating its crop element.

    The view is rotated so it no longer faces Project North, then its crop box
    is fitted to the section box footprint as a plain rectangle.

    Returns:
        bool: True if the crop element was found and aligned.
    """
    with revit.Transaction("Align 2D View to 3D Section Box - Plan"):
        crop_el = get_crop_element(doc, view)
        if not crop_el:
            return False

        remove_crop_shape(view)

        world_corners = get_section_box_footprint(section_box)
        sb_centroid = DB.XYZ(
            sum(point.X for point in world_corners) / 4.0,
            sum(point.Y for point in world_corners) / 4.0,
            0,
        )
        axis = DB.Line.CreateBound(
            sb_centroid,
            DB.XYZ(sb_centroid.X, sb_centroid.Y, 1),
        )
        DB.ElementTransformUtils.RotateElement(
            doc,
            crop_el.Id,
            axis,
            compute_rotation_angle(section_box, view),
        )

        align_plain_crop(doc, view, section_box)

    return True


def align_crop_by_shape(doc, view, section_box):
    """Align a plan view to a 3D section box without rotating the view.

    When the section box is turned by a whole number of quarter turns against
    the view, the rectangular crop box is fitted to its footprint. Otherwise
    the crop gets a custom shape following the footprint, which the navigator
    cannot resize until Revit's Reset Crop removes it.

    Returns:
        bool: True if the crop was aligned.
    """
    with revit.Transaction("Align 2D View to 3D Section Box - Shape"):
        if is_quarter_turn(compute_rotation_angle(section_box, view)):
            align_plain_crop(doc, view, section_box)
            return True

        world_corners = get_section_box_footprint(section_box)

        crsm = view.GetCropRegionShapeManager()

        if not crsm or not crsm.CanHaveShape:
            # This view does not support custom crop shapes.
            # Preserve the previous fallback behavior.
            view.CropBox = section_box

            apply_plan_viewrange_from_sectionbox(
                doc,
                view,
                section_box,
            )

            return False

        loop = DB.CurveLoop()

        for i in range(4):
            loop.Append(
                DB.Line.CreateBound(
                    world_corners[i],
                    world_corners[(i + 1) % 4],
                )
            )

        crsm.SetCropShape(loop)

        apply_plan_viewrange_from_sectionbox(
            doc,
            view,
            section_box,
        )

    return True


def get_section_box_footprint(section_box):
    """
    Return the four world-space corners of a section box's XY footprint.

    The corners are returned in perimeter order.
    """
    tf = section_box.Transform
    min_pt = section_box.Min
    max_pt = section_box.Max

    local_corners = [
        DB.XYZ(min_pt.X, min_pt.Y, 0),
        DB.XYZ(max_pt.X, min_pt.Y, 0),
        DB.XYZ(max_pt.X, max_pt.Y, 0),
        DB.XYZ(min_pt.X, max_pt.Y, 0),
    ]

    world_corners = [tf.OfPoint(corner) for corner in local_corners]

    # A plan crop shape should be planar.
    z = world_corners[0].Z

    return [DB.XYZ(point.X, point.Y, z) for point in world_corners]


def apply_plan_viewrange_from_sectionbox(doc, view, section_box):
    if not view.GetViewRange():
        return

    tf = section_box.Transform
    world_min = tf.OfPoint(section_box.Min)
    world_max = tf.OfPoint(section_box.Max)

    aligned = aligned_elevations(world_min.Z, world_max.Z, is_ceiling_plan(view))
    present = plane_elevations(view)
    changes = dict(
        (plane, elevation) for plane, elevation in aligned.items() if plane in present
    )
    view.SetViewRange(build_view_range(view, changes))


def section_box_from_crop(crop_box):
    """Build a section box that reproduces a section/elevation crop.

    SetSectionBox only supports yaw rotation: it expects Transform.BasisZ
    to be world-up (0,0,1), with BasisX/BasisY horizontal. A section or
    elevation view's own CropBox.Transform uses a different convention
    -- BasisY is the vertical "view up" and BasisZ is the horizontal
    view direction -- so copying it straight through gets its vertical
    and horizontal roles swapped by SetSectionBox (the box ends up
    "on its side"). Instead, build a proper yaw-only frame from the
    view's horizontal right vector, and remap Min/Max onto it: the
    view's vertical extent (old local Y) becomes the new local Z, and
    the view's depth extent (old local Z) becomes the new local Y.

    Assumes crop_box.Transform.BasisY is world-up, which holds for any
    normal (non-tilted) Section or Elevation view -- those view types
    are always vertical cutting planes in Revit.
    """
    t = crop_box.Transform
    min_pt = crop_box.Min
    max_pt = crop_box.Max

    up = DB.XYZ.BasisZ
    right = t.BasisX
    forward = up.CrossProduct(right)

    new_transform = DB.Transform.Identity
    new_transform.Origin = t.Origin
    new_transform.BasisX = right
    new_transform.BasisY = forward
    new_transform.BasisZ = up

    new_box = DB.BoundingBoxXYZ()
    new_box.Transform = new_transform
    new_box.Min = DB.XYZ(min_pt.X, -max_pt.Z, min_pt.Y)
    new_box.Max = DB.XYZ(max_pt.X, -min_pt.Z, max_pt.Y)

    return new_box
