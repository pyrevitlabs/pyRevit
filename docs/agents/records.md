# Run records and the recorder

This page is for users who review what agents did and for agent authors who read records and recordings back.

## Run records

Every run is recorded under `%APPDATA%\pyRevit\agent\runs\<timestamp>-<run_id>\`:

- `script.py`: the submitted source
- `request.json`: title, reason, mode, engine and inputs, the session id and the title of the
  document the request names
- `response.json`: status, decision, changes, failures, dialogs, output and result, with the
  same session id and document, and the document's path. While a run waits
  for the user's approval it holds a provisional record with `status` `pending` and `decision`
  `awaiting_approval`, which the final record replaces. The provisional record carries the same
  session id and document title. A run folder that keeps it was interrupted at
  the prompt or before the final write (for example Revit exited), so its outcome is unknown: the user
  may have approved and the change committed. Check the model before repeating the run.
  If the client that sent the run disconnects while the prompt is up, the host makes a best-effort
  attempt to close the prompt as if the user had chosen No. If it finds the prompt within about two
  seconds, it rolls the run back and records `status` `rejected` with `decision`
  `discarded_caller_gone`. If the rollback fails, the record is `status` `error` with `decision`
  `rollback_incomplete` and changes may remain in the model: check the model, then have the user undo
  them in Revit or close the document without saving (see [Workshared models](approval.md#workshared-models)
  where Undo is unavailable). If the host does not find the prompt, it logs a
  warning and leaves the prompt open; the user can still approve it and the run then commits, and the
  open prompt keeps blocking other requests until it is answered. Check the model before sending the run
  again. Under policy `ask`, sending it again gets a new prompt. Only a disconnect counts: a client that
  stays connected but stops reading keeps the prompt up. A client that sends more than 16 lines or 32
  million characters while the prompt is up is treated as disconnected.
- `result.json`: present when the result's JSON was over 262,144 characters, the host's limit for keeping it in `response.json`. It is written to a temporary file and renamed into place, so it never holds part of a result.
- `exports\`: present when the run exported files into its `export_dir`

Every JSON record of a run says who sent it and when it arrived: `client` (the MCP client's
name, or `null` for `pyrevit agent run`), `os_user` (the Windows account Revit runs as),
`revit_user` (the Revit user name, `null` for a request refused before it started) and
`received_utc`. The final `response.json` of a run that started adds `started_utc` and
`finished_utc`; a provisional record has neither, and a `not_run` record adds `finished_utc`.
Times are ISO 8601 in UTC. `pyrevit agent runs` shows the client. `os_user` and `revit_user`
stay in the local records: `get_run`, `pyrevit agent run` and `pyrevit agent show` leave them
out, so they don't reach the agent's model provider.

For runs that start, `response.json` (and `get_run`) also carries `timings_ms`, the run's
wall-clock breakdown in milliseconds. Host phases, in order: `queue_wait` (request parsed to
Revit main thread),
`prepare`, `guard_arm`, `engine` (the whole script engine call), `changes`, `decide`,
`approval` (only when the user was asked), `guard_release` (rollback or assimilation),
`cleanup` and `outcome`, plus `total`. The `script.*` phases the runner reports (`setup`,
`compile`, `exec`, `result`, `rollback`, `cleanup`) are nested in `engine`, so `engine` minus their sum is
engine startup and runner import. The same breakdown is logged as a `[PERF] agent run` debug
line.

Run records, with their exported files, and `capture_view` images older than 14 days are
deleted whenever an agent host starts, for example when Revit starts, and again at most once a
day when a run is recorded. A run record's age is the last time its folder changed. Every Revit
instance, including per-launch sessions, shares this folder, so a host start or a later
recorded run, in the same Revit session or another one, can delete a record older than 14 days
even while the session that made it is still open.

## Recorder

An agent only sees a bug through what the user says afterwards. The recorder records what happens in Revit between two
explicit user actions, so the agent can read the sequence that led to a bug.

`pyrevit agent record` takes the actions `start`, `stop` and `status`, and `pyrevit agent recordings` lists recent recordings; their usage is in the [command reference](../cli/reference.md#agent). The options of `start` take numbers in these ranges, with these defaults: `--screenshot-interval` 0 to 3600 seconds, default 5 (`0` allows a screenshot at every opportunity until `--max-screenshots` is reached), `--max-screenshots` 0 to 100, default 20 (`0` takes none), `--max-events` 1 to 20000, default 5000, and `--max-duration` 1 to 14400 seconds, default 1800. All but the interval must be whole numbers. A value that is not a number or is outside its range is refused with the option's name.

A recording shows an agent what the user did in every open document, so starting one takes the
user's consent, apart from an [agent session](sessions.md#sessions-and-the-agent-panel), which lets agents
act in chosen documents:

- **Record** in the agent panel starts a recording with the default limits.
- `pyrevit agent record start`, the pipe's `recording_start`, starts nothing by itself. It
  leaves a request with its `--reason` and limits, which the user takes or declines in the panel,
  and answers at once with `requested: true`. `record status` shows the `pending_request` until
  the user answers, the `declined_request` after a decline, and the recording once it runs. A
  new request replaces the pending one.
- With `[agent] recording_start` set to `auto`, a start from the CLI or an agent begins
  recording at once; see [Configuration](configuration.md).
- Stopping a recording, its status and `get_recording` are open to the CLI and agents either way.
- No public pyRevit API starts a recording or makes recordings start automatically. The agent
  panel holds the only grant to start one, and a caller without it is refused with
  `recording_locked`. Like a session, this is a consent step, not a sandbox.

A recording made during an agent session carries that session's `session_id`, in its summary
and its first event. A session can start or end while a recording runs, so each `agent_run`
event names its own.

The user starts a recording, reproduces the problem and stops it. Then the agent calls
`get_recording` (with `recording_id`, `offset` and `limit` to page the timeline). There is no
always-on mode: nothing is captured outside a recording, and every hook is a no-op then. It needs
the agent host enabled, because the CLI reaches Revit through the same pipe.

Each event in `events.jsonl` has `seq`, `t_ms` (since the start), `time` and a `kind`:

| `kind` | Captured |
|---|---|
| `element_changes` | One per `DocumentChanged`: document, operation, transaction names, counts, and up to 25 each of added and modified elements (id, category, family and type name, location as point, curve endpoints or bounding box) and deleted ids. No parameter values |
| `command` | `start` and `end` of every pyRevit command or script, with result code and traceback |
| `output` | Text a command printed to its output window or console; consecutive writes are merged into one event, flushed at the next other event or when Revit is idle |
| `agent_run` | The outcome of each agent run (`run_query`, `run_modify`): its session id, document and title, status, decision, error with traceback, and its captured output. The `command` event of an agent run only brackets it, since agent scripts capture their own output and report failure here |
| `log` | Logger messages at info level and above that pyRevit shows, with logger name and level (`20` info, `30` warning, `40` error) |
| `mark` | Breadcrumbs from [`pyrevit.recorder.mark`](#extension-trace-api) |
| `view_activated`, `selection_changed` | View changes, and selection changes seen when Revit is idle (first 20 ids) |
| `dialog`, `failures` | Dialogs Revit showed (task dialog text, dialog id) and warnings or errors from transactions |
| `screenshot`, `screenshot_failed` | A PNG of the active view under `screenshots/`, referenced by relative path |

Decisions:

- **Native Revit commands** are visible only through their transaction names, plus dialogs, failures,
  view and selection changes. Revit has no event for an arbitrary command; journal parsing was left out.
- **Screenshots** trigger after a change and on a dialog, are taken on the next `Idling` (Revit can't
  export inside a transaction or a modal dialog, and `Idling` does not fire while a modal dialog is open, so a
  dialog's screenshot shows the view after it closes; the `dialog` event itself carries its text), and are limited by `--screenshot-interval` and
  `--max-screenshots`. Large models pay one view export per screenshot; `--no-screenshots` removes it. Locations are
  read for only the first 25 elements of each change, so there is no category filter yet.
- **Limits.** `--max-events` stops storing events beyond the cap and counts them in `dropped_events`; output and
  log text is cut at 4000 characters, and a `mark` payload over 16000 characters is replaced by a preview and its
  original length; events stop being stored at `--max-duration` even before the recording is stopped (the final `recording_stopped` event is always stored); a recording stops itself at the first Revit idle moment after `--max-duration` (until then `status` still reports it as recording), when the host
  stops or Revit closes.
- **Storage** is local plaintext under `%APPDATA%\pyRevit\agent\recordings\<timestamp>-<id>\`
  (`events.jsonl`, `recording.json`, `screenshots\`). Recordings older than 7 days, and all but
  the newest 20, are deleted when the host starts and at most once a day when a run is recorded; a recording another Revit is
  still writing is never deleted. The recorder uploads nothing itself; an
  agent reads a recording only through `get_recording`, and what that returns may be sent to the agent's model
  provider like any other tool result. Element names and screenshots can contain client data, so review a recording
  before sharing it.
- A recording that has no `recording.json` is reported as `recording` while Revit still holds it and as
  `incomplete` when it was interrupted by a crash; either way `get_recording` returns the events written.
  A page stops at about 200 KB: use `next_offset` to continue.

### Extension trace API

```python
from pyrevit import recorder

recorder.mark("my-extension", {"step": "placed sheets", "count": 12})
```

`recorder.mark(source, data)` adds a `mark` event with the JSON-serializable `data`. It does nothing
and never raises when no recording is active (`recorder.is_recording()` tells which). Without
it, the recorder still captures logger and console output.
