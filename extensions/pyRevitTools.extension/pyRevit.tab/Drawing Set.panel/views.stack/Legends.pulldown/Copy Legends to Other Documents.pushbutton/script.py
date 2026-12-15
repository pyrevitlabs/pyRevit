# pylint: disable=E0401,W0613,C0103,C0111
# -*- coding: utf-8 -*-

from collections import defaultdict

import System
from Autodesk.Revit.DB import Transaction, TransactionGroup
from pyrevit import DB, EXEC_PARAMS, forms, revit, script
from pyrevit.compat import get_elementid_value_func
from pyrevit.coreutils import escape_for_output
from pyrevit.framework import to_clr_list


SOURCE_DOC = revit.doc
INVALID_ID = DB.ElementId.InvalidElementId
get_elementid_value = get_elementid_value_func()
COMPARED_OVERRIDE_PROPERTIES = (
    "ProjectionLineColor",
    "CutLineColor",
    "SurfaceForegroundPatternColor",
    "SurfaceBackgroundPatternColor",
    "CutForegroundPatternColor",
    "CutBackgroundPatternColor",
    "ProjectionLineWeight",
    "CutLineWeight",
    "ProjectionLinePatternId",
    "CutLinePatternId",
    "SurfaceForegroundPatternId",
    "SurfaceBackgroundPatternId",
    "CutForegroundPatternId",
    "CutBackgroundPatternId",
    "IsSurfaceForegroundPatternVisible",
    "IsSurfaceBackgroundPatternVisible",
    "IsCutForegroundPatternVisible",
    "IsCutBackgroundPatternVisible",
    "Transparency",
    "Halftone",
    "DetailLevel",
)


def id_value(element_id):
    if element_id is None:
        return -1

    return get_elementid_value(element_id)


def escape_format_braces(text):
    """Escape braces so pyRevit's ProgressBar title formatting keeps them literal."""
    return text.replace("{", "{{").replace("}", "}}")


def point_key(point, precision=7):
    if point is None:
        return None

    return (
        round(point.X, precision),
        round(point.Y, precision),
        round(point.Z, precision),
    )


def bbox_key(element, view):
    try:
        box = element.get_BoundingBox(view)

        if box:
            center = (box.Min + box.Max) * 0.5
            size = box.Max - box.Min
            return point_key(center) + point_key(size)
    except Exception:
        pass

    return None


def curve_key(element):
    try:
        curve = element.GeometryCurve
        p0 = point_key(curve.GetEndPoint(0))
        p1 = point_key(curve.GetEndPoint(1))
        ends = tuple(sorted((p0, p1)))
        return curve.GetType().Name, ends
    except Exception:
        return None


def element_signature(element, view):
    if element is None:
        return None

    category_id = id_value(element.Category.Id) if element.Category else -1
    class_name = element.GetType().FullName
    text_value = None

    try:
        text_value = element.Text
    except Exception:
        pass

    location_key = None

    try:
        location = element.Location

        if isinstance(location, DB.LocationPoint):
            location_key = point_key(location.Point)

        elif isinstance(location, DB.LocationCurve):
            curve = location.Curve
            location_key = (
                curve.GetType().Name,
                tuple(
                    sorted(
                        (
                            point_key(curve.GetEndPoint(0)),
                            point_key(curve.GetEndPoint(1)),
                        )
                    )
                ),
            )
    except Exception:
        pass

    type_name = None
    family_name = None

    try:
        element_type = element.Document.GetElement(element.GetTypeId())

        if element_type:
            type_name = element_type.Name

            try:
                family_name = element_type.FamilyName
            except Exception:
                pass
    except Exception:
        pass

    return (
        class_name,
        category_id,
        text_value,
        family_name,
        type_name,
        curve_key(element),
        location_key,
        bbox_key(element, view),
    )


def match_copied_elements(
    source_doc,
    source_view,
    source_ids,
    destination_doc,
    destination_view,
    destination_ids,
    ordered=False,
):
    """Pair source elements with their copies by geometry and content.

    Elements sharing a signature are paired in the order given only when
    that order is reliable or cannot matter: ``ordered`` is for group
    members, given in ``GetMemberIds`` order, which Revit keeps between
    instances of a group; otherwise the source elements must carry the same
    overrides and hidden state, their members' included for groups, so any
    pairing transfers the same result.
    Elements hidden in the source view are then compared without their
    bounding box, which a hidden element does not have (``pair_hidden_leftovers``).
    Leftovers are then paired only where exactly one source element and one
    copy of the same class and category are left: a copy's bounding box can
    differ from its source's, for example when a nested group holds a
    reference plane that draws nothing in the destination. Everything else
    is returned unmatched instead of being paired by position in the
    ``CopyElements`` result, whose order Revit does not guarantee.

    Returns:
        tuple: ``(pairs, unmatched_source_ids)``.
    """
    source_groups = defaultdict(list)
    destination_groups = defaultdict(list)

    for source_id in source_ids:
        signature = element_signature(source_doc.GetElement(source_id), source_view)
        source_groups[signature].append(source_id)

    for destination_id in destination_ids:
        signature = element_signature(
            destination_doc.GetElement(destination_id),
            destination_view,
        )
        destination_groups[signature].append(destination_id)

    pairs = []
    ambiguous_source_ids = []
    leftover_sources = []
    leftover_destinations = []

    for signature, grouped_source_ids in source_groups.items():
        grouped_destination_ids = destination_groups.pop(signature, [])

        if signature is not None and len(grouped_source_ids) == len(
            grouped_destination_ids
        ):
            if ordered or interchangeable(source_doc, source_view, grouped_source_ids):
                pairs.extend(zip(grouped_source_ids, grouped_destination_ids))
            else:
                ambiguous_source_ids.extend(grouped_source_ids)
        else:
            leftover_sources.extend(
                (signature, source_id) for source_id in grouped_source_ids
            )
            leftover_destinations.extend(
                (signature, destination_id)
                for destination_id in grouped_destination_ids
            )

    for signature, grouped_destination_ids in destination_groups.items():
        leftover_destinations.extend(
            (signature, destination_id) for destination_id in grouped_destination_ids
        )

    hidden_pairs, leftover_sources, leftover_destinations = pair_hidden_leftovers(
        source_doc,
        source_view,
        leftover_sources,
        leftover_destinations,
        ordered,
    )
    pairs.extend(hidden_pairs)
    leftover_source = defaultdict(list)
    leftover_destination = defaultdict(list)

    for signature, source_id in leftover_sources:
        leftover_source[signature_kind(signature)].append(source_id)

    for signature, destination_id in leftover_destinations:
        leftover_destination[signature_kind(signature)].append(destination_id)

    unmatched_source_ids = []

    for kind, kind_source_ids in leftover_source.items():
        kind_destination_ids = leftover_destination.get(kind, [])

        if (
            kind is not None
            and len(kind_source_ids) == 1
            and len(kind_destination_ids) == 1
        ):
            pairs.append((kind_source_ids[0], kind_destination_ids[0]))
        else:
            unmatched_source_ids.extend(kind_source_ids)

    return pairs, sorted(unmatched_source_ids + ambiguous_source_ids, key=id_value)


def pair_hidden_leftovers(
    source_doc,
    source_view,
    leftover_sources,
    leftover_destinations,
    ordered,
):
    """Pair elements hidden in the source view with their copies.

    Important:
        An element hidden in a view has no bounding box there, while its copy
        is not hidden yet and has one, so their signatures never match.
        Hidden elements are compared without the bounding box instead, under
        the same rules: equal counts, and an order that is reliable or
        cannot matter.

    Returns:
        tuple: ``(pairs, leftover_sources, leftover_destinations)``, the
        leftovers still as ``(signature, element id)``.
    """
    hidden_sources = defaultdict(list)
    remaining_sources = []

    for signature, source_id in leftover_sources:
        if signature is not None and source_doc.GetElement(source_id).IsHidden(
            source_view
        ):
            hidden_sources[signature[:-1]].append((signature, source_id))
        else:
            remaining_sources.append((signature, source_id))

    destinations = defaultdict(list)

    for signature, destination_id in leftover_destinations:
        reduced = signature[:-1] if signature is not None else None
        destinations[reduced].append((signature, destination_id))

    pairs = []

    for reduced, items in hidden_sources.items():
        source_ids = [source_id for _, source_id in items]
        candidates = destinations.get(reduced, [])

        if len(candidates) == len(source_ids) and (
            ordered or interchangeable(source_doc, source_view, source_ids)
        ):
            pairs.extend(
                zip(source_ids, [destination_id for _, destination_id in candidates])
            )
            destinations[reduced] = []
        else:
            remaining_sources.extend(items)

    remaining_destinations = [item for items in destinations.values() for item in items]

    return pairs, remaining_sources, remaining_destinations


def interchangeable(source_doc, source_view, source_ids):
    states = set(
        transferred_state(source_view, source_doc.GetElement(source_id))
        for source_id in source_ids
    )

    return len(states) == 1


def transferred_state(view, element):
    """Return what the copy receives from an element: overrides and hidden state.

    Important:
        A group's state includes its members' states, in ``GetMemberIds``
        order, nested groups included: two groups whose members differ are
        not interchangeable even when the groups themselves carry the same
        overrides.
    """
    member_states = ()

    if isinstance(element, DB.Group):
        member_states = tuple(
            transferred_state(view, element.Document.GetElement(member_id))
            for member_id in element.GetMemberIds()
        )

    return (
        override_values(view.GetElementOverrides(element.Id)),
        element.IsHidden(view),
        member_states,
    )


def override_values(overrides):
    values = []

    for property_name in COMPARED_OVERRIDE_PROPERTIES:
        try:
            values.append(comparable_value(getattr(overrides, property_name)))
        except Exception:
            values.append(None)

    return tuple(values)


def carries_transferred_state(view, element):
    """Return whether the copy of an element would receive anything from it.

    Important:
        Only an element with overrides or a hidden state, its own or a group
        member's, needs its copy identified. A copy that cannot be identified
        is reported only then, since an element without either loses nothing.
    """
    if element is None:
        return False

    default_values = override_values(DB.OverrideGraphicSettings())
    pending = [transferred_state(view, element)]

    while pending:
        values, hidden, member_states = pending.pop()

        if hidden or values != default_values:
            return True

        pending.extend(member_states)

    return False


def comparable_value(value):
    if isinstance(value, DB.Color):
        if not value.IsValid:
            return None

        return value.Red, value.Green, value.Blue

    if isinstance(value, DB.ElementId):
        return id_value(value)

    return str(value)


def signature_kind(signature):
    if signature is None:
        return None

    return signature[:2]


def rounded_number(value):
    return round(float(value), 10)


def line_pattern_signature(pattern_element):
    if not pattern_element:
        return None

    pattern = pattern_element.GetLinePattern()
    segments = []

    for segment in pattern.GetSegments():
        segments.append(
            (
                str(segment.Type),
                rounded_number(segment.Length),
            )
        )

    return tuple(segments)


def fill_grid_signature(grid):
    try:
        origin = (
            rounded_number(grid.Origin.U),
            rounded_number(grid.Origin.V),
        )
    except Exception:
        origin = None

    try:
        segments = tuple(rounded_number(value) for value in grid.GetSegments())
    except Exception:
        segments = tuple()

    return (
        rounded_number(grid.Angle),
        rounded_number(grid.Offset),
        rounded_number(grid.Shift),
        origin,
        segments,
    )


def fill_pattern_signature(pattern_element):
    if not pattern_element:
        return None

    pattern = pattern_element.GetFillPattern()

    try:
        grids = sorted(fill_grid_signature(grid) for grid in pattern.GetFillGrids())
    except Exception:
        grids = []

    try:
        orientation = str(pattern.HostOrientation)
    except Exception:
        orientation = None

    return (
        str(pattern.Target),
        orientation,
        bool(pattern.IsSolidFill),
        tuple(grids),
    )


def lowest_id(ids):
    if not ids:
        return None

    return sorted(ids, key=id_value)[0]


def preferred_pattern_id(match_ids, source_name, names_by_id):
    """Pick the destination pattern for a source pattern among equal definitions.

    Several patterns can share one definition (Dash and Aligning Line, for
    example), so a match with the source pattern's name wins; otherwise the
    lowest id is used, keeping the choice deterministic.
    """
    same_name_ids = [
        match_id
        for match_id in match_ids
        if names_by_id.get(id_value(match_id)) == source_name
    ]

    return lowest_id(same_name_ids or match_ids)


def unique_pattern_name(base_name, names, suffix):
    """Return a destination-unique pattern name.

    Important:
        Revit rejects names containing ``{}[]|;<>?`~``, so suffixes use
        parentheses.
    """
    if base_name not in names:
        return base_name

    candidate = "{} ({})".format(
        base_name,
        suffix,
    )
    index = 2

    while candidate in names:
        candidate = "{} ({} {})".format(
            base_name,
            suffix,
            index,
        )
        index += 1

    return candidate


def pattern_elements(doc):
    """Return the document's line and fill patterns by id value.

    Important:
        Compared before and after a legend's transaction, this lists every
        pattern the legend added: the ``(pyRevit Imported)`` copies made for
        overrides and the patterns ``CopyElements`` brought in with types.
    """
    patterns = {}

    for pattern_class in (DB.LinePatternElement, DB.FillPatternElement):
        for element in DB.FilteredElementCollector(doc).OfClass(pattern_class):
            patterns[id_value(element.Id)] = element

    return patterns


def pattern_kind(pattern):
    if isinstance(pattern, DB.FillPatternElement):
        return "Fill pattern"

    return "Line pattern"


def build_pattern_maps(destination_doc):
    line_by_signature = defaultdict(list)
    line_by_name = defaultdict(list)
    fill_by_signature = defaultdict(list)
    fill_by_name = defaultdict(list)
    fill_solid_by_target = defaultdict(list)
    line_names = set()
    fill_names = set()
    names_by_id = {}

    line_patterns = DB.FilteredElementCollector(destination_doc).OfClass(
        DB.LinePatternElement
    )

    for element in line_patterns:
        signature = line_pattern_signature(element)
        line_by_signature[signature].append(element.Id)
        line_by_name[element.Name].append(element.Id)
        line_names.add(element.Name)
        names_by_id[id_value(element.Id)] = element.Name

    fill_patterns = DB.FilteredElementCollector(destination_doc).OfClass(
        DB.FillPatternElement
    )

    for element in fill_patterns:
        signature = fill_pattern_signature(element)
        fill_by_signature[signature].append(element.Id)
        fill_by_name[element.Name].append(element.Id)
        fill_names.add(element.Name)
        names_by_id[id_value(element.Id)] = element.Name

        try:
            pattern = element.GetFillPattern()

            if pattern.IsSolidFill:
                fill_solid_by_target[str(pattern.Target)].append(element.Id)
        except Exception:
            pass

    return {
        "destination_doc": destination_doc,
        "line_by_signature": line_by_signature,
        "line_by_name": line_by_name,
        "fill_by_signature": fill_by_signature,
        "fill_by_name": fill_by_name,
        "fill_solid_by_target": fill_solid_by_target,
        "line_names": line_names,
        "fill_names": fill_names,
        "names_by_id": names_by_id,
        "line_cache": {},
        "fill_cache": {},
        "created_line_patterns": [],
        "created_fill_patterns": [],
    }


def clone_line_pattern(
    source_pattern_element,
    pattern_maps,
):
    source_pattern = source_pattern_element.GetLinePattern()
    new_name = unique_pattern_name(
        source_pattern_element.Name,
        pattern_maps["line_names"],
        "pyRevit Imported",
    )
    cloned_pattern = DB.LinePattern(new_name)
    cloned_pattern.SetSegments(source_pattern.GetSegments())

    try:
        created = DB.LinePatternElement.Create(
            pattern_maps["destination_doc"],
            cloned_pattern,
        )
    except Exception as error:
        raise Exception(
            "could not create line pattern '{}' from source '{}': {}".format(
                new_name, source_pattern_element.Name, error
            )
        )
    signature = line_pattern_signature(created)

    pattern_maps["line_names"].add(created.Name)
    pattern_maps["names_by_id"][id_value(created.Id)] = created.Name
    pattern_maps["line_by_name"][created.Name].append(created.Id)
    pattern_maps["line_by_signature"][signature].append(created.Id)
    pattern_maps["created_line_patterns"].append(created.Name)

    return created.Id


def clone_fill_grid(source_grid):
    cloned_grid = DB.FillGrid()
    cloned_grid.Angle = source_grid.Angle
    cloned_grid.Offset = source_grid.Offset
    cloned_grid.Shift = source_grid.Shift

    try:
        cloned_grid.Origin = DB.UV(
            source_grid.Origin.U,
            source_grid.Origin.V,
        )
    except Exception:
        pass

    cloned_grid.SetSegments(
        to_clr_list(
            System.Double,
            (float(segment) for segment in source_grid.GetSegments()),
        )
    )

    return cloned_grid


def clone_fill_pattern(
    source_pattern_element,
    pattern_maps,
):
    source_pattern = source_pattern_element.GetFillPattern()
    new_name = unique_pattern_name(
        source_pattern_element.Name,
        pattern_maps["fill_names"],
        "pyRevit Imported",
    )
    cloned_pattern = DB.FillPattern(
        new_name,
        source_pattern.Target,
        source_pattern.HostOrientation,
    )
    cloned_pattern.SetFillGrids(
        to_clr_list(
            DB.FillGrid,
            (clone_fill_grid(grid) for grid in source_pattern.GetFillGrids()),
        )
    )

    try:
        created = DB.FillPatternElement.Create(
            pattern_maps["destination_doc"],
            cloned_pattern,
        )
    except Exception as error:
        raise Exception(
            "could not create fill pattern '{}' from source '{}': {}".format(
                new_name, source_pattern_element.Name, error
            )
        )
    signature = fill_pattern_signature(created)

    pattern_maps["fill_names"].add(created.Name)
    pattern_maps["names_by_id"][id_value(created.Id)] = created.Name
    pattern_maps["fill_by_name"][created.Name].append(created.Id)
    pattern_maps["fill_by_signature"][signature].append(created.Id)
    pattern_maps["created_fill_patterns"].append(created.Name)

    return created.Id


def resolve_line_pattern_id(
    source_doc,
    source_id,
    pattern_maps,
):
    value = id_value(source_id)

    if value == id_value(INVALID_ID):
        return INVALID_ID

    if value < 0:
        return source_id

    if value in pattern_maps["line_cache"]:
        return pattern_maps["line_cache"][value]

    source_pattern = source_doc.GetElement(source_id)

    if not source_pattern:
        raise Exception("Source line pattern {} was not found.".format(value))

    exact_matches = pattern_maps["line_by_signature"].get(
        line_pattern_signature(source_pattern),
        [],
    )
    destination_id = preferred_pattern_id(
        exact_matches,
        source_pattern.Name,
        pattern_maps["names_by_id"],
    )

    if destination_id is None:
        destination_id = clone_line_pattern(
            source_pattern,
            pattern_maps,
        )

    pattern_maps["line_cache"][value] = destination_id

    return destination_id


def resolve_fill_pattern_id(
    source_doc,
    source_id,
    pattern_maps,
):
    value = id_value(source_id)

    if value == id_value(INVALID_ID):
        return INVALID_ID

    if value < 0:
        return source_id

    if value in pattern_maps["fill_cache"]:
        return pattern_maps["fill_cache"][value]

    source_pattern_element = source_doc.GetElement(source_id)

    if not source_pattern_element:
        raise Exception("Source fill pattern {} was not found.".format(value))

    source_pattern = source_pattern_element.GetFillPattern()
    signature = fill_pattern_signature(source_pattern_element)
    exact_matches = pattern_maps["fill_by_signature"].get(signature, [])
    destination_id = preferred_pattern_id(
        exact_matches,
        source_pattern_element.Name,
        pattern_maps["names_by_id"],
    )

    if destination_id is None and source_pattern.IsSolidFill:
        solid_matches = pattern_maps["fill_solid_by_target"].get(
            str(source_pattern.Target),
            [],
        )
        destination_id = lowest_id(solid_matches)

    if destination_id is None:
        destination_id = clone_fill_pattern(
            source_pattern_element,
            pattern_maps,
        )

    pattern_maps["fill_cache"][value] = destination_id

    return destination_id


def expand_group_member_pairs(
    source_doc,
    source_view,
    destination_doc,
    destination_view,
    element_pairs,
):
    """Match copied group members at every nesting depth.

    Returns:
        tuple: ``(pairs, unmatched_source_ids)``; ``pairs`` holds the given
        pairs followed by every matched member pair.
    """
    expanded_pairs = list(element_pairs)
    unmatched_source_ids = []
    pending_pairs = list(element_pairs)
    processed_group_pairs = set()
    existing_pair_keys = set(
        (
            id_value(source_id),
            id_value(destination_id),
        )
        for source_id, destination_id in expanded_pairs
    )

    while pending_pairs:
        source_id, destination_id = pending_pairs.pop()

        source_element = source_doc.GetElement(source_id)
        destination_element = destination_doc.GetElement(destination_id)

        if not isinstance(source_element, DB.Group):
            continue

        if not isinstance(destination_element, DB.Group):
            continue

        group_pair_key = (
            id_value(source_id),
            id_value(destination_id),
        )

        if group_pair_key in processed_group_pairs:
            continue

        processed_group_pairs.add(group_pair_key)

        member_pairs, unmatched_member_ids = match_copied_elements(
            source_doc,
            source_view,
            list(source_element.GetMemberIds()),
            destination_doc,
            destination_view,
            list(destination_element.GetMemberIds()),
            ordered=True,
        )
        unmatched_source_ids.extend(unmatched_member_ids)

        for (
            member_source_id,
            member_destination_id,
        ) in member_pairs:
            member_pair_key = (
                id_value(member_source_id),
                id_value(member_destination_id),
            )

            if member_pair_key not in existing_pair_keys:
                existing_pair_keys.add(member_pair_key)
                expanded_pairs.append(
                    (
                        member_source_id,
                        member_destination_id,
                    )
                )

            source_member = source_doc.GetElement(member_source_id)
            destination_member = destination_doc.GetElement(member_destination_id)

            if isinstance(source_member, DB.Group) and isinstance(
                destination_member, DB.Group
            ):
                pending_pairs.append(
                    (
                        member_source_id,
                        member_destination_id,
                    )
                )

    return expanded_pairs, unmatched_source_ids


def reference_plane_third_point(reference_plane):
    bubble_end = reference_plane.BubbleEnd
    free_end = reference_plane.FreeEnd
    line_direction = free_end - bubble_end

    if line_direction.GetLength() <= 1e-9:
        raise Exception("The source reference plane has coincident endpoints.")

    perpendicular = reference_plane.GetPlane().Normal.CrossProduct(line_direction)

    if perpendicular.GetLength() > 1e-9:
        return bubble_end + perpendicular.Normalize()

    fallback_vectors = (
        DB.XYZ.BasisX,
        DB.XYZ.BasisY,
        DB.XYZ.BasisZ,
    )

    for fallback_vector in fallback_vectors:
        perpendicular = fallback_vector.CrossProduct(line_direction)

        if perpendicular.GetLength() > 1e-9:
            return bubble_end + perpendicular.Normalize()

    raise Exception("Unable to determine the reference plane orientation.")


def get_reference_plane_names(destination_doc):
    names = set()

    reference_planes = DB.FilteredElementCollector(destination_doc).OfClass(
        DB.ReferencePlane
    )

    for reference_plane in reference_planes:
        try:
            name = reference_plane.Name

            if name:
                names.add(name)
        except Exception:
            pass

    return names


def unique_reference_plane_name(
    base_name,
    existing_names,
):
    if base_name not in existing_names:
        return base_name

    index = 1
    candidate = "{} (Duplicate {})".format(
        base_name,
        index,
    )

    while candidate in existing_names:
        index += 1
        candidate = "{} (Duplicate {})".format(
            base_name,
            index,
        )

    return candidate


def recreate_reference_plane(
    source_reference_plane,
    destination_doc,
    destination_view,
    existing_names,
):
    """Recreate a reference plane directly in a destination legend.

    Returns:
        tuple: ``(reference_plane, rename_error)``; ``rename_error`` is
        ``None`` unless the plane was created but the source name could not
        be applied.
    """
    bubble_end = source_reference_plane.BubbleEnd
    free_end = source_reference_plane.FreeEnd
    third_point = reference_plane_third_point(source_reference_plane)

    destination_reference_plane = destination_doc.Create.NewReferencePlane2(
        bubble_end,
        free_end,
        third_point,
        destination_view,
    )

    try:
        source_name = source_reference_plane.Name
    except Exception:
        source_name = None

    rename_error = None

    if source_name:
        destination_name = unique_reference_plane_name(
            source_name,
            existing_names,
        )

        try:
            destination_reference_plane.Name = destination_name
            existing_names.add(destination_name)
        except Exception as error:
            rename_error = "Recreated, but could not be named '{}': {}".format(
                destination_name,
                error,
            )

    return destination_reference_plane, rename_error


def recreate_reference_planes(
    source_reference_planes,
    destination_doc,
    destination_view,
):
    reference_plane_pairs = []
    failures = []
    existing_names = get_reference_plane_names(destination_doc)

    for source_reference_plane in source_reference_planes:
        try:
            destination_reference_plane, rename_error = recreate_reference_plane(
                source_reference_plane,
                destination_doc,
                destination_view,
                existing_names,
            )

            if rename_error:
                failures.append(
                    (
                        source_reference_plane.Id,
                        rename_error,
                    )
                )

            reference_plane_pairs.append(
                (
                    source_reference_plane.Id,
                    destination_reference_plane.Id,
                )
            )
        except Exception as error:
            failures.append(
                (
                    source_reference_plane.Id,
                    str(error),
                )
            )

    return reference_plane_pairs, failures


def groups_holding_reference_planes(doc, elements):
    """Return the id values of the groups that hold a reference plane.

    Important:
        ``CopyElements`` puts a reference plane copied with its group into
        the model, where the legend does not show it. A group holding one at
        any depth is therefore copied ungrouped: its members are copied on
        their own and its reference planes recreated in the legend.
    """
    holding = set()

    for element in elements:
        if not isinstance(element, DB.ReferencePlane):
            continue

        group_id = element.GroupId

        while id_value(group_id) != id_value(INVALID_ID):
            holding.add(id_value(group_id))
            group_id = doc.GetElement(group_id).GroupId

    return holding


def measures_reference_plane(element, reference_plane_values):
    """Return whether a dimension measures one of the given reference planes.

    Important:
        Reference planes are recreated rather than copied, and
        ``CopyElements`` drops a dimension copied without what it measures,
        so such a dimension is recreated too (``recreate_plane_dimension``).
    """
    if not isinstance(element, DB.Dimension):
        return False

    try:
        return any(
            id_value(reference.ElementId) in reference_plane_values
            for reference in element.References
        )
    except Exception:
        return False


def destination_dimension_type(source_type, destination_doc, options):
    """Return the destination dimension type to use for a source one.

    Important:
        Copying a type on its own adds a renamed duplicate even when the
        destination has a type of that name. A destination type with the same
        name and style is used first, as ``UseDestinationTypes`` does for the
        copied dimensions; the source type is copied only when there is none.
    """
    name = revit.query.get_name(source_type)

    for dimension_type in DB.FilteredElementCollector(destination_doc).OfClass(
        DB.DimensionType
    ):
        if (
            dimension_type.StyleType == source_type.StyleType
            and revit.query.get_name(dimension_type) == name
        ):
            return dimension_type

    copied_ids = DB.ElementTransformUtils.CopyElements(
        source_type.Document,
        to_clr_list(DB.ElementId, [source_type.Id]),
        destination_doc,
        DB.Transform.Identity,
        options,
    )

    return destination_doc.GetElement(list(copied_ids)[0])


def dimension_parts(dimension):
    if dimension.NumberOfSegments:
        return list(dimension.Segments)

    return [dimension]


def match_property(source, destination, name, problems):
    """Give ``destination`` the source's value of a property if it differs.

    Important:
        A property that cannot be read on either side does not apply to this
        dimension and is skipped. Only a value Revit refuses to set is
        appended to ``problems``.
    """
    try:
        value = getattr(source, name)
        current = getattr(destination, name)
    except Exception:
        return

    if isinstance(value, DB.XYZ):
        if current is not None and value.IsAlmostEqualTo(current):
            return
    elif value == current:
        return

    try:
        setattr(destination, name, value)
    except Exception as error:
        problems.append("{}: {}".format(name, error))


def copy_dimension_part(source_part, destination_part):
    """Give a recreated dimension, or one of its segments, the source's text.

    Important:
        Only the text position is matched. Revit keeps the leader end at a
        fixed offset from the text, so setting one moves the other, and a
        source whose offset differs cannot be matched on both.

    Returns:
        list[str]: properties Revit refused, with its error.
    """
    problems = []

    for name in ("ValueOverride", "Prefix", "Suffix", "Above", "Below", "IsLocked"):
        match_property(source_part, destination_part, name, problems)

    if source_part.IsTextPositionAdjustable():
        match_property(source_part, destination_part, "TextPosition", problems)

    return problems


def text_position_differences(source_dimension, dimension):
    differences = []

    for index, (source_part, destination_part) in enumerate(
        zip(dimension_parts(source_dimension), dimension_parts(dimension))
    ):
        try:
            if not source_part.IsTextPositionAdjustable():
                continue

            source_position = source_part.TextPosition
            destination_position = destination_part.TextPosition
        except Exception:
            continue

        if not source_position.IsAlmostEqualTo(destination_position):
            differences.append(
                "Text {} is at {} in the copy, {} in the source.".format(
                    index + 1,
                    destination_position,
                    source_position,
                )
            )

    return differences


def dimension_values(dimension):
    return [part.Value for part in dimension_parts(dimension)]


def recreate_plane_dimension(
    source_dimension,
    plane_map,
    destination_doc,
    destination_view,
    options,
):
    """Recreate a dimension that measures reference planes on their recreations.

    Important:
        Only a linear dimension whose every reference is a recreated
        reference plane can be recreated; anything else raises before the
        dimension is created. Its type, text, text positions, leader, locks
        and equality are matched, and its measured values and text positions
        are checked against the source's.

    Returns:
        tuple: ``(dimension, problems)``; ``problems`` lists what could not be
        matched.
    """
    if source_dimension.DimensionShape != DB.DimensionShape.Linear:
        raise Exception(
            "Only linear dimensions can be recreated; this one is {}.".format(
                source_dimension.DimensionShape
            )
        )

    references = DB.ReferenceArray()

    for reference in source_dimension.References:
        plane = plane_map.get(id_value(reference.ElementId))

        if plane is None:
            raise Exception(
                "It measures an element that is not a recreated reference plane."
            )

        references.Append(plane.GetReference())

    curve = source_dimension.Curve
    dimension = destination_doc.Create.NewDimension(
        destination_view,
        DB.Line.CreateBound(curve.Origin, curve.Origin + curve.Direction),
        references,
        destination_dimension_type(
            source_dimension.DimensionType,
            destination_doc,
            options,
        ),
    )
    destination_doc.Regenerate()
    problems = []

    for name in ("HasLeader", "AreSegmentsEqual"):
        match_property(source_dimension, dimension, name, problems)

    for source_part, destination_part in zip(
        dimension_parts(source_dimension),
        dimension_parts(dimension),
    ):
        problems.extend(copy_dimension_part(source_part, destination_part))

    destination_doc.Regenerate()
    problems.extend(text_position_differences(source_dimension, dimension))
    source_values = dimension_values(source_dimension)
    destination_values = dimension_values(dimension)

    if len(source_values) != len(destination_values) or any(
        source_value is not None
        and (destination_value is None or abs(source_value - destination_value) > 1e-6)
        for source_value, destination_value in zip(source_values, destination_values)
    ):
        problems.append(
            "Measures {} in the copy, {} in the source.".format(
                destination_values,
                source_values,
            )
        )

    return dimension, problems


def recreate_plane_dimensions(
    source_dimensions,
    reference_plane_pairs,
    destination_doc,
    destination_view,
    options,
):
    """Recreate the dimensions that measure reference planes.

    Important:
        The document is regenerated first: a reference plane created in this
        transaction has no geometric reference to dimension until then.

    Returns:
        tuple: ``(pairs, problems, failures)``. ``pairs`` holds
        ``(source id, recreated id)``; ``problems`` holds
        ``(source id, recreated id, problem)`` for a recreated dimension that
        differs; ``failures`` holds ``(source id, error)`` for one that could
        not be recreated, whose sub-transaction was rolled back.
    """
    plane_map = dict(
        (id_value(source_id), destination_doc.GetElement(destination_id))
        for source_id, destination_id in reference_plane_pairs
    )
    pairs = []
    problems = []
    failures = []

    if source_dimensions:
        destination_doc.Regenerate()

    for source_dimension in source_dimensions:
        sub_transaction = DB.SubTransaction(destination_doc)
        sub_transaction.Start()

        try:
            dimension, dimension_problems = recreate_plane_dimension(
                source_dimension,
                plane_map,
                destination_doc,
                destination_view,
                options,
            )
            sub_transaction.Commit()
        except Exception as error:
            sub_transaction.RollBack()
            failures.append((source_dimension.Id, str(error)))
            continue

        pairs.append((source_dimension.Id, dimension.Id))
        problems.extend(
            (source_dimension.Id, dimension.Id, problem)
            for problem in dimension_problems
        )

    return pairs, problems, failures


def is_legend_component(element):
    category = element.Category if element else None

    return category is not None and id_value(category.Id) == int(
        DB.BuiltInCategory.OST_LegendComponents
    )


def drawn_geometry(element, view):
    """Return ``(solid count, total solid volume, line count)`` drawn in a view."""
    options = DB.Options()
    options.View = view
    geometry = element.get_Geometry(options)
    pending = list(geometry) if geometry else []
    solids = 0
    volume = 0.0
    lines = 0

    while pending:
        item = pending.pop()

        if isinstance(item, DB.GeometryInstance):
            pending.extend(list(item.GetInstanceGeometry()))
        elif isinstance(item, DB.Solid):
            if item.Volume > 0:
                solids += 1
                volume += item.Volume
        elif isinstance(item, DB.Curve):
            lines += 1

    return solids, volume, lines


def describe_geometry(geometry):
    solids, volume, lines = geometry

    if not solids:
        return "0 solid(s), {} line(s)".format(lines)

    return "{} solid(s) of {:.6g} cu ft in total, {} line(s)".format(
        solids,
        volume,
        lines,
    )


def same_geometry(first, second):
    if first[0] != second[0] or first[2] != second[2]:
        return False

    return abs(first[1] - second[1]) <= 1e-6 + 1e-3 * max(abs(first[1]), abs(second[1]))


def verify_legend_component_copy(
    source_element,
    source_view,
    destination_element,
    destination_view,
):
    """Compare a committed legend component copy with its source.

    A different family or type name is not a problem: when the destination
    already has a different family with the source family's name, Revit adds
    the source family under a new name (``Channel Reducer1``).

    Returns:
        list[str]: problems still present after the commit; empty when the
        copy exists, has the source's View (orientation) and draws the same
        geometry as the source.
    """
    if destination_element is None or not destination_element.IsValidObject:
        return [
            "The copied legend component was removed when the legend was committed."
        ]

    problems = verify_legend_component_view(source_element, destination_element)
    source_geometry = drawn_geometry(source_element, source_view)
    destination_geometry = drawn_geometry(destination_element, destination_view)

    if not same_geometry(source_geometry, destination_geometry):
        problems.append(
            "Draws {} in the copy, {} in the source.".format(
                describe_geometry(destination_geometry),
                describe_geometry(source_geometry),
            )
        )

    return problems


def verify_legend_component_view(source_element, destination_element):
    problems = []
    source_parameter = source_element.get_Parameter(
        DB.BuiltInParameter.LEGEND_COMPONENT_VIEW
    )
    destination_parameter = destination_element.get_Parameter(
        DB.BuiltInParameter.LEGEND_COMPONENT_VIEW
    )

    if (
        source_parameter is not None
        and destination_parameter is not None
        and source_parameter.AsInteger() != destination_parameter.AsInteger()
    ):
        problems.append(
            "Legend component View is '{}' in the copy, '{}' in the source.".format(
                destination_parameter.AsValueString(),
                source_parameter.AsValueString(),
            )
        )

    return problems


def match_view_settings(source_view, destination_view):
    """Give the destination legend the source legend's scale and graphics.

    Important:
        Legend components draw their family's geometry for the view's detail
        level: duct and cable tray fittings draw single lines or nothing at
        Coarse. The destination legend is a duplicate of the destination's
        first legend, so without this it keeps that legend's detail level.
        Run it before copying: annotation sizes follow the scale, and the
        geometry matching compares them.

    Returns:
        list[tuple]: ``(setting name, error)`` for settings not applied.
    """
    failures = []

    for setting in ("Scale", "DetailLevel", "DisplayStyle"):
        try:
            value = getattr(source_view, setting)

            if getattr(destination_view, setting) != value:
                setattr(destination_view, setting, value)
        except Exception as error:
            failures.append((setting, str(error)))

    return failures


def collect_legend_elements(doc, view):
    """Return the categorized elements drawn in a legend, hidden ones included.

    Important:
        ``FilteredElementCollector(doc, view.Id)`` keeps only what is visible
        in the view at that moment: elements hidden in view, elements whose
        category is turned off in Visibility/Graphics and temporarily hidden
        elements are dropped, unless Reveal Hidden Elements happens to be on.
        ``OwnedByView`` returns those, but also the internals of other
        elements: a filled region's sketch lines and sketch dimensions,
        constraints and arrays. ``CopyElements`` rejects a sketch's members
        given without their sketch, so an owned element the view-scoped
        collector dropped is added only when the view hides it and it does
        not belong to a sketch.
    """
    elements = {}
    visible = DB.FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType()

    for element in visible:
        if element is not None and element.Category is not None:
            elements.setdefault(id_value(element.Id), element)

    owned = (
        DB.FilteredElementCollector(doc)
        .OwnedByView(view.Id)
        .WhereElementIsNotElementType()
    )
    sketch_members = sketch_member_values(doc, view)

    for element in owned:
        if element is None or element.Category is None:
            continue

        key = id_value(element.Id)

        if (
            key not in elements
            and key not in sketch_members
            and hidden_in_view(view, element)
        ):
            elements[key] = element

    return [elements[key] for key in sorted(elements)]


def sketch_member_values(doc, view):
    members = set()
    sketches = DB.FilteredElementCollector(doc).OwnedByView(view.Id).OfClass(DB.Sketch)

    for sketch in sketches:
        try:
            members.update(id_value(member_id) for member_id in sketch.GetAllElements())
        except Exception:
            pass

    return members


def hidden_in_view(view, element):
    if element.IsHidden(view):
        return True

    category = element.Category

    while category is not None:
        try:
            if view.GetCategoryHidden(category.Id):
                return True
        except Exception:
            pass

        category = category.Parent

    temporary_mode = DB.TemporaryViewMode.TemporaryHideIsolate

    try:
        return view.IsInTemporaryViewMode(
            temporary_mode
        ) and not view.IsElementVisibleInTemporaryViewMode(
            temporary_mode,
            element.Id,
        )
    except Exception:
        return False


def missing_by_category(source_elements, destination_elements):
    """Return the categories that have fewer elements in the copy.

    Reference planes are left out: they are recreated rather than copied and
    each failure is already reported on its own.

    Returns:
        list[tuple]: ``(category name, source count, copy count)``.
    """
    reference_plane_value = int(DB.BuiltInCategory.OST_CLines)
    counts = []

    for elements in (source_elements, destination_elements):
        category_counts = defaultdict(int)

        for element in elements:
            if id_value(element.Category.Id) != reference_plane_value:
                category_counts[element.Category.Name] += 1

        counts.append(category_counts)

    source_counts, destination_counts = counts

    return [
        (name, source_counts[name], destination_counts.get(name, 0))
        for name in sorted(source_counts)
        if destination_counts.get(name, 0) < source_counts[name]
    ]


def categories_used(elements):
    """Return the categories, parents and line styles the elements draw with."""
    categories = {}

    for element in elements:
        found = [element.Category]

        try:
            found.append(element.LineStyle.GraphicsStyleCategory)
        except Exception:
            pass

        for category in found:
            while category is not None:
                categories.setdefault(id_value(category.Id), category)
                category = category.Parent

    return [categories[key] for key in sorted(categories)]


def find_destination_category(destination_doc, source_category):
    """Return the destination category matching a source category.

    Built-in categories and subcategories keep their negative id in every
    document; user subcategories, such as line styles, are matched by name
    under their parent.
    """
    if id_value(source_category.Id) < 0:
        try:
            return DB.Category.GetCategory(destination_doc, source_category.Id)
        except Exception:
            return None

    parent = source_category.Parent

    if parent is None:
        return None

    destination_parent = find_destination_category(destination_doc, parent)

    if destination_parent is None:
        return None

    for subcategory in destination_parent.SubCategories:
        if subcategory.Name == source_category.Name:
            return subcategory

    return None


def sync_category_visibility(
    source_view,
    source_elements,
    destination_doc,
    destination_view,
):
    """Give the destination legend the source legend's category visibility.

    Covers the Visibility/Graphics "Visible" checkbox of every category the
    copied elements use, so elements in a category hidden in the source stay
    hidden, and a category the destination's base legend hides does not hide
    copied elements the source shows.

    Important:
        Run it after the copy and before matching: line styles only exist in
        the destination once copied, and an element whose category is hidden
        has no bounding box, which the geometry matching compares.

    Returns:
        list[tuple]: ``(category name, error)`` for categories not synced.
    """
    failures = []

    for source_category in categories_used(source_elements):
        try:
            hidden = source_view.GetCategoryHidden(source_category.Id)
        except Exception:
            continue

        destination_category = find_destination_category(
            destination_doc,
            source_category,
        )

        if destination_category is None:
            if hidden:
                failures.append(
                    (
                        source_category.Name,
                        "Hidden in the source legend, but the category was "
                        "not found in the destination.",
                    )
                )

            continue

        try:
            if destination_view.GetCategoryHidden(destination_category.Id) == hidden:
                continue

            if not destination_view.CanCategoryBeHidden(destination_category.Id):
                failures.append(
                    (
                        source_category.Name,
                        "Revit does not allow this category's visibility to "
                        "change in the destination legend.",
                    )
                )
                continue

            destination_view.SetCategoryHidden(destination_category.Id, hidden)
        except Exception as error:
            failures.append((source_category.Name, str(error)))

    return failures


def legend_component_sets(source_doc, source_ids):
    """Split legend components, and the dimensions measuring them, into copy sets.

    Important:
        ``CopyElements`` drops a dimension copied without the elements it
        measures. A component that a dimension references is therefore
        copied in one call together with that dimension and everything else
        the dimension references; sets that share an element are merged.
        Every other component is copied on its own.

    Returns:
        list[list[DB.ElementId]]: one list of source ids per ``CopyElements``
        call.
    """
    ids_by_value = dict((id_value(source_id), source_id) for source_id in source_ids)
    component_values = set(
        value
        for value, source_id in ids_by_value.items()
        if is_legend_component(source_doc.GetElement(source_id))
    )
    linked_sets = []

    for value, source_id in ids_by_value.items():
        element = source_doc.GetElement(source_id)

        if not isinstance(element, DB.Dimension):
            continue

        try:
            referenced = set(
                id_value(reference.ElementId) for reference in element.References
            )
        except Exception:
            continue

        if not referenced & component_values:
            continue

        linked = set([value]) | (referenced & set(ids_by_value))

        for existing in [item for item in linked_sets if item & linked]:
            linked |= existing
            linked_sets.remove(existing)

        linked_sets.append(linked)

    linked_values = set()

    for linked in linked_sets:
        linked_values |= linked

    copy_sets = linked_sets + [
        set([value]) for value in component_values if value not in linked_values
    ]

    return [
        [ids_by_value[value] for value in sorted(copy_set)]
        for copy_set in sorted(copy_sets, key=min)
    ]


def copy_legend_component_sets(
    source_doc,
    source_view,
    copy_sets,
    destination_view,
    options,
):
    """Copy each set from ``legend_component_sets`` and pair it with its copy.

    Important:
        A legend component's bounding box depends on what its family draws at
        the view's detail level, so it cannot identify the copy: a copy that
        draws differently must still be paired, because the post-commit check
        reports exactly that. A component copied on its own is paired with
        the one component its call returns. A set with dimensions is paired
        by ``match_copied_elements`` within its own call, whose leftover rule
        still pairs a set's only component with the only copied component.
        A set that Revit refuses to copy is reported, and the rest of the
        legend is still copied.

    Returns:
        tuple: ``(pairs, unmatched_source_ids, copied_ids, copy_failures)``;
        ``copy_failures`` holds ``(source_ids, error)`` for sets not copied.
    """
    destination_doc = destination_view.Document
    pairs = []
    unmatched_source_ids = []
    copied_ids = []
    copy_failures = []

    for copy_set in copy_sets:
        try:
            copied = list(
                DB.ElementTransformUtils.CopyElements(
                    source_view,
                    to_clr_list(DB.ElementId, copy_set),
                    destination_view,
                    None,
                    options,
                )
            )
        except Exception as error:
            copy_failures.append((copy_set, str(error)))
            continue

        copied_ids.extend(copied)

        if len(copy_set) > 1:
            set_pairs, set_unmatched_ids = match_copied_elements(
                source_doc,
                source_view,
                copy_set,
                destination_doc,
                destination_view,
                copied,
            )
            pairs.extend(set_pairs)
            unmatched_source_ids.extend(set_unmatched_ids)
            continue

        copied_components = [
            copied_id
            for copied_id in copied
            if is_legend_component(destination_doc.GetElement(copied_id))
        ]

        if len(copied_components) == 1:
            pairs.append((copy_set[0], copied_components[0]))
        else:
            unmatched_source_ids.append(copy_set[0])

    return pairs, unmatched_source_ids, copied_ids, copy_failures


def valid_color(color):
    try:
        return color is not None and color.IsValid
    except Exception:
        return False


def record_override_failure(
    failures,
    property_name,
    error,
):
    failures.append("{}: {}".format(property_name, error))


def copy_color_property(
    source_ogs,
    destination_ogs,
    property_name,
    applied,
    failures,
):
    try:
        color = getattr(
            source_ogs,
            property_name,
        )

        if valid_color(color):
            setter = getattr(
                destination_ogs,
                "Set" + property_name,
            )
            setter(
                DB.Color(
                    color.Red,
                    color.Green,
                    color.Blue,
                )
            )
            applied.append(property_name)
    except Exception as error:
        record_override_failure(
            failures,
            property_name,
            error,
        )


def copy_integer_property(
    source_ogs,
    destination_ogs,
    property_name,
    unset_value,
    applied,
    failures,
):
    try:
        value = getattr(
            source_ogs,
            property_name,
        )

        if value != unset_value:
            setter = getattr(
                destination_ogs,
                "Set" + property_name,
            )
            setter(value)
            applied.append(property_name)
    except Exception as error:
        record_override_failure(
            failures,
            property_name,
            error,
        )


def copy_boolean_property(
    source_ogs,
    destination_ogs,
    default_ogs,
    getter_name,
    setter_name,
    applied,
    failures,
):
    try:
        value = getattr(source_ogs, getter_name)

        if value == getattr(default_ogs, getter_name):
            return

        setter = getattr(
            destination_ogs,
            setter_name,
        )
        setter(value)
        applied.append(getter_name)
    except AttributeError:
        pass
    except Exception as error:
        record_override_failure(
            failures,
            getter_name,
            error,
        )


def copy_line_pattern_property(
    source_doc,
    source_ogs,
    destination_ogs,
    property_name,
    pattern_maps,
    applied,
    failures,
):
    try:
        source_pattern_id = getattr(
            source_ogs,
            property_name,
        )

        if id_value(source_pattern_id) != id_value(INVALID_ID):
            destination_pattern_id = resolve_line_pattern_id(
                source_doc,
                source_pattern_id,
                pattern_maps,
            )
            setter = getattr(
                destination_ogs,
                "Set" + property_name,
            )
            setter(destination_pattern_id)
            applied.append(property_name)
    except Exception as error:
        record_override_failure(
            failures,
            property_name,
            error,
        )


def copy_fill_pattern_property(
    source_doc,
    source_ogs,
    destination_ogs,
    property_name,
    pattern_maps,
    applied,
    failures,
):
    try:
        source_pattern_id = getattr(
            source_ogs,
            property_name,
        )

        if id_value(source_pattern_id) != id_value(INVALID_ID):
            destination_pattern_id = resolve_fill_pattern_id(
                source_doc,
                source_pattern_id,
                pattern_maps,
            )
            setter = getattr(
                destination_ogs,
                "Set" + property_name,
            )
            setter(destination_pattern_id)
            applied.append(property_name)
    except Exception as error:
        record_override_failure(
            failures,
            property_name,
            error,
        )


def created_pattern_count(pattern_maps):
    return len(pattern_maps["created_line_patterns"]) + len(
        pattern_maps["created_fill_patterns"]
    )


def stage_element_overrides(
    source_doc,
    source_ogs,
    destination_ogs,
    pattern_maps,
    prepared,
    failures,
):
    default_ogs = DB.OverrideGraphicSettings()

    for property_name in (
        "ProjectionLineColor",
        "CutLineColor",
        "SurfaceForegroundPatternColor",
        "SurfaceBackgroundPatternColor",
        "CutForegroundPatternColor",
        "CutBackgroundPatternColor",
    ):
        copy_color_property(
            source_ogs,
            destination_ogs,
            property_name,
            prepared,
            failures,
        )

    for property_name in (
        "ProjectionLineWeight",
        "CutLineWeight",
    ):
        copy_integer_property(
            source_ogs,
            destination_ogs,
            property_name,
            -1,
            prepared,
            failures,
        )

    for property_name in (
        "ProjectionLinePatternId",
        "CutLinePatternId",
    ):
        copy_line_pattern_property(
            source_doc,
            source_ogs,
            destination_ogs,
            property_name,
            pattern_maps,
            prepared,
            failures,
        )

    for property_name in (
        "SurfaceForegroundPatternId",
        "SurfaceBackgroundPatternId",
        "CutForegroundPatternId",
        "CutBackgroundPatternId",
    ):
        copy_fill_pattern_property(
            source_doc,
            source_ogs,
            destination_ogs,
            property_name,
            pattern_maps,
            prepared,
            failures,
        )

    for getter_name, setter_name in (
        (
            "IsSurfaceForegroundPatternVisible",
            "SetSurfaceForegroundPatternVisible",
        ),
        (
            "IsSurfaceBackgroundPatternVisible",
            "SetSurfaceBackgroundPatternVisible",
        ),
        (
            "IsCutForegroundPatternVisible",
            "SetCutForegroundPatternVisible",
        ),
        (
            "IsCutBackgroundPatternVisible",
            "SetCutBackgroundPatternVisible",
        ),
    ):
        copy_boolean_property(
            source_ogs,
            destination_ogs,
            default_ogs,
            getter_name,
            setter_name,
            prepared,
            failures,
        )

    try:
        if source_ogs.Transparency != default_ogs.Transparency:
            destination_ogs.SetSurfaceTransparency(source_ogs.Transparency)
            prepared.append("Transparency")
    except Exception as error:
        record_override_failure(
            failures,
            "Transparency",
            error,
        )

    copy_boolean_property(
        source_ogs,
        destination_ogs,
        default_ogs,
        "Halftone",
        "SetHalftone",
        prepared,
        failures,
    )

    try:
        if source_ogs.DetailLevel != DB.ViewDetailLevel.Undefined:
            destination_ogs.SetDetailLevel(source_ogs.DetailLevel)
            prepared.append("DetailLevel")
    except Exception as error:
        record_override_failure(
            failures,
            "DetailLevel",
            error,
        )


def apply_destination_overrides(
    source_doc,
    source_view,
    source_id,
    destination_view,
    destination_id,
    pattern_maps,
):
    """Transfer supported element overrides and hidden state.

    Only properties that differ from Revit's defaults are written. They are
    reported as applied only after the destination view accepts the completed
    OverrideGraphicSettings object. Hidden state is transferred even when that
    write fails.

    Important:
        Patterns created for an override are made in a sub-transaction that
        is rolled back when the override is not written, so the destination
        keeps no unused pattern; ``pattern_maps`` is then rebuilt, because it
        may hold the ids of the rolled-back patterns.
    """
    destination_doc = destination_view.Document
    source_ogs = source_view.GetElementOverrides(source_id)
    destination_ogs = destination_view.GetElementOverrides(destination_id)
    pattern_count_before = created_pattern_count(pattern_maps)
    prepared = []
    failures = []
    applied = []
    sub_transaction = DB.SubTransaction(destination_doc)
    sub_transaction.Start()

    try:
        stage_element_overrides(
            source_doc,
            source_ogs,
            destination_ogs,
            pattern_maps,
            prepared,
            failures,
        )

        if prepared:
            try:
                destination_view.SetElementOverrides(
                    destination_id,
                    destination_ogs,
                )
                applied.extend(prepared)
            except Exception as error:
                record_override_failure(
                    failures,
                    "SetElementOverrides",
                    error,
                )
    finally:
        if applied:
            sub_transaction.Commit()
        else:
            sub_transaction.RollBack()

            if created_pattern_count(pattern_maps) != pattern_count_before:
                pattern_maps.clear()
                pattern_maps.update(build_pattern_maps(destination_doc))

    try:
        source_element = source_doc.GetElement(source_id)

        if source_element and source_element.IsHidden(source_view):
            destination_view.HideElements(to_clr_list(DB.ElementId, [destination_id]))
            applied.append("ElementVisibility")
    except AttributeError:
        pass
    except Exception as error:
        record_override_failure(
            failures,
            "ElementVisibility",
            error,
        )

    return applied, failures


class CopyUseDestination(DB.IDuplicateTypeNamesHandler):
    __namespace__ = EXEC_PARAMS.exec_id

    def OnDuplicateTypeNamesFound(self, args):
        return DB.DuplicateTypeAction.UseDestinationTypes


class DismissWarnings(DB.IFailuresPreprocessor):
    """Collect and dismiss warnings raised when a legend copy is committed.

    Note:
        A warning dialog shown during the commit can roll the legend back
        when it is cancelled. Losses that matter are reported by the
        post-commit checks instead, so warnings are only logged. Errors are
        left to Revit's default handling.
    """

    __namespace__ = EXEC_PARAMS.exec_id

    def __init__(self):
        self.messages = []

    def PreprocessFailures(self, failures_accessor):
        for failure in failures_accessor.GetFailureMessages():
            if failure.GetSeverity() == DB.FailureSeverity.Warning:
                self.messages.append(failure.GetDescriptionText())
                failures_accessor.DeleteWarning(failure)

        return DB.FailureProcessingResult.Continue


def can_duplicate_legend(view):
    try:
        return view.CanViewBeDuplicated(DB.ViewDuplicateOption.Duplicate)
    except Exception:
        return False


def source_element_label(element):
    if not element:
        return "Unknown"

    try:
        return element.GetType().Name
    except Exception:
        return "Unknown"


def add_result_row(
    rows,
    doc_title,
    legend_name,
    result,
    element_count,
    override_result,
    message,
):
    rows.append(
        [
            doc_title,
            legend_name,
            result,
            str(element_count),
            override_result,
            message,
        ]
    )


def escape_table_cells(rows):
    """Return the rows with every cell made literal for ``print_table``.

    Important:
        ``print_table`` renders cells as Markdown and splits rows on pipes,
        so a pipe in an error message would split its cell, and a title such
        as ``A &copy; B`` would render as an entity.
    """
    return [[escape_for_output(str(cell)) for cell in row] for row in rows]


def main():
    logger = script.get_logger()
    output = script.get_output()

    open_docs = forms.select_open_docs(title="Select Destination Documents")

    if not open_docs:
        script.exit()

    legends = forms.select_views(
        title="Select Legend Views",
        filterfunc=lambda view: view.ViewType == DB.ViewType.Legend,
        use_selection=True,
    )

    if not legends:
        forms.alert("No legend views were selected.")
        script.exit()

    output.close_others()
    output.set_title("Copy Legends to Other Documents")
    output.print_md("# Copy Legends to Other Documents")

    total_operations = len(legends) * len(open_docs)

    output.print_md(
        "**Selected legends:** {}  \n"
        "**Destination documents:** {}  \n"
        "**Total operations:** {}".format(
            len(legends),
            len(open_docs),
            total_operations,
        )
    )

    result_rows = []
    override_failure_rows = []
    pattern_rows = []

    current_operation = 0
    succeeded_count = 0
    warning_count = 0
    failed_count = 0
    skipped_count = 0
    cancelled = False

    with forms.ProgressBar(
        title="Copying legends {value} of {max_value}",
        cancellable=True,
        step=1,
    ) as progress:
        for dest_doc in open_docs:
            if cancelled:
                break

            all_graphviews = revit.query.get_all_views(doc=dest_doc)
            all_legend_names = [
                revit.query.get_name(view)
                for view in all_graphviews
                if view.ViewType == DB.ViewType.Legend
            ]
            base_legend = revit.query.find_first_legend(doc=dest_doc)

            if not base_legend or not can_duplicate_legend(base_legend):
                if base_legend:
                    reason = (
                        "No legend capable of duplication "
                        "exists in the destination document."
                    )
                else:
                    reason = "No base legend exists in the destination document."

                logger.warning(
                    "Skipping destination document '%s': %s",
                    dest_doc.Title,
                    reason,
                )

                for src_legend in legends:
                    if progress.cancelled:
                        cancelled = True
                        break

                    legend_name = revit.query.get_name(src_legend)

                    add_result_row(
                        result_rows,
                        dest_doc.Title,
                        legend_name,
                        "Skipped",
                        0,
                        "Not attempted",
                        reason,
                    )

                    skipped_count += 1
                    current_operation += 1

                    progress.update_progress(
                        current_operation,
                        total_operations,
                    )

                continue

            transaction_group = TransactionGroup(
                dest_doc,
                "Copy Legends to document",
            )
            transaction_group.Start()
            destination_had_commit = False

            try:
                for src_legend in legends:
                    if progress.cancelled:
                        cancelled = True
                        break

                    legend_name = revit.query.get_name(src_legend)
                    operation_number = current_operation + 1

                    progress.title = "{} of {} | {} | {}".format(
                        operation_number,
                        total_operations,
                        escape_format_braces(dest_doc.Title),
                        escape_format_braces(legend_name),
                    )
                    progress.update_progress(
                        operation_number,
                        total_operations,
                    )

                    logger.info(
                        "Copying legend '%s' to document '%s'.",
                        legend_name,
                        dest_doc.Title,
                    )

                    view_elements = collect_legend_elements(
                        SOURCE_DOC,
                        src_legend,
                    )

                    candidate_ids = set(
                        id_value(element.Id) for element in view_elements
                    )

                    ungrouped_group_values = groups_holding_reference_planes(
                        SOURCE_DOC,
                        view_elements,
                    )
                    reference_plane_values = set(
                        id_value(element.Id)
                        for element in view_elements
                        if isinstance(element, DB.ReferencePlane)
                    )
                    source_ids = []
                    source_reference_planes = []
                    ungrouped_groups = []
                    plane_dimensions = []
                    grouped_member_count = 0

                    for element in view_elements:
                        if id_value(element.Id) in ungrouped_group_values:
                            ungrouped_groups.append(element)
                            continue

                        group_id = element.GroupId

                        is_group_member = (
                            id_value(group_id) != id_value(INVALID_ID)
                            and id_value(group_id) in candidate_ids
                            and id_value(group_id) not in ungrouped_group_values
                        )

                        if is_group_member:
                            grouped_member_count += 1
                            continue

                        if isinstance(element, DB.ReferencePlane):
                            source_reference_planes.append(element)
                            continue

                        if measures_reference_plane(element, reference_plane_values):
                            plane_dimensions.append(element)
                            continue

                        source_ids.append(element.Id)

                    if grouped_member_count:
                        logger.info(
                            "Legend '%s': %s group member(s) "
                            "will be copied through their "
                            "parent group.",
                            legend_name,
                            grouped_member_count,
                        )

                    if not source_ids and not source_reference_planes:
                        reason = (
                            "The source legend contains no supported elements to copy."
                        )

                        logger.warning(
                            "Skipping legend '%s' for '%s': %s",
                            legend_name,
                            dest_doc.Title,
                            reason,
                        )

                        add_result_row(
                            result_rows,
                            dest_doc.Title,
                            legend_name,
                            "Skipped",
                            0,
                            "Not attempted",
                            reason,
                        )

                        skipped_count += 1
                        current_operation += 1

                        progress.update_progress(
                            current_operation,
                            total_operations,
                        )

                        continue

                    patterns_before = pattern_elements(dest_doc)
                    transaction = Transaction(
                        dest_doc,
                        "Copy legend and graphic overrides",
                    )
                    transaction.Start()

                    copied_ids = []
                    reference_plane_pairs = []
                    transferred_count = 0
                    failed_override_count = 0

                    try:
                        warning_handler = DismissWarnings()
                        failure_options = transaction.GetFailureHandlingOptions()
                        failure_options.SetFailuresPreprocessor(warning_handler)
                        transaction.SetFailureHandlingOptions(failure_options)
                        destination_view_id = base_legend.Duplicate(
                            DB.ViewDuplicateOption.Duplicate
                        )
                        dest_view = dest_doc.GetElement(destination_view_id)
                        view_setting_failures = match_view_settings(
                            src_legend,
                            dest_view,
                        )

                        options = DB.CopyPasteOptions()
                        options.SetDuplicateTypeNamesHandler(CopyUseDestination())

                        component_sets = legend_component_sets(
                            SOURCE_DOC,
                            source_ids,
                        )
                        component_set_values = set(
                            id_value(source_id)
                            for copy_set in component_sets
                            for source_id in copy_set
                        )
                        (
                            direct_pairs,
                            unmatched_source_ids,
                            copied_ids,
                            component_copy_failures,
                        ) = copy_legend_component_sets(
                            SOURCE_DOC,
                            src_legend,
                            component_sets,
                            dest_view,
                            options,
                        )

                        batch_source_ids = [
                            source_id
                            for source_id in source_ids
                            if id_value(source_id) not in component_set_values
                        ]
                        batch_copied_ids = []

                        if batch_source_ids:
                            batch_copied_ids = list(
                                DB.ElementTransformUtils.CopyElements(
                                    src_legend,
                                    to_clr_list(DB.ElementId, batch_source_ids),
                                    dest_view,
                                    None,
                                    options,
                                )
                            )
                            copied_ids.extend(batch_copied_ids)

                        category_failures = sync_category_visibility(
                            src_legend,
                            view_elements,
                            dest_doc,
                            dest_view,
                        )

                        pattern_maps = build_pattern_maps(dest_doc)
                        element_pairs = list(direct_pairs)

                        if batch_source_ids:
                            batch_pairs, unmatched_batch_ids = match_copied_elements(
                                SOURCE_DOC,
                                src_legend,
                                batch_source_ids,
                                dest_doc,
                                dest_view,
                                batch_copied_ids,
                            )
                            element_pairs.extend(batch_pairs)
                            unmatched_source_ids.extend(unmatched_batch_ids)

                        if element_pairs:
                            (
                                element_pairs,
                                unmatched_member_ids,
                            ) = expand_group_member_pairs(
                                SOURCE_DOC,
                                src_legend,
                                dest_doc,
                                dest_view,
                                element_pairs,
                            )
                            unmatched_source_ids.extend(unmatched_member_ids)

                        legend_component_pairs = [
                            (source_id, destination_id)
                            for source_id, destination_id in element_pairs
                            if is_legend_component(SOURCE_DOC.GetElement(source_id))
                        ]

                        (
                            reference_plane_pairs,
                            reference_plane_failures,
                        ) = recreate_reference_planes(
                            source_reference_planes,
                            dest_doc,
                            dest_view,
                        )

                        if not copied_ids and not reference_plane_pairs:
                            raise Exception(
                                "Nothing was copied or recreated in the "
                                "destination legend.{}".format(
                                    " Reference plane errors: {}".format(
                                        "; ".join(
                                            error
                                            for _, error in reference_plane_failures
                                        )
                                    )
                                    if reference_plane_failures
                                    else ""
                                )
                            )

                        element_pairs.extend(reference_plane_pairs)
                        (
                            dimension_pairs,
                            dimension_problems,
                            dimension_failures,
                        ) = recreate_plane_dimensions(
                            plane_dimensions,
                            reference_plane_pairs,
                            dest_doc,
                            dest_view,
                            options,
                        )
                        element_pairs.extend(dimension_pairs)

                        for (
                            source_reference_plane_id,
                            reference_plane_error,
                        ) in reference_plane_failures:
                            failed_override_count += 1

                            override_failure_rows.append(
                                [
                                    dest_doc.Title,
                                    legend_name,
                                    str(id_value(source_reference_plane_id)),
                                    "",
                                    "ReferencePlane",
                                    (
                                        "Reference plane: {}".format(
                                            reference_plane_error
                                        )
                                    ),
                                ]
                            )

                            logger.warning(
                                "Reference plane %s in legend '%s' for '%s': %s",
                                id_value(source_reference_plane_id),
                                legend_name,
                                dest_doc.Title,
                                reference_plane_error,
                            )

                        for copy_set, copy_error in component_copy_failures:
                            failed_override_count += 1
                            override_failure_rows.append(
                                [
                                    dest_doc.Title,
                                    legend_name,
                                    ", ".join(
                                        str(id_value(source_id))
                                        for source_id in copy_set
                                    ),
                                    "",
                                    "Legend Component",
                                    "Not copied: {}".format(copy_error),
                                ]
                            )

                        if ungrouped_groups:
                            failed_override_count += 1
                            override_failure_rows.append(
                                [
                                    dest_doc.Title,
                                    legend_name,
                                    ", ".join(
                                        str(id_value(group.Id))
                                        for group in ungrouped_groups
                                    ),
                                    "",
                                    "Detail Groups",
                                    "Copied ungrouped: {} group(s) hold reference "
                                    "planes, which Revit would copy into the model "
                                    "instead of the legend. Their members were "
                                    "copied on their own and their reference "
                                    "planes recreated in the legend; overrides "
                                    "set on the groups themselves were not "
                                    "transferred.".format(len(ungrouped_groups)),
                                ]
                            )

                        for source_dimension_id, dimension_error in dimension_failures:
                            failed_override_count += 1
                            override_failure_rows.append(
                                [
                                    dest_doc.Title,
                                    legend_name,
                                    str(id_value(source_dimension_id)),
                                    "",
                                    "Dimension",
                                    "Not recreated on the recreated reference "
                                    "planes: {}".format(dimension_error),
                                ]
                            )

                        if dimension_problems:
                            failed_override_count += len(
                                set(
                                    id_value(source_dimension_id)
                                    for source_dimension_id, _, _ in dimension_problems
                                )
                            )

                        for (
                            source_dimension_id,
                            dimension_id,
                            dimension_problem,
                        ) in dimension_problems:
                            override_failure_rows.append(
                                [
                                    dest_doc.Title,
                                    legend_name,
                                    str(id_value(source_dimension_id)),
                                    str(id_value(dimension_id)),
                                    "Dimension",
                                    "Recreated on the recreated reference planes, "
                                    "but not matched: {}".format(dimension_problem),
                                ]
                            )

                        for unmatched_source_id in unmatched_source_ids:
                            if not carries_transferred_state(
                                src_legend,
                                SOURCE_DOC.GetElement(unmatched_source_id),
                            ):
                                continue

                            failed_override_count += 1
                            override_failure_rows.append(
                                [
                                    dest_doc.Title,
                                    legend_name,
                                    str(id_value(unmatched_source_id)),
                                    "",
                                    source_element_label(
                                        SOURCE_DOC.GetElement(unmatched_source_id)
                                    ),
                                    "Its copy could not be identified with "
                                    "certainty, so its overrides and hidden "
                                    "state were not transferred.",
                                ]
                            )

                        for setting_name, setting_error in view_setting_failures:
                            failed_override_count += 1
                            override_failure_rows.append(
                                [
                                    dest_doc.Title,
                                    legend_name,
                                    "",
                                    "",
                                    "Legend View",
                                    "{} could not be matched to the source legend: {}".format(
                                        setting_name,
                                        setting_error,
                                    ),
                                ]
                            )

                        for category_name, category_error in category_failures:
                            failed_override_count += 1
                            override_failure_rows.append(
                                [
                                    dest_doc.Title,
                                    legend_name,
                                    "",
                                    "",
                                    category_name,
                                    "Category visibility: {}".format(category_error),
                                ]
                            )

                            logger.warning(
                                "Category '%s' visibility in legend '%s' for '%s': %s",
                                category_name,
                                legend_name,
                                dest_doc.Title,
                                category_error,
                            )

                        for (
                            source_id,
                            destination_id,
                        ) in element_pairs:
                            try:
                                (
                                    applied_properties,
                                    property_failures,
                                ) = apply_destination_overrides(
                                    SOURCE_DOC,
                                    src_legend,
                                    source_id,
                                    dest_view,
                                    destination_id,
                                    pattern_maps,
                                )

                                if applied_properties:
                                    transferred_count += 1

                                if property_failures:
                                    failed_override_count += 1
                                    source_element = SOURCE_DOC.GetElement(source_id)

                                    for property_failure in property_failures:
                                        override_failure_rows.append(
                                            [
                                                dest_doc.Title,
                                                legend_name,
                                                str(id_value(source_id)),
                                                str(id_value(destination_id)),
                                                source_element_label(source_element),
                                                property_failure,
                                            ]
                                        )

                                        logger.warning(
                                            "Graphic override property "
                                            "failed for legend '%s', "
                                            "source element %s, "
                                            "destination element %s "
                                            "in '%s': %s",
                                            legend_name,
                                            id_value(source_id),
                                            id_value(destination_id),
                                            dest_doc.Title,
                                            property_failure,
                                        )

                            except Exception as override_error:
                                failed_override_count += 1
                                source_element = SOURCE_DOC.GetElement(source_id)

                                override_failure_rows.append(
                                    [
                                        dest_doc.Title,
                                        legend_name,
                                        str(id_value(source_id)),
                                        str(id_value(destination_id)),
                                        source_element_label(source_element),
                                        str(override_error),
                                    ]
                                )

                                logger.warning(
                                    "Graphic override failed for "
                                    "legend '%s', source element %s, "
                                    "destination element %s "
                                    "in '%s': %s",
                                    legend_name,
                                    id_value(source_id),
                                    id_value(destination_id),
                                    dest_doc.Title,
                                    override_error,
                                )

                        new_name = legend_name
                        counter = 0

                        while new_name in all_legend_names:
                            counter += 1
                            new_name = legend_name + " (Duplicate {})".format(counter)

                        revit.update.set_name(
                            dest_view,
                            new_name,
                        )

                        commit_status = transaction.Commit()

                        if commit_status != DB.TransactionStatus.Committed:
                            raise Exception(
                                "The legend was not committed (status: {}); "
                                "Revit rolled back the copy.".format(commit_status)
                            )

                        all_legend_names.append(new_name)
                        destination_had_commit = True

                        for key, pattern in sorted(pattern_elements(dest_doc).items()):
                            if key not in patterns_before:
                                pattern_rows.append(
                                    [
                                        dest_doc.Title,
                                        legend_name,
                                        pattern_kind(pattern),
                                        pattern.Name,
                                    ]
                                )

                        for warning_message in warning_handler.messages:
                            logger.info(
                                "Revit warning dismissed for legend '%s' in '%s': %s",
                                legend_name,
                                dest_doc.Title,
                                warning_message,
                            )

                        for source_id, destination_id in legend_component_pairs:
                            source_element = SOURCE_DOC.GetElement(source_id)
                            destination_element = dest_doc.GetElement(destination_id)

                            try:
                                problems = verify_legend_component_copy(
                                    source_element,
                                    src_legend,
                                    destination_element,
                                    dest_view,
                                )
                            except Exception as error:
                                problems = [
                                    "Could not check the copy: {}".format(error)
                                ]

                            if problems:
                                failed_override_count += 1
                                override_failure_rows.append(
                                    [
                                        dest_doc.Title,
                                        legend_name,
                                        str(id_value(source_id)),
                                        str(id_value(destination_id)),
                                        "Legend Component",
                                        " ".join(problems),
                                    ]
                                )

                                logger.warning(
                                    "Legend component %s in legend '%s' for '%s': %s",
                                    id_value(source_id),
                                    legend_name,
                                    dest_doc.Title,
                                    " ".join(problems),
                                )

                        try:
                            reported_values = set(
                                id_value(element.Id) for element in ungrouped_groups
                            ) | set(
                                id_value(source_dimension_id)
                                for source_dimension_id, _ in dimension_failures
                            )
                            missing_categories = missing_by_category(
                                [
                                    element
                                    for element in view_elements
                                    if id_value(element.Id) not in reported_values
                                ],
                                collect_legend_elements(dest_doc, dest_view),
                            )
                        except Exception as error:
                            missing_categories = []
                            failed_override_count += 1
                            override_failure_rows.append(
                                [
                                    dest_doc.Title,
                                    legend_name,
                                    "",
                                    "",
                                    "",
                                    "Could not count the copied elements: {}".format(
                                        error
                                    ),
                                ]
                            )

                        for (
                            category_name,
                            source_count,
                            copy_count,
                        ) in missing_categories:
                            failed_override_count += 1
                            override_failure_rows.append(
                                [
                                    dest_doc.Title,
                                    legend_name,
                                    "",
                                    "",
                                    category_name,
                                    "Missing after copy: the source legend has {}, "
                                    "the copy has {}.".format(source_count, copy_count),
                                ]
                            )

                            logger.warning(
                                "Legend '%s' for '%s': %s %s in the source, %s in the copy.",
                                legend_name,
                                dest_doc.Title,
                                source_count,
                                category_name,
                                copy_count,
                            )

                        if failed_override_count:
                            warning_count += 1
                            result_label = "Copied with warnings"
                            message = (
                                "Created as '{}'. Some elements, "
                                "reference planes, or overrides "
                                "could not be transferred.".format(new_name)
                            )

                            logger.warning(
                                "Legend '%s' copied to '%s' with %s failure(s).",
                                legend_name,
                                dest_doc.Title,
                                failed_override_count,
                            )
                        else:
                            succeeded_count += 1
                            result_label = "Copied"
                            message = "Created as '{}'.".format(new_name)

                            logger.info(
                                "Legend '%s' copied successfully to '%s' as '%s'.",
                                legend_name,
                                dest_doc.Title,
                                new_name,
                            )

                        add_result_row(
                            result_rows,
                            dest_doc.Title,
                            legend_name,
                            result_label,
                            (
                                len(copied_ids)
                                + len(reference_plane_pairs)
                                + len(dimension_pairs)
                            ),
                            "{} applied / {} failed".format(
                                transferred_count,
                                failed_override_count,
                            ),
                            message,
                        )

                    except Exception as legend_error:
                        if transaction.GetStatus() == DB.TransactionStatus.Started:
                            transaction.RollBack()

                        failed_count += 1

                        add_result_row(
                            result_rows,
                            dest_doc.Title,
                            legend_name,
                            "Failed",
                            0,
                            "Not completed",
                            str(legend_error),
                        )

                        logger.exception(
                            "Legend '%s' could not be copied to '%s'.",
                            legend_name,
                            dest_doc.Title,
                        )

                    current_operation += 1
                    progress.update_progress(
                        current_operation,
                        total_operations,
                    )

                if cancelled:
                    if destination_had_commit:
                        transaction_group.Assimilate()
                    else:
                        transaction_group.RollBack()
                else:
                    transaction_group.Assimilate()

            except Exception:
                if transaction_group.GetStatus() == DB.TransactionStatus.Started:
                    transaction_group.RollBack()

                logger.exception(
                    "Unexpected destination-level failure in '%s'.",
                    dest_doc.Title,
                )
                raise

        if progress.cancelled:
            cancelled = True

    output.print_table(
        table_data=escape_table_cells(result_rows),
        columns=[
            "Destination",
            "Legend",
            "Result",
            "Elements",
            "Overrides",
            "Message",
        ],
        title="Copy Results",
    )

    if override_failure_rows:
        output.print_table(
            table_data=escape_table_cells(override_failure_rows),
            columns=[
                "Destination",
                "Legend",
                "Source ID",
                "Destination ID",
                "Element Type",
                "Failure",
            ],
            title="Graphic and Recreation Failures",
        )

    if pattern_rows:
        output.print_table(
            table_data=escape_table_cells(pattern_rows),
            columns=[
                "Destination",
                "Legend",
                "Pattern Type",
                "Pattern",
            ],
            title="Patterns Added to Destination",
        )

    completed_count = succeeded_count + warning_count

    if cancelled:
        status_message = "Copy operation cancelled."
    else:
        status_message = "Legend copy operation complete."

    summary = (
        "Completed: {}\n"
        "Copied successfully: {}\n"
        "Copied with warnings: {}\n"
        "Failed: {}\n"
        "Skipped: {}\n"
        "Override or recreation failures: {}\n"
        "Patterns added to destinations: {}\n\n"
        "See the pyRevit output window for details."
    ).format(
        completed_count,
        succeeded_count,
        warning_count,
        failed_count,
        skipped_count,
        len(override_failure_rows),
        len(pattern_rows),
    )

    forms.alert(
        status_message,
        sub_msg=summary,
    )


if __name__ == "__main__":
    main()
