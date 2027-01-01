# Scripts for agents

This page is for agent authors: what a script sent through `run_query` or `run_modify` receives, what the host enforces, and which Python it runs on.

## Script contract

Scripts are Python, executed inside Revit by the regular pyRevit engines. The runner
injects `doc`, `uidoc`, `app`, `uiapp`, `DB` (`Autodesk.Revit.DB`), `UI`
(`Autodesk.Revit.UI`), `inputs` (the `inputs` argument as a dict) and `export_dir` (the
folder Revit exports from the run may write into, ending with a path separator so that
`ImageExportOptions.FilePath = export_dir` writes inside it; see the rules below). `doc` is
the document the request names, active or not; `uidoc` is set only when that document is the
active one, and is `None` otherwise. Assign `result` to return data. It is serialized to JSON:

- `ElementId` becomes an integer.
- `Element` becomes `{id, category, name, class}`.
- `XYZ` becomes `[x, y, z]`.
- .NET numbers become numbers, and collections become lists.
- `bytearray` values, and `bytes` on CPython and IronPython 3, become text, decoded as UTF-8. On
  IronPython 2.7 `bytes` is `str`, so a string result, or a string inside a dict, list, tuple,
  set or generator result, is decoded as UTF-8 when it is valid UTF-8 (`text.encode("utf-8")`
  and `open(path).read()` come back as text). IronPython 2.7 can't tell those bytes from text, so
  text that only uses characters below U+0100 and also happens to be valid UTF-8 is decoded
  too: `u"\u00d8\u00a0100"` (`Ø` and a non-breaking space) comes back as `u"\u0620100"`. Run
  scripts that return such text on CPython or IronPython 3. Dictionary keys must already be
  text or numbers, and two keys that decode to the same text fail the run.

Printed output is captured too. The host keeps at most 65,536 characters: longer output keeps its
start and its end, with a `[... middle of the output cut ...]` line between them and
`output_truncated: true`. The middle is dropped while the script prints. The MCP tools return at
most 8,192 bytes of it in UTF-8 inline, cut the same way; see
[Calls and results](tools.md#calls-and-results). The start counts every character ever written, so
`truncate(0)` or `seek` does not make room in it.

```python
walls = DB.FilteredElementCollector(doc).OfClass(DB.Wall).WhereElementIsNotElementType()
result = {"count": walls.GetElementCount()}
```

In `run_modify`, the script opens its own transactions:

```python
t = DB.Transaction(doc, "Set comments")
t.Start()
for element_id in uidoc.Selection.GetElementIds():
    doc.GetElement(element_id).get_Parameter(
        DB.BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS
    ).Set(inputs["text"])
t.Commit()
```

Rules the host enforces:

- A query that changes the model fails with `query_modified_model` and is rolled back.
- A run started from inside another run (through `AgentHost.HandleRequest`) is refused with
  `nested_run`, or with `nested_cpython` when a CPython run is started from a CPython script.
  `create_project`, `create_family` and `open_document` are refused with `nested_run` there too.
  A CPython script also can't start another CPython script while it runs, whether through
  `sessionmgr.execute_command`, a CPython event hook fired by the running script or a reload's
  startup scripts: the second script is refused, Revit shows no dialog and keeps running. A script
  started on behalf of the user gets a message in its output window; a hook or startup script gets
  a logged warning only. The refusal protects the running script's `sys.stdout`, `sys.argv` and
  `sys.path` from being replaced by the nested one, so such hooks are skipped. A reload started from
  a CPython command skips every CPython startup script while the command still returns `Succeeded`.
  Use IronPython, or start the script once the running one has finished.
- `run_modify` requires a document: the script's `doc`. It may also change the session's other
  documents. The approval prompt lists each changed document, isolates the changes in a view
  only when the run's document is the active one, and one answer keeps or discards them all.
  Kept, each document gets its changes as one undo entry. Revit can't keep several documents at
  once: if Revit refuses one, or doesn't report it committed, after others were kept, it is rolled back, the run fails with
  `partial_commit` and decision `partially_committed`, and `changes.other_documents` marks each
  document `kept` or not, with `keep_error`. A query or dry run rolls back every document.
- Documents a modify run created or opened (not linked, not open when the run started) stay
  open when the run is committed or changes nothing. They join the agent session as the agent's,
  are listed with their keys in `opened_documents`, and are closed without saving when the session
  ends. After a query, a dry run, or a run that fails or is discarded, the background ones (no
  view in Revit) are closed without saving and listed in `closed_documents`. The host blocks
  their save and save-as operations while a run is active.
  `get_context.open_documents` lists every open document and marks the background ones.
- While a run is active, the host cancels Revit operations exposed through cancellable save,
  save-as, synchronize-with-central, file-export (except exports into the run's `export_dir`,
  see the next rule), view-export and printing events. The response lists a cancelled
  operation in `blocked`. APIs that write files without raising one of these
  events, such as `ViewSchedule.Export`, shared parameter file edits and
  `TransmissionData.WriteTransmissionData`, are not blocked.
- A file export (`Document.Export`, `Document.ExportImage`) whose target is the run's
  `export_dir` or lies inside it is allowed in every mode, including queries and dry runs. The
  host creates that folder as `exports` in the run record before the script runs, lists the
  files left in it and its subfolders in the response's `exports`, and removes it when the run
  leaves it empty. The target is the path Revit reports for the export: a file, a file name
  prefix or a folder. It must be a fully qualified drive or UNC path; the host compares its
  final location, with links and short names resolved, against the folder as it was resolved
  before the script ran. Any other target, or one the host can't resolve, is cancelled, and its
  `blocked` entry carries the `path`. A background export, such as a PDF export with
  `PDFExportOptions.SetExportInBackground(true)` (Revit 2025 and later), is cancelled as
  `background_export` whatever its target, because Revit writes its files after the run ends,
  when the run can no longer report them; its entry adds `outside_export_dir: true` when the
  target is also outside `export_dir`, and the warning then names both fixes. Exported files
  are not rolled back. They are deleted with the run record by the cleanup that runs when an
  agent host starts and, at most once a day, when a run is recorded (see
  [Run records](records.md#run-records)): they last at least 14 days, and after that any host start or
  later recorded run, including one in another Revit instance, may delete them, so copy
  deliverables out. Only
  `Document.Export` and `Document.ExportImage` go through this check; the other APIs that
  write files, listed above, are not checked. This keeps a run's mistakes
  away from the user's files; it is not a sandbox, since the script can still write files by
  other means.
- A run in any mode that changes an open document outside the session is rolled back. When
  nothing else failed, it fails with `other_document_modified`. If a session is open, the run also pauses it
  (`paused_by_host`) until the user resumes it, whatever else failed. `changes.other_documents`
  lists what changed. A project the script opens
  or a family from a file during the run counts as one that was already open: changing it fails
  the run, it is rolled back, and the guard cancels save and save as while the run lasts, so
  the file on disk stays unchanged unless the script writes it by other means or an add-in saves it while Revit opens it. A family from `EditFamily` or a new document the script creates has no file yet;
  it is reported there with a `scope` statement and without a `rolled_back` field, doesn't fail
  the run, and isn't rolled back; it is discarded when closed. What an add-in or
  updater from before the run changes in a file while Revit opens it doesn't fail the run either, and is listed in `warnings`.
- When `blocked` isn't empty, `warnings` gains an `operation_blocked` entry
  naming each cancelled operation, and the target of a cancelled export, because the script
  itself only sees Revit's generic exception.
- A script error rolls back everything, and the traceback points at the script's own lines.
  Decorated functions, context-manager yields and rewritten exception handlers retain
  their original script line numbers, including on IronPython.
  When a Revit call throws, the message carries the underlying .NET exception and its
  inner exceptions (`[.NET: Autodesk.Revit.Exceptions.… <- …]`), not only the generic
  "A managed exception was thrown".
- When Revit rolls back one of the script's transactions because of an error-level
  failure, the run fails with `revit_failure`, even if the script itself didn't raise.
- When an exception reaches the main thread's WPF dispatcher unhandled, for example from a
  window's event handler or `Dispatcher.Invoke` with a priority, a modify or dry run fails
  with `handler_error`, even if the script itself didn't raise.
- A transaction left open fails the run with `transaction_left_open`, and the host rolls
  back the run's group right away. If Revit refuses that rollback, for example while an
  inner transaction is still open or pending, the error keeps its type, its message gains
  the reason, and the decision is `rollback_incomplete`. The host never holds or finishes
  the script's own transactions.
- A failure in the host itself reports `host_error` with decision `rolled_back`, or
  `not_run` when it failed before the script started (for example when Revit refused to start
  the run's transaction group, or the script engine failed to start), or
  `committed` when the change set had already been kept, or `rollback_incomplete` when the
  run's rollback failed, left the model different from before the run (an element the
  run deleted is still missing, or one it added is still there), or didn't undo every
  transaction the run committed, so its changes may remain in the active document; see
  [Workshared models](approval.md#workshared-models). A script engine that reports a failure (`engine_error`) before the
  script's first statement ran is `not_run` too.
- Every `rollback_incomplete` run, in any mode, carries `rollback_failure`: the exception
  Revit threw, the status it returned, or the check that found the changes still in
  the model. The MCP tools return it with the compact result.
- A script that runs past `timeout_s` (default 300 seconds, a finite number above 0, at
  most 3600) is stopped and fails with `timeout`. A watchdog thread flags the deadline, and
  the runner rewrites every loop header of the script (`for`, `while`, comprehensions) to
  check that flag on each iteration; only the header expressions change, so line numbers and
  tracebacks still match the submitted source. On CPython the watchdog also raises the
  timeout in the script thread. Modules imported from the run's `workspace` folder get the same rewrite
  through an import hook that exists only for the run (regular modules and
  packages that `sys.path` order resolves to the workspace; namespace packages are not rewritten). Library code the script calls
  (pyrevitlib, rpw) runs unguarded at full speed, so on IronPython a long loop inside such a
  call is only stopped once the call returns. A single blocking call, such as a long Revit API call,
  `time.sleep`, .NET `Thread.Sleep`, or a printer or window waiting for input, can't be
  interrupted on any engine; the run fails with `timeout` once it returns, and returns no
  `result`. When that call was the script's last, or the limit passed while the runner was
  converting `result`, the error carries no traceback and gives the same message for both cases:
  the run was inside a call that could not be interrupted. If such a call is still
  blocking 30 seconds after the deadline, the request fails with `run_hung` (outcome
  `unknown`, plus the run's `run_id` and `request_id`) so the caller stops waiting. The run
  itself keeps Revit busy until the call returns, then ends and is recorded as usual with
  that `timeout`, so look it up with `get_run` before sending it again; meanwhile later
  requests fail with `revit_busy`, and the message says an earlier run is stuck past its
  time limit. Time spent waiting for approval doesn't count.
- The runner compiles the script with every bare `except` and `except BaseException`
  (also spelled as an attribute, such as `except builtins.BaseException`) narrowed to
  `except Exception`, so a script that doesn't go out of its way doesn't swallow its own timeout or
  catch `KeyboardInterrupt` or `SystemExit` that way. If a handler can't be rewritten in the
  source, the run compiles the narrowed syntax tree instead, at the cost of line numbers,
  rather than keep the broad handler. A script that suppresses the timeout some
  other way, such as through an alias, `except tuple(...)`, a library's bare `except`, or
  `sys.settrace(None)`, is stopped again at its next loop header. On
  CPython 3.12 and later, a run still going a second after its deadline is also stopped at
  the end of every loop iteration it reaches, which covers `async for` loops and code
  compiled at run time.
- To roll back a transaction the script leaves open, the runner rewrites every
  `<expr>.Start(...)` call in the script to `__agent_start__(<expr>).Start(...)`, which
  records the object if it is a Revit transaction before starting it. That finds a
  transaction however it was created or named, in a helper, after its variable is rebound,
  or when a timeout stops the script, so scripts that open transactions run at full speed.
  Only the object expression is wrapped, so line numbers still match the submitted source.
  The runner falls back to tracing the script's own frames line by line when the rewrite
  can't see every start: the run uses a `workspace`, compiles code at run time, or reaches
  `Start` another way (`getattr(t, "Start")`, `start = t.Start`). Other runs have no trace
  function, which on IronPython makes them many times faster, but also means nothing checks
  the deadline outside loop headers: a callback passed to `map`, `filter` or `sorted` over
  an endless iterable is not stopped on IronPython. Unbounded recursion ends in a
  `RecursionError`; see [Deep recursion on IronPython](../agent-runtime-guard.md#deep-recursion-on-ironpython). A
  transaction a library function starts and returns to the script is only found if the
  script still holds it in a global when the run ends.
- Tracebacks of errors and timeouts show the script's frames and the library code it
  called, never the runner's own frames, so a timeout points at the script line that was
  running.
- Code the script compiles at run time (`exec`, `eval`, `execfile`, the `compile`
  builtin) can't have its loops rewritten, and neither can a loop inside an f-string on
  IronPython 3.4, which reads the whole f-string as one token. On IronPython such a run
  falls back to checking the deadline on every line of every frame, which is slower but
  still stops it, unless that code catches the timeout in its own loop, or the script
  removes that check with `sys.settrace(None)` first. Importing such a module from the
  `workspace` turns that check on for the rest of the run. `async for` loops are not
  rewritten either; only CPython can run them, and it stops them as described above.
- Threads the script starts are not stopped. They keep running after the run returns, with
  no timeout, outside the guard (see the limits under [The guarded run](../agent-runtime-guard.md#the-guarded-run)).
- Revit dialogs are closed automatically and reported in `dialogs`. Warnings are removed
  and reported in `failures`, and errors roll back the failing transaction.
- The guard cancels save, save as and synchronize for the run's documents while the run lasts.
  It is not a sandbox: a script can leave code behind that acts after the run.
  Closing is blocked for documents open when the run started.
  The script may close documents it creates or opens during the run.

The timeout, loop rewriting, handler narrowing, start recording and transaction tracing
above are skipped when [reckless mode](approval.md#reckless-mode) is on. Every other rule in this
section still applies.

### Library calls refused or adapted during a run

While a run executes its script, `pyrevit.agent.run_active()` is true. The runner sets it when the run
starts and clears it on every path out of the run, errors included, because engines are reused. Every
guard below checks it, so regular pyRevit scripts and buttons behave as before.

- `HOST_APP.post_command` and `revit.post_command` raise `AgentGuardError` in every run, whatever its
  mode or policy. A posted command would run after the run ended, outside rollback and approval.
- `revit.events.execute_in_revit_context` raises `AgentGuardError` for the same reason.
- A handler subscribed through `revit.events.add_handler`, `register_handler`, `handle` or
  `replace_handler` is recorded in a run ledger and detached when the run ends, and the registry
  entry or slot that held it is dropped too, unless a newer handler replaced it. Tracking follows the
  run, not the caller: a handler an extension registers while the run is active, for example after a
  pyRevit reload the script caused, is detached too.
- A `pyrevit.forms` window (`Show` or `ShowDialog` of any `WPFWindow`) and the `pick_file`,
  `pick_folder`, `save_file` and `ask_for_color` dialogs raise `AgentGuardError` at once, naming the
  guard and telling the agent not to use `pyrevit.forms`, instead of waiting until `run_hung`. The
  file and color dialogs are guarded directly in `pyrevit.forms.native`, each with its own refusal.
  `forms.alert` (a task dialog, closed by the dialog capture), `revit.selection.pick_*` and dockable
  panes are not guarded.
- `script.get_output()` and `output.get_output()` return a plain-text adapter. The printing helpers
  (`print_md`, `print_html`, `print_code`, `print_table`, `print_html_table`, `print_image`,
  `insert_divider`, `linkify`, `log_*`) write to the captured output or return text; window controls,
  progress and `make_*chart` do nothing. Members that need a real window (`inject_*`, `add_style`,
  `on_message`, `post_message`, `save_contents`, `print_button`) and any other attribute raise
  `AttributeError` instead of reaching the real output window.

Every refusal is an `AgentGuardError` whose message says what was refused, why, and what to do instead.
Runs nest only as a depth count: an inner run that ends leaves the outer run's flag and handler ledger
in place.

These guards stop library calls, not .NET calls. A direct `uiapp.PostCommand(...)`, a handler attached
straight to a Revit event (`uiapp.Idling += handler`) or any other direct .NET call is invisible to them.
Posting a command directly inside a run is not supported: nothing in the run waits for it, rolls it back or
asks for its approval.
`run_active()` is state of the engine's module, so a thread the script leaves running is not guarded once
the run has ended.

The names a run should avoid are listed in `pyrevitlib/pyrevit/agent/unsafe_symbols.json`: a qualified
name, a `tier` and the `warning` text, which only lives there. The tier says what the code does:

| Tier | Behavior in an agent run |
|---|---|
| `deny` | Refused with `AgentGuardError`: `post_command`, `execute_in_revit_context`, the `pyrevit.forms` windows and dialogs. |
| `managed` | Allowed, but recorded and detached when the run ends: the `revit.events` handler registration functions. |
| `warn` | Lookup flag only, no runtime guard: process, network, file and credential helpers, `forms.alert` and `selection.pick_element`. |

`lookup_pyrevit_api` reads the file from the same library root as the index, so it flags a symbol the
index does not list, such as `kill_tasks`. A query that matches indexed symbols reports only their own
tier. The list is a hint for the agent, not enforcement. `dev/tests/python/library/test_unsafe_symbols.py`
fails when an entry no longer resolves to a symbol in the source, or when its tier does not match the
guard calls in that code.

The MCP server's instructions teach agents these conventions, plus units (internal
feet) and `ElementId.Value` on Revit 2024+.

## Which Python runs the script

Agents must not guess the language level. `get_context.scripting` reports it:

```json
"scripting": {
  "default_engine": "ironpython",
  "default_python": "3.4.2",
  "default_syntax": "Python 3.4 syntax plus f-strings, ...",
  "engines": {
    "ironpython": {"available": true, "implementation": "IronPython", "python": "3.4.2", "syntax": "..."},
    "cpython":    {"available": true, "implementation": "CPython",    "python": "3.12.3", "syntax": "..."}
  }
}
```

The IronPython entry follows the attached engine (IronPython 2.7.12 or 3.4.2). Scripts
run on `default_engine` (the `[agent] engine` setting) unless a run passes `engine`. Every
run response carries an `engine` field with the interpreter's own `sys.version`, which
confirms what actually executed.

`available` means a run on that engine can start. CPython loads its engine DLL from the
clone attached to the Revit version or, in a session pyRevit isn't attached to, from the
clone the session was loaded from. When that clone has no CPython engine, CPython is
`available: false` with an `unavailable_reason`, and a run that asks for it fails with
`engine_unavailable` before any code runs. `get_context.pyrevit`
reports `attached`, and `clone` and the IronPython `python` are null when the session
doesn't know them, instead of `Unknown` or `0`.

`pyrevitlib/` loads live from the clone's working tree, but the runtime DLLs only change on a rebuild.
`get_context.pyrevit.bin_commit` is the commit the binaries were built from. When it differs from
`commit`, `bin_stale: true` and a `bin_hint` ask for a rebuild (`dotnet run -c Release -- ci`), and
`pyrevit agent status` shows the same fields. Nothing is flagged when the clone's commit is unknown.
The instance record is written when the session starts, so `pyrevit agent status` asks the live host
for `commit`, `bin_commit` and `bin_stale` when it pings it, and a checkout with Revit open shows up at
once. A host that cannot be reached, or an older one that does not send them, falls back to the startup values.

Syntax measured in Revit on IronPython 3.4.2:

| Syntax | IronPython 3.4.2 |
|---|---|
| f-strings, variable annotations, keyword-only arguments, `*`/`**` unpacking in literals | supported |
| walrus `:=`, `async`/`await`, `1_000` numeric literals, positional-only `/`, `match` | SyntaxError |

IronPython 2.7.12 is Python 2.7 syntax. CPython 3.12 supports everything, but reaches the
Revit API through pythonnet, and pyrevitlib features built for IronPython may be limited.
