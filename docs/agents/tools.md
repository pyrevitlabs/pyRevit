# MCP tools

This page is for people who connect an MCP client or write an agent. The tools, their arguments and their MCP hints are in the generated [tool reference](tool-reference.md); the server's own tool schemas are authoritative for argument names and types. This page covers what the schemas do not say.

## Tool behaviour beyond the schema

### Session and context

- `list_revit_instances` lists running Revit sessions with the agent host, each one's agent session state, and `busy` when the session is serving another call.
- `request_session` opens the agent panel with the `reason` (at most 300 characters), at most once a minute. Only the user can start the session.
- `get_context` reports the agent policy and whether an administrator set it, `reckless: true` when [reckless mode](approval.md#reckless-mode) is on, and `scripting` (the engine and Python version scripts run on). The document and each open document carry a `key` that names it while it stays open; a reopened file gets a new one, and a key from an earlier Revit session is refused with `unknown_document`. The active view, selection and levels are null when the active document isn't in the session, which `document.in_session` says. A document's file `path` is given only for documents in the session and the models linked into them, even when a linked model shows `in_session: false`; the other open documents are listed without it.
- `get_skill` and `list_skills` serve the guidance described under [Skills](skills.md#skills); the server's instructions tell agents which skill to read first.

### Reading the model

- `inspect_elements` describes up to 50 elements of the `document` it names, active or not; a repeated id is described once.
- `lookup_revit_api` reflects from the running Revit. A result also carries the namespace, the Python import line and a `creation` list of the static factories and `doc.Create.New…` methods that return the type. A missing member returns `found: false` with the closest names, including matching values of other enums. `name` takes up to 256 characters.
- `lookup_pyrevit_api` marks a symbol on the [reviewed unsafe list](scripts.md#library-calls-refused-or-adapted-during-a-run) with `tier` (`deny`, `managed` or `warn`) and `warning`. A listed name outside the indexed paths returns `found: false` with `flags` holding the same fields. When the list cannot be read, the result carries `flags_unavailable` with the reason. It works without Revit.
    - A search drops filler words (`all`, `the`, `current`) and matches plurals and common abbreviations (`walls`, `params`, `bbox`, `tx`). When no symbol covers every word, it returns partial matches only if a symbol name matches and covers at least 50% of the meaningful search terms.
    - If any non-verb search term matches no indexed symbol, the lookup returns `found: false` with at most five `near_matches` by name and signature. They are not paginated, and a miss omits `total` and `next_offset`.
    - `limit` and `offset` page successful (`found: true`) results, which carry `total` and `next_offset`: 25 members by default for a module listing, 10 matches for a search, both at most 100. Only the first three matches of the first page carry `doc` and `import`; later pages omit them.
- `lookup_revit_api_versions` reads `pyrevitlib/pyrevit/agent/revit_api_catalog.json`, which ships with pyrevitlib, and works without Revit. It fails with `catalog_unavailable` when the catalog is missing.
    - A type lists up to 100 of its members that differ between years; `truncated: true` means more were left out, so look the member up by `type.member`.
    - A member the type does not list itself is looked up on its base types: the result reports the years the declaring base lists, limited to the requested type's years, and names the base in `declared_on`. When those years start after the requested type's first year, `earlier_years_unknown: true` and a `note` say the earlier years are unknown, not unsupported: the catalog omits members whose availability did not change.
    - Constructors (`Type..ctor`) are not inherited, so they are never looked up on a base.
    - A Revit class the catalog names only as a base or derived class (such as `FamilyInstance` or `Room`) resolves as a class present in every catalog year, with no members of its own.
    - A known type with a member that neither it nor its bases list returns `found: true` and `changed: false`: the member is unchanged or unknown, not proof it is absent. An unknown type returns `found: false`.

### Showing and capturing

`show_elements` needs no approval prompt.

- The `document` it names must be the active one.
- It takes up to 20000 integer ids and 100 distinct categories (a repeated category counts once). The categories may match at most 20000 elements (`too_many_elements` otherwise). An id with no element is listed in `missing_ids`.
- If Revit can't zoom, the response has `zoomed: false` and a `zoom_failed` error instead of a dialog blocking Revit.
- `isolate` and `hide` leave out ids the active view doesn't show and list them in `not_in_view_ids`. `select` lists them there too but still selects them, so `zoom` can open a view that shows them. While a temporary isolate is on, the elements it hides count as not shown, so `reset` before isolating others.
- `view` is the view acted on. When zooming makes Revit open another view, `active_view` names it.

`capture_view` saves each PNG under `%APPDATA%\pyRevit\agent\captures`.

- Every mode needs the `document` to be the active one, because Revit switches to any document it renders.
- `export` renders any view through Revit, named by name, id or sheet number. A schedule renders on a temporary sheet that is rolled back. A schedule rejects `detail_level` and `display_style` with `view_not_supported`, and so does a schedule filtered by sheet on Revit 2023 and later, which would render empty there; Revit 2021 and 2022 can't report it.
- `viewport` renders an open view through Revit, cropped to what its window shows now (zoom, pan, temporary isolate; no selection highlight), in a rolled-back transaction. Straight grids and levels that run past that region are trimmed to it, so their heads sit at its edge. Multi-segment grids are not trimmed, and in a workshared model nothing is, so those can still make the image wider than the window. Section and elevation markers are not trimmed either, so on a plan they can still widen the image. It fails with `view_too_narrow` when the window shows a region more than 4 times taller than wide, before changing anything: activate the view and enlarge its window, or use `export`.
- `screen` captures the active view window as the user sees it (selection, temporary isolate). It fails with `view_not_active` for any other view, and with `view_obscured` when another application's window covers any part of it; click-through overlays such as the GeForce overlay don't count. A locked or disconnected Windows session fails with `view_obscured` too; use `export` or `viewport` there.
- View `3d` renders a temporary 3D view of model categories only, which is rolled back. It is framed by a section box around the model (or `elements`, up to 20000 integer ids) and seen from `direction`. `eye` and `target` (feet) switch it to a perspective camera without a section box. `section` (`origin`, `normal`, optional `depth`) renders a temporary section or elevation for a horizontal `normal`, or a plan cut at `origin` height for `[0, 0, -1]`, framed on `elements` or the model. Ids in `elements` that don't exist are listed in `missing_ids`, also on an error.
- `detail_level` and `display_style` apply to the temporary view and, in `export` and `viewport` modes, to a named view for that capture only, inside the same rolled-back group. A view template that controls them is detached there. In a workshared model a view you don't own is duplicated and the copy is changed, so nothing is borrowed. `viewport` refuses such a view while its temporary hide/isolate is on.
- A view name shared by several views fails with `view_ambiguous` and lists their ids, types and sheet numbers. Pass `view_type`, a Revit `ViewType` name such as `FloorPlan`, to keep only views of that type; it is not valid with `active` or `3d`. In `screen` mode a shared name resolves to the active view when it is one of them. A digits-only selector is tried as an id first, then as a name.
- When the capture turns annotation crop on (`export` of a cropped view that shows annotation outside the crop, and `viewport`) and an annotation crosses the crop edge, Revit hides that annotation entirely and the response has `annotation_clipped: true`. The field is absent otherwise.

### Creating and opening documents

`create_project`, `create_family` and `open_document` are fixed host operations, not scripts, so scripts still can't `SaveAs`. They name no `document`, and need a `title`.

- `create_project` creates a project from `template` (default: Revit's default project template), saves it to `path`, a new `.rvt` in an existing folder, and opens it as the active document. It never overwrites a file.
- `create_family` does the same for a new `.rfa` from a `.rft` template. Without `template` it looks for `Generic Model.rft`, then `Metric Generic Model.rft`, in Revit's family template folder and its language folders. Templates with localized file names aren't found, so pass `template` there; the error lists the folders searched.
- `open_document` opens an existing `.rvt` or `.rfa` as the active document, or activates it when this Revit already has it open. It refuses a workshared project that isn't open yet: the user opens it in Revit with Create New Local, because agents don't open central files.
- The [policy](approval.md) decides: `readonly` refuses, `ask` prompts the user with the `title` and the paths, and says when the file will join the session, `auto` proceeds. The host checks the named files on disk only after that, because reaching a network path makes Windows sign in to its server.
- A `path` or `template` with a `.` or `..` folder, with line breaks or other control or format characters, or longer than 400 characters, is refused with `invalid_params`, so the prompt shows each path plainly.
- Under `ask` they need no session, because the prompt is the user's consent. Under `auto` they need one like any other tool, and a paused session always stops them. When the config names a looser policy than the one in force, Revit asks the user to confirm it first, as before a modify run. If they confirm `auto` with no session open, that request still shows its own prompt; later ones need a session.
- A file they open joins the current session and stays open when the session ends, unlike a document a run opens. A file that was already open isn't added; the user adds it in the agent panel. A document a run opened stays open too once `open_document` shows it.
- They return the same context as `get_context`. Without a session they return only the opened `document` and the `session` state.

### Running scripts

- `run_query` always rolls back model changes, but the script itself has full access to the machine, so the tool isn't marked read-only for MCP clients.
- `run_modify` takes a script or a reviewed `operation` id with its `inputs` (exactly one of the two). `dry_run=true` previews the change set and rolls back. A committed run needs the user's approval under policy `ask`; see [Approval and policy](approval.md).
- `workspace` appends a folder of the agent's own modules to `sys.path`, after the library paths, so its modules don't take precedence over standard library or pyRevit modules by path order. A top-level name that another import finder or an earlier `sys.path` entry, a ZIP included, can already resolve, such as a standard library module, resolves there and never to the workspace, so give modules unique names. A workspace folder that is already on `sys.path` is moved last for the run and put back afterwards. Its modules are re-imported fresh every run.
- `timeout_s` (default 300) stops a script that runs too long, except in [reckless mode](approval.md#reckless-mode); see the timeout rules in [Script contract](scripts.md#script-contract).
- `get_run` returns a recorded run: its outcome fields, then the first page of a result too large to return inline, then the recorded output and script. With `offset` or `length` it returns only `run_id` and `result_page`, which is `null` when the run has no result; a call by request id returns the run's own `run_id`. Without `length`, a page fits in 32,768 bytes once escaped as JSON with its fields, so a page of JSON with many quotes holds fewer characters; with it, that many characters, at most 204,800. Pages are counted and offset in characters. The recorded output, up to 65,536 characters, can't be paged.
- `get_recording` returns a [recording](records.md#recorder) the user made: a JSON timeline of element changes, pyRevit commands and output, logs, extension breadcrumbs and screenshot files. Without `recording_id` it lists recent recordings. It works without Revit.
- `list_automation` works without Revit. `run_automation` runs an operation as a rolled-back query and accepts no Python source. See [Automation operations](#automation-operations).

## Calls and results

`run_query`, `run_modify`, `inspect_elements`, `show_elements` and `capture_view` take
`document`: a key from `get_context`. All of them require it, except `run_query` while no document is open (see below). Element ids are always read in that document, so ids
from one document can't reach another. A key for a closed document is refused with
`unknown_document`. A title or path is not a key and is refused the same way; when it
names exactly one open document, the message gives that document's key. A path gets that hint
only for a document in the session, or in the one about to start automatically. The CLI's `pyrevit agent run` takes `--document` and works in the active
document without it.

While no document is open, `run_query` also runs without `document`: the script's `doc` and
`uidoc` are `None`, so it can open the first model with `OpenAndActivateDocument`, and the
decision of a run that succeeds is `no_document`. This needs `[agent] session_start` set to `auto`, because a session
started in the [agent panel](sessions.md#sessions-and-the-agent-panel) needs a document. While a document is open, a
`run_query` without `document` is refused with `invalid_params`.

Every request that runs on Revit's main thread closes the dialogs Revit opens during it and
reports them in `dialogs`, so a dialog can't leave the call hanging.

Tools that read, show or change the model (`run_query`, `run_modify`, `inspect_elements`,
`show_elements`, `navigate_revit_link`, `capture_view`, `create_project`, `create_family`,
`open_document`) require a `title` of at most 120 characters and accept a `reason` of at most 300. The agent panel shows both in its log.

Under `ask`, only modify runs and the tools that
[create or open documents](#creating-and-opening-documents) prompt the user. `show_elements` is a fixed host operation that
changes presentation, never model elements. Temporary hide/isolate runs in its own small
transaction because the Revit API requires one, and that state isn't saved with the
model. The agent is told to use it rather than writing `run_modify` scripts to show
things. Because they change view state, write files or open documents, `show_elements`,
`navigate_revit_link`, `capture_view`, `create_project`, `create_family` and `open_document` are annotated for MCP clients as neither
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

The result is returned inline when its JSON is at most 32,768 bytes in UTF-8. A larger one is
replaced by `result_truncated: true`, a `result_summary` that gives its type and size (for an
object, the type and size of its first fields, within 4,096 bytes) and a `result_note` that
says to page it with `get_run`. A result over the host's 262,144-character limit is saved to
`result.json` and never reaches the MCP server, so its response has `result_truncated` and
`result_note` but no `result_summary`. Output is returned inline up to 8,192 bytes in UTF-8;
longer output keeps its start and its end, with `output_truncated: true` and an `output_note`, and
`get_run` returns the output the host recorded.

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
and adds a warning. When the run record could not be written, the response carries
`record_written: false` and the MCP server skips its result and output limits for it, since
`get_run` may have nothing to page; the host's limits still apply. The corresponding `get_run` record can be incomplete or unavailable.

Every tool that talks to Revit accepts an optional `revit` argument (a year such as
`"2024"`, a process id or a clone name) for when several Revit sessions run.
`pyrevit mcp --revit=<year|pid|clone>` sets a default, which an empty or `null` `revit` also uses. Its schema lists `null` as a type.

The MCP server sends one call at a time to each Revit, since Revit runs one request at a time;
calls to
different Revit sessions don't wait for each other. `list_revit_instances` doesn't
wait for calls in progress: it pings every Revit at once, and reports `busy: true` for one that
still has a call from this server open, or that doesn't accept the ping within 1.5 seconds because
other clients (such as `pyrevit agent run`) hold all its connections. The host answers a ping on its
pipe thread, so a Revit that is only running another client's request still answers it. A Revit whose pipe is not listening, or that gets no answer within
5 seconds, reports `responding: false` (`pyrevit agent status` uses the same ping, prints `busy` for a Revit that is only serving another client, and shows each session's clone and engine). A client's `notifications/cancelled` frees the call's
turn. A call cancelled while it waited for its turn was not sent; one cancelled while waiting for
Revit's answer keeps running in Revit, so its outcome is `unknown`; the exception is a modify run waiting at the approval prompt: when the client disconnects, the host tries to close the prompt as No and, if the rollback succeeds, records `discarded_caller_gone` (see the run record notes for the cases where the prompt stays up or the rollback fails). A [document tool](#creating-and-opening-documents) call cancelled before the user answers its prompt, or before Revit starts it, creates and opens nothing. Cancelled later, its outcome is `unknown`; these calls leave no run record, so check the file and Revit. The server sends no response to a cancelled `tools/call`, as the MCP specification asks; the server does not reveal its own request id (it is not the MCP call id), so look for a run record with `pyrevit agent runs` (newest first) and open it with `pyrevit agent show <run_id>`. A call cancelled before it was sent, or while it still waited for an earlier call, left no run record.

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
{"document": "doc-3f9a1c27b4e0-1", "operation": "pyrevit.walls.create",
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
document is still open and is the active document immediately before presenting elements. If the document isn't the active one, it returns `wrong_document`; if it has
closed, `unknown_document`; and if the link doesn't match the document, `stale_link`. Activate the
intended document and inspect the elements again. Navigation only uses the fixed presentation
operation and never executes a command or changes model elements.
