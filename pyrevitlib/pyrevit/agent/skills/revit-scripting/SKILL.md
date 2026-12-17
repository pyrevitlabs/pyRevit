---
name: revit-scripting
description: Core Revit API scripting rules for the pyRevit agent runtime. Read before every query, dry run, or model change.
---

# Revit scripting through pyRevit

Read the `pyrevit-library` skill first and use `lookup_pyrevit_api` to find a maintained pyrevitlib or rpw function before writing raw Revit API code. Get context first, inspect the Revit API when uncertain, then run a focused script.

## Workflow

1. Call `get_context` before writing a script. It reports the open documents and their keys, the active document, view, selection, Revit version, policy, and Python engine.
2. Use `inspect_elements` and `lookup_revit_api` to verify types, members, and element ids.
3. Use `run_query` to inspect data. Use `run_modify` with `dry_run=true` before an actual change.
4. Use `get_run` when the immediate response is truncated or reports a persistence warning.

## Runtime contract

- Import APIs with `from pyrevit.api import DB, UI`.
- Only the raw Revit API is available. pyRevit's convenience methods on API types are not applied: use `list(collector)` not `.ToList()`, `get_Parameter(...)` and `Parameter.Set(...)` not `SetParameterValue`, and a collector rather than `doc.Walls`. `__revit__` is a plain `UIApplication`.
- Scripts receive `uiapp`, `app`, `uidoc`, and `doc`. `doc` is the document the call names with `document`; `uidoc` is set only when that document is the active one, so check it before using the selection or the active view. A modifying run requires a `doc`. While `get_context` lists no open document, call `run_query` without `document`: `doc` and `uidoc` are `None`.
- pyrevitlib and rpw functions work in Revit's active document unless told otherwise, and `revit.doc` is always the active one. Pass `doc=doc` to every library function that takes it, `revit.Transaction("name", doc=doc)` included, so the script works in the document the call names.
- `run_query` and dry runs roll model changes back. A modify run commits only after its configured policy permits it.
- In a workshared model attached to a central model (`IsWorkshared and not IsDetached`, checked on every document the script changes, not only `doc`), a query or dry run is not safe for changing or deleting elements the user doesn't own: Revit borrows them, can't roll the run back, and the run reports `rollback_incomplete`, though a missing report doesn't prove the model was restored. No at the approval prompt can't undo it either. Tell the user before such a run, or ask them to run it on a copy opened with Detach from Central.
- The rollback covers the document the call names and the documents that were already open. A document the script creates, such as `app.NewFamilyDocument(...)`, or a family from `EditFamily` is outside it: changes there are not rolled back and do not fail a `run_query`. `changes.other_documents` reports them with a `scope` instead of `rolled_back`. After a query, a dry run, or a modify run that fails or is discarded, the host attempts to close the background ones without saving, which discards those changes: check `closed_documents`, `unclosed_documents`, and warnings before assuming a document was closed. A modify run that is committed or changes nothing keeps them open in the session and lists their keys in `opened_documents`; they close without saving when the session ends.
- Open a Revit transaction for every model edit, then commit or roll it back before the script ends.
- The active run blocks save, save-as and synchronize-with-central, and cancels `Document.Export` and `Document.ExportImage` targets outside `export_dir`, a temporary folder the host creates for the run. Export there in any mode; the response lists the files in `exports`. Other APIs that write files, such as `ViewSchedule.Export`, are not checked, so point them at `export_dir` too. Do not rely on the other operations. A script that hits one gets Revit's generic exception, for example "Saving failed", and the response adds an `operation_blocked` warning naming the cancelled operation. An operation Revit does not let the guard cancel is neither blocked nor reported.
- These library calls raise `AgentGuardError`, because they would outlive the run or need a person: `revit.post_command`, `HOST_APP.post_command`, `revit.events.execute_in_revit_context`, every `pyrevit.forms` window, and the `pick_file`, `pick_folder`, `save_file` and `ask_for_color` dialogs. Handlers added through `revit.events` are detached when the run ends; if that fails, the output says `Could not detach N event handler(s)`.
- Don't call `forms.alert`, `forms.open_dockable_panel` or `revit.selection.pick_*`. They are not refused, but they wait for a person or show a pane after the run ends. The guards stop library calls only, so don't reach the same effect with `uiapp.PostCommand` or an event handler of your own.
- `script.get_output()` returns a plain-text adapter. `print_md`, `print_table`, `print_code` and the other printing helpers write to the run's output, and window controls, progress and charts do nothing. `inject_*`, `on_message`, `post_message`, `save_contents` and `print_button` raise `AttributeError`.
- The runtime uses the Windows user's permissions. Revit rollback does not undo Python or .NET file, network, or process side effects.
- Timeouts are cooperative. Avoid unbounded loops and blocking calls. When `get_context` shows `agent.reckless: true` there is no timeout at all, and a script that never ends hangs Revit.

## Query example

```python
from pyrevit.api import DB

walls = DB.FilteredElementCollector(doc)
walls = walls.OfCategory(DB.BuiltInCategory.OST_Walls)
walls = walls.WhereElementIsNotElementType()
result = {"wall_count": walls.GetElementCount()}
```

## Modify example

```python
from pyrevit.api import DB

transaction = DB.Transaction(doc, "Set wall comments")
transaction.Start()
for element_id in uidoc.Selection.GetElementIds():
    wall = doc.GetElement(element_id)
    if wall and wall.Category.Id == DB.ElementId(DB.BuiltInCategory.OST_Walls):
        wall.get_Parameter(DB.BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS).Set("Checked")
transaction.Commit()
```

## Results and errors

- Set `result` to JSON-compatible data for structured query output.
- Print concise diagnostics. Large results are truncated in the immediate response.
- Fix `revit_busy`, `document_read_only`, `no_active_document`, `query_modified_model`, `transaction_left_open`, and `other_document_modified` before retrying.
- `AgentGuardError` says what was refused, for a dialog only its kind (`a pyrevit.forms file dialog`). Remove the call from the script; retrying it fails the same way.
- A modify run may change several documents in the session; each keeps its changes as one undo entry. On `partial_commit`, Revit kept some documents' changes but not others': `changes.other_documents` marks each `kept`, with `keep_error`. Redo only the part that wasn't kept.
- `transaction_rollback_failed` means Revit didn't finish rolling back a transaction the script left open. Read `decision`: on `rollback_incomplete`, ask the user to undo in Revit or close without saving before running again.
- `revit_busy` means the request was not run and will not run later: it is safe to send again once Revit is idle (a modal dialog such as the save reminder blocks every request until the user answers it). The error's `outcome` says what is known. When it is `unknown` (the connection broke after the request was sent), read the run with `get_run` using the error's `request_id` before sending it again.
- `run_hung` means the script is stuck past its `timeout_s` in a call the timeout can't interrupt (a long Revit API call, `Thread.Sleep`, a printer or window waiting for input). Revit stays busy until that call returns. Ask the user to check Revit, then read the run with `get_run` before sending anything that changes the model again.
