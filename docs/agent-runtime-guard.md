# The guarded run and known limits

This page is for contributors who change how a run is guarded. The surrounding design is on [Agent runtime design](agent-runtime.md).

## The guarded run

Every run executes in one ExternalEvent callback on the Revit main thread:

1. **Arm guards** (only while the run is active):
    - `DocumentSynchronizingWithCentral`, `DocumentSaving` and `DocumentSavingAs` are cancelled for documents open when the run started and for documents the script creates or opens during the run, when Revit marks the event cancellable.
      `DocumentClosing` is cancelled only for documents open when the run started.
      The script may close documents it creates or opens during the run; save is cancelled while the run lasts.
      An add-in can still save a file in its own `DocumentOpened` handler, which runs before the guard's.
      After the guard is disposed, a committed or unchanged modify run's documents join the session; after any other run, the host closes the ones still open in the background without saving, and documents with an open view are left open.
    - `DialogBoxShowing` is captured and dismissed.
    - An exception that reaches the main thread's WPF dispatcher unhandled is handled and reported in
      `warnings`. A modify or dry run then fails with `handler_error` and is rolled back, unless
      it already failed for another reason. A window's `Closed` handler that calls a refused library function raises one when
      the script closes the window, and unhandled it would end the Revit process. The rest of that
      handler doesn't run.
    - `FailuresProcessing` warnings are recorded and deleted, and errors roll back the
      failing transaction, in every non-linked document. A failure in a family or a new
      document fails the run with `revit_failure` instead of raising a dialog.
    - `DocumentChanged` collects added, modified and deleted ids, per document.
2. **`TransactionGroup.Start("Agent: <title>")`** on the active document if it is writable, and on every other open, editable, non-linked document that has no transaction already open.
   Documents the script creates or opens during the run get no rollback group.
   Changes to documents opened from disk are discarded when they are closed without saving, not by rolling back a group.
3. **Run the script.** Its own transactions nest inside the group.
4. **Decide:**
    - **any mode**, a document outside the session that was open at the start, or one opened from disk during the run, changed: roll back every group.
      The run fails with `other_document_modified` if the script completed successfully and left no transaction open.
      Changes in a file that are recorded before the guard's `DocumentOpened` handler runs for it come from an add-in or updater from before the run. They are listed in `warnings` and don't count.
      Only the groups of the run's document and of the session's other documents are ever assimilated.
    - **query**: always roll back. A recorded change becomes a `query_modified_model` error.
    - **dry_run**: roll back and return the change set.
    - **modify** with policy `readonly`: the policy is read before the script and again here,
      and the stricter value (`readonly`, then `ask`, then `auto`) decides. A run queued before
      the switch to `readonly` rolls back with `policy_readonly` instead of committing, and a
      script that rewrites the policy doesn't loosen it for its own run, nor, without the user
      confirming it in Revit, for later runs.
    - **modify** with policy `auto`: `Assimilate()` straight away. The response says
      `approval: auto`.
    - **modify** with policy `ask`: while the group is still open, select and temporarily
      isolate the changed elements, and show the approval prompt. The isolation is switched off
      again inside the group before deciding. Keep → `Assimilate()`, one undo entry in each changed document.
      Discard → `RollBack()`.
5. **Disarm guards** and write the run record.

The approval must happen inside the same callback, because Revit won't keep a
transaction group open after the callback returns. The benefit is that the human
approves inside Revit, and no agent tool can approve a run.

Honest limits:

- Rollback protects the model, not the file system or the network. There is no sandbox;
  `readonly` means query-only model access, not restricted Python execution.
- The guard covers the run itself, not code the run leaves behind. A script has the live
  Revit API, so it can subscribe to a Revit event such as `Idling`, or start a thread, that
  changes the model or answers the approval prompt after the guard has ended. Those changes
  are neither approved nor recorded. Approval and `readonly` stop an agent's mistakes, not a
  hostile script: connect only agents you trust, and don't feed them untrusted content.
- Sessions and the recorder's consent are consent steps, not isolation: what they enforce and what they leave open is on [Sessions and the agent panel](agents/sessions.md#sessions-and-the-agent-panel). A call left behind by a run can't start or resume a session through pyRevit's API. It can still invoke the panel's commands, which carry the panel's grant. Code that reaches pyRevit's non-public state through reflection can also write that state directly.
- Script engines are reused between runs. Whatever a run changes in the interpreter, such as
  `sys.modules`, patched pyRevit functions, builtins or environment variables, stays for later
  runs, and on CPython also for the user's CPython buttons, which share the one interpreter.
  Rolling back the model doesn't undo it.
- Revit runs one agent request at a time. While one session's run is executing, which can
  last until its `timeout_s` (plus 30 seconds before a stuck run fails with `run_hung`), a
  second request connects at once, waits up to its `start_timeout_s` (30 seconds by default)
  and then gets `revit_busy` (`not_run`), which says how long an earlier request has run. A call
  whose client cancelled it or stopped waiting keeps running too, except a modify run waiting at the approval prompt whose client disconnected, which the host makes a
  best-effort attempt to discard; if the prompt is not found it stays open and the run can still commit
  and block other requests. A modify run whose client disconnects while Revit asks to confirm a looser policy is
  refused as `not_run`, and a request to create or open a document is dropped too when its client
  disconnects before the user approves it. Four connections can be open at once; a fifth client waits for one to
  close, up to the CLI's 10-second connect timeout. Keep runs short, and run one agent per Revit.
- ExternalEvents only fire while Revit is idle, so a busy Revit returns `revit_busy`
  after 30 seconds. The error names Revit's open windows and whether an earlier agent
  request is still running, and says it may be waiting on a window only when one is open.
  A modal dialog Revit shows while idle, such as the save reminder, isn't part of any run and
  blocks every request until the user answers it.
  `get_context` doesn't wait the full timeout for that: once Revit's main window is disabled by a
  modal dialog and the request has not started for about 1.5 seconds, it answers `revit_busy`, says
  that a modal dialog is open and names the open windows. This also covers a dialog that has no
  owner window, such as an add-in window shown with `set_owner=False`.
  The refused request is discarded and never runs after the dialog closes; see
  [What became of a request that got no answer](agent-runtime.md#what-became-of-a-request-that-got-no-answer).
- A rollback must not touch committed work, but rolling back a dry run once undid the
  previous committed run as well (that run used `StairsEditScope`; Revit's journal logged
  `UndoElement::simplify PROBLEMS`). The host remembers a sample of the elements each
  committed run created and checks them after every rollback and before every run; a
  loss comes back as `warnings` in the run result.
- A rollback can report success and still leave the model changed. In a
  [workshared model](agents/approval.md#workshared-models), borrowing an element while the
  script's transaction commits flushes Revit's undo stack under the run's open group, whose
  `RollBack()` then still returns `RolledBack`.
  After every rollback the
  host therefore checks the run's change set against the model: an element the run deleted
  that is still missing, or one it added that is still there, makes the run
  `rollback_incomplete` with `status: error`, for dry runs and queries too, also when the
  group had already ended before the rollback was requested. Elements the run created
  itself don't count as deleted: loading a family creates elements Revit never reports as
  added, and overwriting the family later reports them as deleted. When the run reported
  an added element, only deleted ids up to the highest id left in the model after the
  rollback count as elements that existed before the run; a run that reported none counts
  every missing deleted element.
- The element check can't see a modification, so in a model attached to a central the host
  commits one unused `DataStorage` element at the start of the run, inside the run's group, in
  every such document it tracks. A flushed undo stack leaves the earlier transactions in place,
  that element included, so one still in the model after the rollback makes the run
  `rollback_incomplete`. The check does not depend on transaction names, so assimilated groups
  can neither hide a leftover modification nor raise a false alarm. A kept run deletes the
  element before the group is assimilated, and the element is never reported as a change. In a
  `rollback_incomplete` run it stays in the model with the other changes. When
  Revit refuses to create it, the run goes on without this check and the response warns that the
  rollback was not verified, and a script that lists all
  `DataStorage` elements of an attached model sees it while the run is active.
- Revit regeneration inflates change sets: two new walls can report 100+ modified
  elements (rooms, tags, paths of travel, schedules). The MCP tools therefore return only
  counts, categories and the first 20 added, modified and deleted elements; the longer
  sample is in `get_run`.

## Decisions and known limits

Choices made on purpose, with the reason, so they aren't reopened as bugs:

- **Leftover documents.** After a run the host closes, without saving, every background
  document that wasn't open when the run started. A viewless document another add-in opened
  during the run (for example from its own `DocumentOpened` handler) is closed too: its handler
  runs inside the script's own API call, so Revit gives no way to tell who opened it.
- **`deleted_ids` carries ids only.** The change set is described while the run's group is still
  open, when deleted elements no longer exist, so their category, name and class can't be read.
  Only a run that rolls back could describe them, after the rollback.
- **Traced runs are slower.** When the `__agent_start__` rewrite can't prove it wraps every
  `Start` call, the runner traces the script to find open transactions and checks the attributes
  of every local on every traced line. Measured on IronPython 2.7: 1.6 times slower with
  empty objects, 3.7 times with 40 attributes (100,000 iterations: 13.6 s against 3.7 s). A
  per-object cache would miss a transaction stored on an object after it was first seen, so the
  cost is accepted.
- **Screen-capture overlays.** `screen` mode ignores windows that are both layered and transparent
  to input (`WS_EX_LAYERED | WS_EX_TRANSPARENT`), such as the GeForce overlay, which span the
  screen and draw little. Such a window that draws opaque content over the view ends up in the
  image. The check keeps a capture from showing another application's window by mistake; it isn't
  a privacy boundary, and `GetLayeredWindowAttributes` reports nothing for an overlay drawn with
  per-pixel alpha (`UpdateLayeredWindow`), so there is no cheap way to tell how much it covers.
- **Host error details reach the agent.** The client passes every `error.data` field the host
  sets (such as `run_dir`) through to MCP results. The host only puts fields there that it wrote for
  the agent, and the agent runs as the same user on the same machine.
- **Dialogs during requests.** Every request that runs on Revit's main thread dismisses each dialog
  Revit raises through `DialogBoxShowing` while it runs, including a prompt another add-in shows
  in reaction to it (for example to a view `zoom` opens), and lists it in `dialogs`. Requests other
  than `run` install no `IFailuresPreprocessor`; their transactions only change temporary view
  state or are rolled back.
- **Run-tab highlight flush.** The highlight paints the document tab and then flushes rendering
  with a nested `Dispatcher.Invoke` at `Render` priority, so the tab shows while the run blocks
  Revit's main thread. That nested frame also runs every dispatcher item queued at `Normal`,
  `DataBind` or `Render` priority, for example another add-in's `BeginInvoke`, inside the run's
  external event handler (checked with a plain WPF dispatcher: the queued items ran before the
  flush returned, a `Background` item after it). Kept: WPF has no public way to render without
  pumping the queue, and without the flush the highlight would only appear once the run is over.
  The flush when the run asks for approval happens while its transaction group is open, but the
  approval `MessageBox` that follows runs a modal loop that processes the same queue; the flush
  when the run starts happens before its transaction group exists.
- **Shared agent storage.** Per-launch sessions keep their instance and run records in the shared
  `%APPDATA%\pyRevit\agent` folder, so clients find every session; see
  [Running several clones side by side](dev-guide.md#running-several-clones-at-the-same-time).
- **Library guards are not a sandbox.** They refuse specific pyrevitlib calls while a run is active
  (see [Script contract](agents/scripts.md#script-contract)); code that reaches the same effect through .NET is not
  affected.
- **Uninterruptible calls.** A single blocking call can't be stopped on any engine; `run_hung`
  releases the caller. See the timeout rules in [Script contract](agents/scripts.md#script-contract).
- **`null` tool arguments.** A `null` argument is `invalid_params` unless the
  property's schema lists `null`; see
  [What became of a request that got no answer](agent-runtime.md#what-became-of-a-request-that-got-no-answer).
- **Built-in automation input types.** The hand-wired operations in
  `PyRevitAutomationOperations` declare their inputs the way markers do (`"value: scalar"`,
  `"name: string"`), and one set of rules lists and checks both. Only
  `pyrevit.elements.by-category` keeps a JSON-schema `array` input and its own C# check, because
  no marker type describes a bounded list of category names. The unit parsers
  (`pyrevit.units.parse-length`, `pyrevit.units.parse-slope`) follow the `scalar` rule: a boolean
  is refused, as is an integer beyond Int64. Their errors read like those of marked operations,
  for example `'inputs.value' is required.` and `'inputs' accepts only value (got extra).`
- **Runner reload check in C#.** The few lines that drop a stale `pyrevit.agent._runner` before
  importing it are a string in `AgentScriptRunner`, because they decide whether the runner module
  itself is current; moved into a Python module, that module would need the same check.

## Engine warm-up

Agent runs reuse one cached engine per session load, so only the first run starts the engine,
imports `pyrevit.agent._runner` and runs the runner's code for the first time, which costs
two to three seconds on IronPython. The host does that work ahead of time, once per session
load, when an agent first makes contact: after the pipe handles the first request of the
load (`ping`, `get_context` or any other method), it queues the warm-up on the Revit main
thread, where it runs when Revit is next idle. A session whose agent never connects pays
nothing.

The warm-up uses the same engine cache key and flags as a real run, and calls
`_runner.warm_up()`, which passes a small fixed script through the real `run()` against a
stand-in context with no Revit application: setup, source rewriting, compilation, loop
guards, the watchdog, execution, transaction recording, result serialization and the
rollback scan all run once. It reads no document, starts no transaction, writes no run
record and shows no output. Its two-line entry script goes to a file of the Revit process's
own, `%APPDATA%\pyRevit\agent\engine_warmup.<pid>.py`, which is deleted after it ran, so
Revit sessions warming at the same time never share it. A `run` request never queues it: a
run that executes starts the engine anyway, and one refused before it executes leaves the
next request to warm. The
warm-up is skipped when the engine is already cached, when the agent is off, and when
`default_engine` is not IronPython. A request during which pyRevit reloads, such as a
`run` that reloads it, counts for the old load, so the new load warms on its own first
request. Requests made in-process through `AgentHost.HandleRequest` don't trigger it. The
warm-up reports to the debug log only, as a `[PERF] agent engine warm-up` line with the
script's exit code, or as `Agent engine warm-up failed`, and never affects the host.

A request that arrives while the warm-up runs waits for it, as it would for a run. A run
sent right after the first `ping` therefore takes about 0.1 to 0.4 s longer than a cold first
run would have, because it waits for the whole warm-up, which does a little more than a run
needs. This is accepted: a run sent after the warm-up finishes starts in tens of
milliseconds instead of two to three seconds.

CPython is not warmed: pythonnet's first initialize is heavy, scans every loaded assembly and
keeps the interpreter up for the rest of the process, so the first CPython run still pays for
it. A run that asks for an engine other than the default also starts cold.

## Deep recursion on IronPython

Scripts run on Revit's main thread, whose stack is 1 MB. Unbounded recursion stops at the
engine's limit of 1000 calls with `RecursionError` (`RuntimeError` on IronPython 2.7) like
any other script error, and an exception raised deep in a call chain is caught as usual.

Upstream IronPython rethrows an exception once per Python frame from inside a `catch` block,
which on .NET holds about 12 KB of stack per frame until the exception is caught, so an
exception raised about 100 calls deep crashed Revit. It also stopped checking the recursion
limit in a function that had raised more than 20 times. pyRevit ships both engines with
fixes for this:

- IronPython 2.7.12 is built from the `dev/modules` forks.
- IronPython 3.4.2 uses patched `IronPython.dll` and `Microsoft.Dynamic.dll` drop-ins with
  the upstream version and identity; see `dev/libs/IronPython/IPY342/README.md` for their
  sources.

The fixes have not been released upstream, so other hosts running IronPython still crash.

A script cannot raise the limit past 1000 either; see
[Recursion limit](build-extensions/scripting/ironpython.md#recursion-limit).

A trace function makes every IronPython frame larger. While the runner traces a script (it
uses a `workspace`, compiles code at run time, or reaches `Start` other than by a direct
call; see [Script contract](agents/scripts.md#script-contract)), an IronPython run's recursion limit is 500
instead of 1000, because frames with several `with` or `try` blocks overflow Revit's stack
between 750 and 900 calls when traced. A script that raises its limit is put back to 500 on
its next call, and the previous limit is restored when the script ends. CPython runs keep
their limit. The cap lives in the runner's trace function, so a script that removes it with
`sys.settrace(None)` and then raises its own limit is no longer held at 500; handler-dense
recursion past about 750 calls can then still crash Revit.
