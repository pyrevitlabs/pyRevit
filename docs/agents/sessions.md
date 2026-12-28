# Sessions and the agent panel

This page is for users who start agent sessions and for agent authors who handle the refusals listed below.

The **pyRevit Agent** panel is a dockable pane where the user decides when agents may work.
Open it with **pyRevit → Agent Panel**. The button is hidden while the agent host is
disabled. Revit shows the panel only while a document is open, so the button is unavailable until you
open one.

The top of the panel shows the session state, the buttons that act on the session, and what
needs you: a request for a session or a recording, why a session is paused, what a waiting
request is held up by (the approval prompt or a Revit dialog), and **Stop recording** while a
recording runs. **Details** shows the session's documents, **Record**, the policy, the MCP
client that called last, the last request and what a session allows. Below are the
[terminal](#terminal) buttons and the activity and changes tabs.

- **Start** starts a session on the documents ticked under *Documents agents may work in*.
  The list shows while more than one document is open, and under **Details**. The active
  document is ticked until you tick another. Documents with no window, such as a
  family an agent opened, aren't offered. Only a click in the panel starts or resumes a session.
  Agents and the CLI can only ask for one, pause it, or end it.
- *In the session*, under **Details**, lists the session's documents. **Remove** takes one out while another
  remains; documents an agent opened are marked and have **Close** instead, which closes the
  document without saving. *Other open documents* lists the rest, each with **Add**. The
  session keeps its id and state, and the agent's next response reports a document that joined
  or left in `since_last_call`.
- **Pause** and **Resume** stop and restart model requests. A request already waiting for
  Revit is refused when Revit picks it up.
- **End** ends the session. Closing the session's last document ends it too; closing one of
  several takes only that one out. Documents an agent's modify run opened, such as a family from
  `EditFamily`, are part of the session and are closed without saving when it ends. Revit can't
  close the active document, so one of them that is active stays open and unsaved: the activity
  log says so in red, and the user closes it.
- Closing the panel pauses a session the user started. Reopening the panel shows why, and only
  the user resumes it.

With `[agent] session_start` set to `auto`, the session starts with the first model request and
each document opened or created after that joins it. The panel shows the
activity as usual, without **Start**, **Add** or **End**: **Pause** is how to stop agents, and
closing the panel doesn't pause. Agents and the CLI can't end the session either. It ends when
its last document closes, and the next request starts another. [Configuration](configuration.md)
says how the setting takes effect.

A session is the user's consent, not a sandbox. What pyRevit enforces:

- A request is refused unless the document it names is in an active session.
- A run that changes an open document outside the session has those changes undone, and the
  session is paused.
- No public pyRevit API starts or resumes a session, adds a document to one, or makes
  sessions start automatically. The agent panel holds the only grant for those actions, the
  session's own state machine refuses a caller without it, and `auto` needs the confirmation
  described in [Configuration](configuration.md).
- The activity log shows every resume, and a red entry when something other than the panel
  tried to start or resume a session, add a document or start a recording and was refused
  (at most one entry a minute for each of the four). A resume you didn't click is a sign that
  code in Revit acted for you.

What it does not enforce: a script runs inside Revit with the full Revit API, so it can read
documents outside the session, and it can leave code behind that acts after the run, as the
limits under [The guarded run](../agent-runtime-guard.md#the-guarded-run) describe. Code left behind can invoke the
panel's commands, which carry the panel's grant and have no caller check: a session you paused can be
resumed without a click, which the log shows as a resume. Code that goes out of its way to reach
pyRevit's non-public state through reflection can also write the session's state directly and leave no
entry at all. Connect only agents you trust.

While a document outside the session, or none, is active, the panel says so, and `get_context`
names an active document outside the session without its view, selection or levels. Agents still work in the session's
documents by their keys; only `show_elements` and `capture_view` need the
document to be active, and get `wrong_document` until the user switches to it.

**Record**, under **Details**, starts a [recording](records.md#recorder) and **Stop recording** ends it, with or without a
session. A start the CLI or an agent asked for shows as a request with its reason and limits,
to record or decline. A recording carries on when the panel is closed, and stops by itself at
its time limit.

The activity log lists
the latest 200 requests of this Revit session, grouped by session: title and reason, outcome,
changes by category, elements to click and select, for runs the script, output, exported
files, errors and engine, and for captures a thumbnail of the image, which opens in the
default image viewer when clicked. A run whose changes pyRevit couldn't undo, and one it
discarded because the agent that sent it had disconnected, say so in the row. Between requests the log marks a document added to the session, taken out or left open, each resume of the session, and each refused attempt to give agents access from outside the panel. Lookups (`get_context`, `lookup_revit_api`) are hidden unless **Show lookups** is
on. The log lives in memory; run records stay on disk.

The **Changes** tab, next to the activity log, lists what changed in each document that has
been in a session, since the document joined or was last saved or synchronized. It shows one
net result per element: added, modified or deleted, with its name, type, level and whether the
agent, you or both changed it. Views, sheets, schedules, and families and types are grouped
first, then one group per category. An element added and then deleted drops out, and undo and
redo update the list. **All**, **Agent** and **You** filter by who made the change. Clicking
the row of an element that still exists opens the view or selects the element; its document
has to be the active one. A group lists its first 100 elements and counts the rest.

*Also changed by Revit* holds what pyRevit takes for a side effect, such as walls joined to a
new one, or a room or tag that followed another change, and the counts at the top leave it out.
Revit doesn't say which element a change was meant for, so an element edited in the same
transaction that adds or deletes others can be listed there too.

A document stays listed after it leaves the session, until it is closed. Dry runs and discarded
runs that were rolled back, and changes that reloading the latest central model brings in,
aren't listed. The list
lives in memory and is lost when Revit closes.

## Terminal

The panel can run a command-line agent beside the model. **PowerShell** starts Windows
PowerShell in the panel. Each entry of [`terminal_commands`](configuration.md) adds a button
that starts PowerShell and runs that command, such as your coding agent's CLI. Nothing starts
until you click a button. Install the CLI and sign in to it as in any terminal: pyRevit stores
no credentials, and the command gets Revit's environment, including its `PATH`.

The terminal itself gives no access to the model. An agent in it reaches Revit through the
[pyRevit MCP server](get-started.md) or `pyrevit agent`, under the same session and policy
as any other client.

- The command starts in the folder that [`terminal_folder`](configuration.md) names, so the
  agent's project files, such as its instructions, can live there.
- To keep instructions, scripts and notes apart for each kind of work, such as a project, a client
  or a family category, name more folders in [`terminal_folders`](configuration.md). The panel then
  shows them under **Start in**, after **Default**. Your choice applies to every button and stands
  until Revit closes. pyRevit doesn't pick a folder from the active document.
- These folders apply only to this terminal. An agent you run outside Revit uses the folder you
  start it in.
- A folder you configured that doesn't exist is reported, not created, so an agent doesn't start
  in an empty folder without its instructions.
- While a terminal is open, the activity and changes tabs collapse to the last request and
  the counts of what agents changed. **Activity and changes** opens them.
- Hiding the panel leaves the command running. It also pauses a session you started, so the
  agent's requests are refused until you resume it.
- **Close terminal** ends the command and everything it started, and so does closing Revit.
- Keys reach the terminal while it has the focus. Ctrl+C copies a selection and otherwise
  interrupts, and Ctrl+V pastes.
- It needs Windows 10 version 1809 or later and the WebView2 runtime.

[`terminal`](configuration.md) turns it off, and an administrator can
[pin](../teams/agent-admin-lock.md) it.

## Requests without a session

Model requests are refused with these error types. `ping`, `lookup_revit_api` and the
session requests always pass.

| Error type | When | What the agent does |
|---|---|---|
| `session_inactive` | No session is active, and sessions start in the panel | Call `request_session`, tell the user, and wait |
| `paused_by_user` | The user paused the session | Wait until the user resumes it |
| `paused_by_host` | pyRevit paused it: a run changed a document outside the session, or the panel was closed. The message says which | Tell the user; only they can resume it |
| `paused_by_agent` | An agent paused it, with `pyrevit agent session pause` or from code in a run | Tell the user; only they can resume it |
| `document_not_in_session` | The request names a document outside the session, or names none while one outside it is active | Work in the session's documents, or ask the user to add the document in the agent panel |
| `unknown_document` | No open document has the key: it was closed, or the key is wrong | Call `get_context` for the open documents' keys, and drop ids from a closed document |
| `wrong_document` | `show_elements` or `capture_view` names a document that isn't active | Ask the user to switch to it. A document with no window, such as a family an agent opened, can't be switched to: read or change it with a run instead, as the message says |
| `session_locked` | Something other than the agent panel tried to start or resume the session or add a document to it, code in an agent run tried to take a document out, or an agent tried to end it while sessions start automatically | Nothing; an agent can't loosen its own session. Pause it to stop |

When the user changed a document in the session, the view or the selection since the agent's
previous model request, or documents joined or left the session, the next response carries
`since_last_call`:

- `edits`: one entry per document the user edited, with its key in `document` and its title
  in `document_title`: added, modified and deleted counts, up to 20 ids of each, the
  transaction names, and how many were undone or redone. The ids belong to that document. A
  transaction group the user rolls back takes its transactions out again; `rolled_back` counts
  the rolled-back transactions committed before the agent's previous call, whose element ids
  Revit doesn't list, so the agent re-checks what it read.
- `active_view`: the view now active, with its `document` and `document_title`, when it
  changed. Switching to another of the session's documents counts, even when the two views
  have the same id.
- `selection`: the `document`, the count and up to 200 ids, when it changed.
- `documents`: `joined` and `left`, each a list of `key` and `title`, when the user added a
  document, a document opened while the session started automatically, or one closed. A
  document that left takes its pending `edits` with it.

Nothing the host does for the agent is reported back to it. The active view and the
selection are compared when the next request arrives, so switching away and back reports
nothing.
