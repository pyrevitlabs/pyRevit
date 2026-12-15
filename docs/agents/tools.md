# MCP tools

This page is for people who connect an MCP client or write an agent. The server's own tool schemas are authoritative for argument names and types.

| Tool | Changes the model | Purpose |
|---|---|---|
| `get_skill` | no | Task guidance in markdown (see [Skills](skills.md#skills)); the server's instructions tell agents which skill to read first |
| `list_skills` | no | The available skills with their source and SHA-256 digest (see [Skills](skills.md#skills)) |
| `list_revit_instances` | no | Running Revit sessions with the agent host, each one's agent session state, and `busy` when it is serving another call |
| `request_session` | no | Ask the user to start an agent session. The agent panel opens with the `reason` (at most 300 characters), at most once a minute. Only the user can start the session |
| `get_context` | no | Revit and pyRevit versions, agent policy and whether an administrator set it (and `reckless: true` when [reckless mode](approval.md#reckless-mode) is on), `scripting` (engine and Python version scripts run on), document, `open_documents`, active view, selection, levels. The document and each open document carry a `key` that names it while it stays open; a reopened file gets a new one. The active view, selection and levels are left out (null) when the active document isn't in the session, which `document.in_session` says |
| `inspect_elements` | no | Class, category, type, level, location, bounding box and parameters of up to 50 elements of the `document` it names, active or not; a repeated id is described once |
| `lookup_revit_api` | no | Signatures of a Revit API type or member (`name`, up to 256 characters), reflected from the running Revit. Also its namespace and Python import line, and a `creation` list: static factories and the `doc.Create.New…` methods that return the type. A missing member returns `found: false` with the closest names, including matching values of other enums. Takes `name`, or `query` as an alias to match `lookup_pyrevit_api` |
| `show_elements` | no | Select, zoom to, or temporarily isolate / hide elements (by id or category) in the active view, or reset the temporary mode. The `document` it names must be the active one. Up to 20000 integer ids and 100 distinct categories (a repeated category counts once), and the categories may match at most 20000 elements (`too_many_elements` otherwise); an id with no element is listed in `missing_ids`. No approval prompt. If Revit can't zoom, the response has `zoomed: false` and a `zoom_failed` error instead of a dialog blocking Revit. `isolate` and `hide` leave out ids the active view doesn't show and list them in `not_in_view_ids`; `select` lists them there too but still selects them, so `zoom` can open a view that shows them; while a temporary isolate is on, the elements it hides count as not shown, so `reset` before isolating others. `view` is the view acted on; when zooming makes Revit open another view, `active_view` names it. |
| `navigate_revit_link` | no | Select, zoom to, isolate or temporarily hide the elements of a `link` returned by `inspect_elements` (see [Navigation links](#navigation-links)) |
| `capture_view` | no | PNG of a view of the `document` it names, for visual checks. `export` renders any view of the document through Revit, named by name, id or sheet number, and a schedule on a temporary sheet that is rolled back (a schedule rejects `detail_level` and `display_style` with `view_not_supported`, and so does one filtered by sheet on Revit 2023 and later, which would render empty there; Revit 2021 and 2022 can't report it); `viewport` renders an open view through Revit cropped to what its window shows now (zoom, pan, temporary isolate; no selection highlight), in a rolled-back transaction, and fails with `view_too_narrow` when the window shows a region more than 4 times taller than wide, before changing anything (activate the view and enlarge its window, or use `export`); `screen` captures the active view window as the user sees it (selection, temporary isolate) and fails with `view_not_active` for any other view; every mode needs the document to be the active one, because Revit switches to any document it renders, and `screen` fails with `view_obscured` when another application's window covers any part of it (click-through overlays such as the GeForce overlay don't count); view `3d` renders a temporary 3D view of model categories only, framed by a section box around the model (or `elements`, up to 20000 integer ids) and seen from `direction`, which is rolled back. `eye` and `target` (feet) switch it to a perspective camera without a section box; `section` (`origin`, `normal`, optional `depth`) renders a temporary section or elevation for a horizontal `normal`, or a plan cut at `origin` height for `[0, 0, -1]`, framed on `elements` or the model; ids in `elements` that don't exist are listed in `missing_ids`, also on an error. `detail_level` (`coarse`, `medium`, `fine`) and `display_style` (`wireframe`, `hidden_line`, `shaded`, `shaded_edges`) apply to the temporary view and, in `export` and `viewport` modes, to a named view for that capture only, inside the same rolled-back group (a view template that controls them is detached there; in a workshared model a view you don't own is duplicated and the copy is changed, so nothing is borrowed; `viewport` refuses such a view while its temporary hide/isolate is on). A view name shared by several views fails with `view_ambiguous` and lists their ids, types and sheet numbers (pass `view_type`, a Revit `ViewType` name such as `FloorPlan`, to keep only views of that type; not valid with `active` or `3d`), except in `screen` mode when one of them is the active view; a digits-only selector is tried as an id first, then as a name. When the capture turns annotation crop on (`export` of a cropped view that shows annotation outside the crop, and `viewport`) and an annotation crosses the crop edge, Revit hides that annotation entirely and the response has `annotation_clipped: true`; the field is absent otherwise. Saved under `%APPDATA%\pyRevit\agent\captures`. |
| `run_query` | never | Run a read-only script; model changes are always rolled back, but the script itself has full access to the machine, so the tool isn't marked read-only for MCP clients. `workspace` appends a folder of the agent's own modules to `sys.path`, after the library paths, so its modules don't take precedence over standard library or pyRevit modules by path order (give them unique names: a top-level name that another import finder or an earlier `sys.path` entry, a ZIP included, can already resolve, such as a standard library module, resolves there and never to the workspace; a workspace folder that is already on `sys.path` is moved last for the run and put back afterwards); they are re-imported fresh every run. `timeout_s` (default 300) stops a script that runs too long, except in [reckless mode](approval.md#reckless-mode); see the timeout rules in [Script contract](scripts.md#script-contract). |
| `run_modify` | after approval | Run a changing script against the `document` it names, or a reviewed modify operation by `operation` id with its `inputs` (exactly one of `script` and `operation`). `dry_run=true` previews the change set and rolls back |
| `get_run` | no | A recorded run: response, script, and pages of a large result |
| `get_recording` | no | A [recording](records.md#recorder) the user made: a JSON timeline of element changes, pyRevit commands and output, logs, extension breadcrumbs and screenshot files. Without `recording_id` it lists recent recordings. Works without Revit |
| `lookup_pyrevit_api` | no | Signature, docstring and import line of a pyrevitlib or rpw function, a module listing, or a search by words. A symbol on the [reviewed unsafe list](scripts.md#library-calls-refused-or-adapted-during-a-run) carries `tier` (`deny`, `managed` or `warn`) and `warning`; a listed name outside the indexed paths returns `found: false` with `flags` holding the same fields. When the list cannot be read, the result carries `flags_unavailable` with the reason. A search drops filler words (`all`, `the`, `current`), matches plurals and common abbreviations (`walls`, `params`, `bbox`, `tx`), and when no symbol covers every word returns partial matches only if a symbol name matches and covers at least 50% of the meaningful search terms; if any non-verb search term matches no indexed symbol, the lookup returns `found: false` with at most five `near_matches` by name and signature. `limit` and `offset` page successful (`found: true`) results, which carry `total` and `next_offset` (25 members by default for a module listing, 10 matches for a search, both at most 100); only the first three matches of the first page carry `doc` and `import`, later pages omit them; miss responses omit `total` and `next_offset`, and `near_matches` are not paginated. Works without Revit |
| `lookup_revit_api_versions` | no | The Revit years (2021 onward) a Revit API type or member exists in, its obsolete-since year and Autodesk's replacement hint, read from `pyrevitlib/pyrevit/agent/revit_api_catalog.json`, which ships with pyrevitlib (an older clone's `dev/checks/revit_api_catalog/catalog.json` is the fallback). A type lists up to 100 of its members that differ between years; `truncated: true` means more were left out, so look the member up by `type.member`. A member the type does not list itself is looked up on its base types: the result reports the years the declaring base lists, limited to the requested type's years, and names the base in `declared_on`. When those years start after the requested type's first year, `earlier_years_unknown: true` and a `note` say the earlier years are unknown, not unsupported: the catalog omits members whose availability did not change, so a member the type declared itself before it moved to the base (`StairsEditScope.IsPermitted`, on `EditScope` since 2022) looks the same as one added to the base. Constructors (`Type..ctor`) are not inherited, so they are never looked up on a base. A Revit class the catalog names only as a base or derived class (such as `FamilyInstance` or `Room`) is unchanged: it resolves as a class present in every catalog year, with no members of its own. A known type with a member that neither it nor its bases list returns `found: true` and `changed: false` (the member is unchanged or unknown, not proof it is absent); an unknown type returns `found: false`. Takes `name`. Works without Revit; fails with `catalog_unavailable` when neither file exists |
| `list_automation` | no | The marked pyrevitlib and rpw operations (see [Automation operations](#automation-operations)), with `invocable`, `run_modify_operation` and the `inputs` each takes. Works without Revit |
| `run_automation` | never | Run an invocable operation by id with a JSON input object, in the `document` it names when the operation needs one. Runs as a query, so changes are rolled back; it accepts no Python source |

`run_query`, `run_modify`, `inspect_elements`, `show_elements` and `capture_view` take
`document`: a key from `get_context`. All of them require it, except `run_query` while no document is open (see below). Element ids are always read in that document, so ids
from one document can't reach another. A key for a closed document is refused with
`unknown_document`. A title or path is not a key and is refused the same way; when it
names exactly one open document, the message gives that document's key. The CLI's `pyrevit agent run` takes `--document` and works in the active
document without it.

`create_project` creates a project from a template (`template`, default Revit's default project template), saves it to `path`, which must be a new `.rvt` file in an existing folder, and opens it as the active document. It is a fixed host operation, so it isn't a script and scripts still can't `SaveAs`. The [policy](approval.md) decides: `readonly` refuses, `ask` prompts the user with the template and path, `auto` proceeds. It needs no session when `[agent] session_start` is `user` and the policy is `ask`, because the prompt is the user's consent; the new project then isn't in a session until the user starts one on it. Under `auto` it needs a session like any other tool, and a paused session stops it. It returns the same context as `get_context`.

`create_family` is the same operation for a family: it creates a family from a `.rft` template (`template`, default the Generic Model family template found in Revit's family template folder, or in one of its language folders), saves it to `path`, which must be a new `.rfa` file in an existing folder, and opens it as the active document. When the default template isn't found, the error lists what was searched and asks for an explicit `template`. The policy, the approval prompt, the session rule and the returned context are those of `create_project`.

`open_document` opens an existing `.rvt` or `.rfa` at `path` as the active document, or activates it when this Revit already has it open. It refuses a workshared project: the user opens it in Revit with Create New Local, because agents don't open central files. The policy and the session rule are those of `create_project`; the approval prompt names the file. A file it opens joins the current session as a document the agent opened, which closes without saving when the session ends; a file that was already open is left as it was, so the user adds it to the session in the agent panel. It returns the same context as `get_context`.

While no document is open, `run_query` also runs without `document`: the script's `doc` and
`uidoc` are `None`, so it can open the first model with `OpenAndActivateDocument`, and the
decision of a run that succeeds is `no_document`. This needs `[agent] session_start` set to `auto`, because a session
started in the [agent panel](sessions.md#sessions-and-the-agent-panel) needs a document. While a document is open, a
`run_query` without `document` is refused with `invalid_params`.

Every request that runs on Revit's main thread closes the dialogs Revit opens during it and
reports them in `dialogs`, so a dialog can't leave the call hanging.

Tools that read, show or change the model (`run_query`, `run_modify`, `inspect_elements`,
`show_elements`, `navigate_revit_link`, `capture_view`) require a `title` of at most 120
characters and accept a `reason` of at most 300. The agent panel shows both in its log.

Only agent-written code needs approval. `show_elements` is a fixed host operation that
changes presentation, never model elements. Temporary hide/isolate runs in its own small
transaction because the Revit API requires one, and that state isn't saved with the
model. The agent is told to use it rather than writing `run_modify` scripts to show
things. Because they change view state or write files, `show_elements`,
`navigate_revit_link` and `capture_view` are annotated for MCP clients as neither
read-only nor destructive. `run_query` and `run_modify` are annotated open-world and
destructive, and not read-only, because the script they run can reach the network, the file
system and other processes. `run_automation` is annotated read-only and closed-world: it only
invokes shipped operations marked `query` or `pure` that open no transaction, and the run is a
rolled-back query. That annotation reflects the marker contract, not a sandbox: the marker
limits an operation's mode and transactions, not what the Python it calls can reach. Clients
should ask the user to approve each run call.

`run_query` and `run_modify` return a compact result for the agent: `status`, then
`error` (when present), `decision`, `result` and `output`. The non-empty change set,
failures, dialogs and blocked operations follow, and `exports` lists the files the run
exported (the first 20, with `exports_note` when there are more).

The change set starts with `summary`, one line the host builds from every change, for example
`added 1 family (Door) with 3 types and 2 other elements (Legend Components), modified 1
element (Project Information), deleted 1 element`. It names up to 3 families and the 3 most
frequent categories, then `+N more`, and reads `no changes` for an empty set. Then come
counts, `by_category`, `added_ids`, `added_families` (id, category, name and class of every
added family and type, system types included), `modified` (the same fields) and
`deleted_ids`, each capped at 20 entries. The full record, with up to 50 of each, stays available through
`get_run`. `AttributeError` and `TypeError` failures carry a `hint` that names the
`lookup_revit_api` call to make, for example `'Collector' does not exist in
Autodesk.Revit.DB` or `check the overloads of 'FilteredElementCollector.OfCategory'`.

If the host cannot persist a result or run record, the response keeps the final model decision
and adds a warning. The corresponding `get_run` record can be incomplete or unavailable.

Every tool that talks to Revit accepts an optional `revit` argument (a year such as
`"2024"`, a process id or a clone name) for when several Revit sessions run.
`pyrevit mcp --revit=<year|pid|clone>` sets a default, which an empty or `null` `revit` also uses. Its schema lists `null` as a type.

The MCP server sends one call at a time to each Revit, since Revit runs one request at a time
(and a host older than the multi-connection pipe server accepts one connection at a time); calls to
different Revit sessions don't wait for each other. `list_revit_instances` doesn't
wait for calls in progress: it pings every Revit at once, and reports `busy: true` for one that
still has a call from this server open, or that doesn't accept the ping within 1.5 seconds because
other clients (such as `pyrevit agent run`) hold all its connections. The host answers a ping on its
pipe thread, so a Revit that is only running another client's request still answers it. A Revit whose pipe is not listening, or that gets no answer within
5 seconds, reports `responding: false` (`pyrevit agent status` uses the same ping, prints `busy` for a Revit that is only serving another client, and shows each session's clone and engine). A client's `notifications/cancelled` frees the call's
turn. A call cancelled while it waited for its turn was not sent; one cancelled while waiting for
Revit's answer keeps running in Revit, so its outcome is `unknown`; the exception is a modify run waiting at the approval prompt: when the client disconnects, the host tries to close the prompt as No and, if the rollback succeeds, records `discarded_caller_gone` (see the run record notes for the cases where the prompt stays up or the rollback fails). The server sends no response to a cancelled `tools/call`, as the MCP specification asks; the server does not reveal its own request id (it is not the MCP call id), so look for a run record with `pyrevit agent runs` (newest first) and open it with `pyrevit agent show <run_id>`. A call cancelled before it was sent, or while it still waited for an earlier call, left no run record.

## Automation operations

pyrevitlib and rpw functions marked with `@automation.operation` (from `pyrevit_automation`)
are listed by `list_automation` with a stable id, mode, effects, context and transaction.
`run_automation` can call an operation when it is hand-wired in
`dev/pyRevitLabs/pyRevitCLI/PyRevitAutomationOperations.cs`, or when its marker declares
`inputs` on a module-level `query` or `pure` function that opens no transaction:

```python
@automation.operation(
    "pyrevit.elements.name",
    PlainEnglish="Read an element name, including a view title on a sheet when requested.",
    effects=("model.read",),
    inputs=("element: element", "title_on_sheet: boolean?"),
)
def get_name(element, title_on_sheet=False):
```

Each input is `"<name>: <type>"`, with `?` for an optional one, and is passed as the keyword
argument of the same name. Types are:

- `string` (non-blank, at most 256 characters), `number`, `integer`, `boolean` and `scalar`
  (a string or number; a boolean is rejected).
- `element` (an element id, resolved to the element in the named document) and `elements`
  (a list of them).
- `element_id` and `element_ids`: element ids passed as `DB.ElementId` values, not resolved.
- `point` (`[x, y]` or `[x, y, z]`, each a number or a length string such as `"5m"`),
  passed as a tuple, and `points` (a list of points).
- `strings` (a list of strings).
- `enum:A|B|...` (exactly one of the listed tokens), such as
  `"type_class: enum:WallType|FloorType"`.

Every list input takes 1 to 200 items, and list ids must be positive. `inputs=()` declares an
operation that takes no inputs. A function with a `doc` parameter gets the named document.
List results keep their first 200 items and add `total` and `truncated`.

A module-level `modify` operation with `inputs` is not run by `run_automation`; `list_automation`
marks it `run_modify_operation: true`, and `run_modify` runs it with `operation` set to its id
and `inputs` set to its inputs:

```json
{"document": "doc-1", "operation": "pyrevit.walls.create",
 "inputs": {"start": [0, 0], "end": ["5m", 0], "wall_type": "Generic - 200mm"}}
```

The run takes the same approval prompt, agent policy, `dry_run` and single undo entry as a
modify script. `title` defaults to the operation's summary, and `workspace` is not used. An
operation marked `transaction="caller"` runs inside a transaction named after its id.

The CLI validates the inputs, then sends a fixed script that calls
`pyrevit.agent._operations.invoke`; the operation's module and function travel in the run's
inputs, never in the script. `invoke` checks the live marker and the inputs again inside
Revit. `dev/tests/python/library/test_automation_marker.py` fails when declared inputs don't match the
function they mark.

## Navigation links

`inspect_elements` returns an element `link` with a destination, document reference (its
`key`, title and path) and element ids. Pass that object to `navigate_revit_link` to select,
zoom to, isolate or temporarily hide the same elements. The Revit host checks that the link's
document is still open and is the active document immediately before presenting elements. If the document has closed or changed, it returns `stale_link`; activate the
intended document and inspect the elements again. Navigation only uses the fixed presentation
operation and never executes a command or changes model elements.
