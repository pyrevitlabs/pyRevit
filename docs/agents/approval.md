# Approval and policy

This page is for users who decide what agents may change. The `policy` setting in [Configuration](configuration.md) chooses between `readonly`, `ask` and `auto`; under `ask` each modify run is kept or discarded in Revit, and Revit asks before an agent [creates or opens a document](tools.md#creating-and-opening-documents). Such a request asks you to confirm a looser policy first, as a modify run does.

## While a modify run waits for approval

!!! tip "Long approvals"

    A `run_modify` call waits until the user answers the prompt in Revit. The server
    sends progress notifications every 10 seconds while it waits. If your client still
    times out, raise its MCP tool timeout (Claude Code: the `MCP_TOOL_TIMEOUT`
    environment variable, in milliseconds).

!!! note "While the prompt is open"

    Revit's taskbar button flashes (`FlashWindowEx`) until the prompt closes, and it can
    also stop earlier when Revit comes to the front. The prompt holds Revit's main thread, so other
    ExternalEvent add-ins such as Routes wait until it is answered, and other agent requests wait
    or get `revit_busy`. For unattended automation, set `policy = auto`.
    Revit asks you to confirm `auto` on the first modify run, or request to create or open a
    document, after each launch, and again after any switch from `ask` to `auto`, so answer that before leaving Revit unattended.
    Unattended agents also need a session: start one before you leave, or set
    `[agent] session_start` to `auto` and answer its prompt when pyRevit loads.

## Workshared models

In a workshared model attached to a central model, changing or deleting an element the local
file doesn't own borrows it from the central model. Revit clears its undo history when that
happens, so the run can't be rolled back: not by a dry run, not by a query that changes the
model, and not by **No** at the approval prompt. The changes stay in the model and the
elements stay borrowed.

The host checks every rollback and reports such a run as `rollback_incomplete` with `status`
`error`, and the approval prompt warns about it when a run changed or deleted elements of
such a model.
To recover, close the model without saving or synchronizing it, which also
discards your other unsaved work, and relinquish the borrowed elements. To try a script
without that risk, run it on a copy opened with **Detach from Central**.

## Run document tab

The document captured at the start of a run has an amber pyRevit accent tab with black text throughout execution and the Keep/Discard prompt.
The tooltip reads `Agent: <run title>` during execution and `Agent: <run title> (awaiting approval)` during approval.
The highlight identifies the run document, not a document inspected by an earlier `get_context` request.
All tabs for the same native document identity are highlighted, even when document titles match.
The first successful paint remains visible for at least 1.5 seconds; consecutive runs on that document share the highlight without an intermediate restore.
Tab Coloring remains underneath the temporary overlay and resumes when it ends.

The `[agent] tab_highlight` setting turns the highlight on or off; see [Configuration](configuration.md).
Three consecutive visual failures disable highlighting until pyRevit is reloaded and produce one log entry without changing a run's outcome.

## Reckless mode

Reckless mode runs agent scripts the way a pyRevit button runs its script: compiled as
submitted, with no trace function. It is for users who accept the risks below in exchange
for speed. A script that loops or calls into Python many times can run many times faster
on IronPython, where every traced line or checked loop header costs several microseconds.

It is off by default. Turn it on with `pyrevit configs agent reckless enable` and off with `pyrevit configs agent reckless disable`, or set `reckless = true` under
`[agent]` in the pyRevit config; see [Configuration](configuration.md).

The host reads the setting at the start of each run, so a change applies to the next run
without reloading pyRevit. Turning it off applies at once. Turning it on applies only after
you confirm it in a Revit prompt before the next run of any mode, so a script that rewrites
the config doesn't make later runs reckless, and a config already set to `true` asks on the first run after Revit starts; No keeps it off until the setting is turned off
and on again or Revit restarts. A script that rewrites the config doesn't turn it on for its own run. A reckless run's
response, its `response.json` record and the compact MCP result carry `"reckless": true`,
and `get_context` reports `agent.reckless: true` while it is in force. An administrator can
pin the setting for every user of the machine; see [Admin lock](../teams/agent-admin-lock.md).

What a reckless run skips:

- The timeout. `timeout_s` is accepted but not enforced: no watchdog thread, no loop-header
  rewriting, no deadline checks, no `timeout` error, and no `run_hung`: a call that blocks
  keeps the caller waiting until it returns.
- Handler narrowing. Bare `except` and `except BaseException` stay as written.
- Transaction tracking. `.Start(` calls are not rewritten to record their transaction, and
  no `sys.settrace` function is installed, so transactions are not recorded while the
  script runs.

Risks:

- A runaway loop, or any script that never ends, blocks Revit until you end the Revit
  process from Task Manager. Unsaved work in every open document is lost.
- A transaction the script leaves open is still rolled back when it is held in a global
  variable, in a list or dict held in one, or in an attribute of an object held in one
  (such as `pyrevit.revit.Transaction`). A transaction left open inside a function,
  and not returned or stored globally, is not found, and Revit can crash later when that
  abandoned transaction is finalized.

What still applies: the `[agent] policy`, the approval prompt under `ask`, rollback of
queries and dry runs, rollback on any script error, the `transaction_left_open` check on the
active document, the document, save and dialog guards, and the run record.
