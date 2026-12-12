---
name: pyrevit-library
description: Use before writing raw Revit API code, map of the pyrevitlib (pyrevit.revit) and rpw helpers for lookups, element and view creation, parameters, units, transactions and navigation.
---

# pyrevitlib and rpw

pyRevit ships two maintained libraries that agent scripts can import on every engine. Use them first: their functions handle version differences, engine quirks and the Revit API traps agents fall into. Write raw `DB.` code only for what they don't cover.

## Finding a function

`lookup_pyrevit_api` searches both libraries from their source, without Revit:

- `lookup_pyrevit_api(query="section box")` searches names and docstrings.
- `lookup_pyrevit_api(query="create_gable_roof")` returns the signature, the full docstring and the import line.
- `lookup_pyrevit_api(query="pyrevit.revit.db.create")` lists a module. A module listing and a search return one page: read `total` and pass `next_offset` as `offset`, with `limit` up to 100. A search with no good match returns `found: false` and a few `near_matches` instead of weak hits.
- A result carrying `tier` and `warning` is on the reviewed unsafe list: `deny` is refused in a run, `managed` is recorded and detached when the run ends, `warn` is allowed and only flagged, as for process, network, file and credential helpers. `revit-scripting` lists what a run refuses.
- `list_automation(offset=0, limit=25)` lists reviewed APIs with stable IDs, effects, context and transaction requirements. Entries with `invocable: true` run through `run_automation`, entries with `run_modify_operation: true` run through `run_modify`, and most list the `inputs` they take. Use an ID with `lookup_pyrevit_api` to read its full contract.
- `run_automation(id=..., inputs=...)` runs an invocable operation through the guarded query path, so nothing it does is kept. Pass the listed inputs by name, and `document=key` for an operation that works in a document; an `element` input is an element id number, and an optional input is left out rather than set to null. For example `run_automation(id="pyrevit.elements.name", document=key, inputs={"element": 316542})` or `run_automation(id="pyrevit.sheets.list", document=key, inputs={"include_placeholders": false})`. List results come back as `value` with `total` and `truncated`, and keep their first 200 items. `pyrevit.elements.by-category` is the exception: `categories` is an array of 1 to 20 `OST_` names, `limit` is 1 to 200 and defaults to 50, and the result has `elements`, `total`, `truncated` and `unknown_categories`. A document-bound operation works in the document `document` names, which doesn't have to be the active one.
- `run_modify(document=key, operation=id, inputs=...)` runs an operation marked `run_modify_operation: true`, with the same approval, `dry_run` and single undo entry as a script; pass `operation` or `script`, not both. For example `run_modify(document=key, operation="pyrevit.walls.create", inputs={"start": [0, 0], "end": ["5m", 0], "wall_type": "Generic - 200mm"})`.
- Each input is listed with a type: `string`, `number`, `integer`, `boolean`, `scalar` (a string or number, such as `"6'-3\""` or `2400`), `element` and `elements` (element ids), `element_id` and `element_ids` (ids passed unresolved), `point` and `points` (`[x, y]` or `[x, y, z]`, numbers or length strings such as `"5m"`), `strings`, or `enum:A|B` (one of the listed tokens). A list takes 1 to 200 items, except for `pyrevit.elements.by-category` above.

When a script fails on a name from these libraries, the error hint lists similar names.

## Where things live

```python
from pyrevit import revit
from pyrevit.revit.db import query, create, update
from pyrevit.revit import units, ui
```

| Need | Use |
|---|---|
| Transaction | `with revit.Transaction("name", doc=doc) as txn:` rolls back and re-raises on an exception. Leaving the block does not raise when Revit refuses the commit: read `txn.committed` afterwards |
| The run's document | `doc`, which the run injects: the document the call names with `document`. `uidoc` is set only when that document is the active one |
| Active document, view, selection | `revit.doc`, `revit.uidoc`, `revit.active_view`, `revit.get_selection()`. These are always Revit's active document, which is the run's `doc` only when `uidoc` is set |
| Levels, types, family types, views by name; raises with the valid names | `query.find_level`, `query.find_type(DB.WallType, "name")`, `query.find_family_symbol("36\" x 84\"", family_name=..., category="OST_Doors")` or `query.find_family_symbol("Family : 36\" x 84\"")`, `query.find_view`, `query.find_plan_view(level)` |
| Other lookups (return None or a list when nothing matches) | `query.get_types_by_class`, `query.get_family_symbol`, `query.get_all_views`, `query.get_view_by_name`, `query.get_category("OST_Walls")`, `query.get_elements_by_categories`, `query.get_param`, `query.get_sheets`, `query.get_elements_by_parameter`… |
| Extents | `query.get_elements_bounding_box(elements)`, `query.get_model_elements()` |
| Walls, floors, ceilings, rooms, room separation, model lines | `create.create_wall(s)`, `create.create_floor`, `create.create_ceiling`, `create.create_room`, `create.create_room_separation_lines`, `create.create_model_lines` |
| Roofs | `create.create_gable_roof`, `create_hip_roof`, `create_shed_roof`, `create_footprint_roof`; gable end walls with `create.create_gable_wall`, or `update.attach_wall_tops(walls, roof)` where Revit supports wall attachment |
| Non-rectangular walls | `create.create_profile_wall(points)` from an outline in the wall's vertical plane |
| Doors, windows, furniture, columns | `create.place_hosted_instance`, `create.place_family_instance`, `create.create_column` |
| Views | `create.create_plan_view`, `create_model_3d_view`, `create_section_view`, `create_elevation_view` |
| Drawings | `query.get_face_references(element, direction)`, `create.create_dimension`, `create.tag_elements`, `create.create_room_tags`, `create.create_schedule`, `create.create_sheet`, `create.place_on_sheet` |
| View framing and visibility | `update.set_section_box`, `update.orient_3d_view`, `update.set_3d_view_camera`, `update.crop_view_to_elements`, `update.set_crop_region`, `update.hide_non_model_categories`, `update.hide_categories` |
| Family content (family documents; see `family-geometry`) | `create.create_reference_plane`, `query.get_reference_plane`, `create.create_labelled_dimension`, `create.align_faces_to_planes`, `create.load_family_document`, `update.set_formula` |
| Navigation | `ui.request_view_change(view)`, `ui.zoom_to_elements(elements)`, `ui.zoom_fit()` |
| Units | `units.parse_length("32'-6\"")` (feet), `units.parse_slope("8:12")` (rise over run), `units.format_length(value)` |
| Parameters | `query.get_param(element, name)`, `update.update_param_value(param, value)` |
| Numbers on elements in a view, as markers or a heatmap | `from pyrevit.revit import avf`: `avf.show_values(view, {element_or_id: number}, name=..., unit=...)` reports what was shown and why anything failed. By default it replaces every value of `name`; to add or change single values pass `keep_others=True`, where None as a value removes one. `avf.clear_values(view, name)` removes all values of a name. A dry run or a rolled back run can leave the values in the view, so clear them yourself |
| Clickable icons in a view, for buttons (Revit 2022+) | `from pyrevit.revit import tmpgfx`: `tmpgfx.get_manager(tool_name, doc, HandlerSubclass)` and `tmpgfx.dispose(tool_name)`. The bundle needs `engine: persistent: true` |
| Element ids across Revit versions | `from pyrevit.compat import get_elementid_value_func` |
| Wrappers with a friendlier API | `from rpw import db`: `db.Collector(of_class="Wall", is_not_type=True)`, `db.Element(element).parameters["Comments"].value`, `db.Room`, `db.Wall`, `db.View`, graphic overrides |

Functions that create elements take points as `DB.XYZ` or `(x, y[, z])` tuples, and lengths as feet or strings such as `32'-6"` and `900mm`. Types, levels and family types can be passed by name.

## Revit's own utility classes

When the libraries don't cover a step, Revit may still have it in a static `...Utils` class that isn't reachable from the element: wall joins, face references for hosting, solid booleans, MEP caps and terminal connections, beam end joins, unit formatting, worksharing. Read `get_skill("pyrevit-library", "revit-utilities.md")` before writing the geometry or connection logic yourself, and before concluding that the API can't do something.

## Rules

- **Libraries first, raw API second.** Look the task up with `lookup_pyrevit_api` before writing `DB.` code for it.
- **Pass `doc=doc`.** Library functions work in Revit's active document unless told otherwise, and the run's `doc` can be another document in the session. Pass `doc=doc` to every function that takes it: `revit.Transaction("name", doc=doc)`, `query.find_level("Level 1", doc=doc)`, `create.create_walls(..., doc=doc)`. Use `doc`, never `revit.doc`. A call without it reads or changes the active document: a change there is reported under `changes.other_documents`, and when that document is outside the session the run is rolled back and the session paused.
- **Prefer `find_*` to `get_*` in agent scripts.** `get_*` returns None and the script carries on; `find_*` stops with the names that exist.
- **Don't use `pyrevit.forms` or `rpw.ui.forms`.** Agent runs have no user to answer a dialog, and `pyrevit.forms` windows raise `AgentGuardError`. `revit-scripting` lists the other refused calls.
- **Report library gaps.** If a common step has no function, say so in your answer; the maintainers add missing functions to the libraries.
