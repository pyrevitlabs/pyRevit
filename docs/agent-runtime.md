# Agent runtime design

This page is for contributors who change the agent runtime. Users and agent authors start at [Agents (MCP)](agents/index.md).

The guard around each run, the decisions behind it and its known limits are on [The guarded run and known limits](agent-runtime-guard.md). To test a change, see [Testing agent skills and library changes through MCP](testing.md#testing-agent-skills-and-library-changes-through-mcp) and [In-Revit agent tests](testing.md#in-revit-agent-tests).

## <span id="design"></span>Architecture

```text
 Claude Code / Codex / Cursor / VS Code / OpenCode / GitHub Copilot
            │  MCP over stdio
            ▼
 ┌──────────────────────────────┐   pyRevitCLI (net8, out of process)
 │ pyrevit mcp                  │   MCP protocol, tool schemas, instructions,
 │                              │   instance discovery, run records
 └──────────────┬───────────────┘
                │  named pipe  \\.\pipe\pyrevit-agent-<pid>-<nonce>  (current user only)
                ▼
 ┌──────────────────────────────┐   inside Revit (PyRevit.Runtime, Agent/)
 │ AgentHost                    │
 │  AgentSessions: session gate, AgentPanel: dockable pane + activity log
 │  AgentDispatcher ─► ExternalEvent
 │  AgentRunGuard: TransactionGroup, DocumentChanged diff,
 │                 save/sync/close blocking, dialog + failure capture
 │  approval + isolate preview, AgentScriptRunner, run records,
 │  AgentInspector, AgentApiLookup
 └──────────────┬───────────────┘
                ▼
     ScriptExecutor ─► IronPython / CPython ─► Revit API + pyrevitlib
```

Why two processes:

- **Dependency isolation**: MCP handling and its dependencies stay out of `revit.exe`.
  Assembly clashes with other add-ins are a real risk on .NET Framework 4.8.
- **Multi-instance routing**: the CLI finds every running host and routes each call to one.
- **Stability**: the agent keeps its connection to `pyrevit mcp` across Revit restarts.
- **Client support**: every MCP client supports stdio.

Why a named pipe: no TCP port, no firewall prompt, and nothing on the network. The pipe's
access list allows only the current Windows user and denies network logons, and that is
the authentication. The trust boundary is the Windows account: any process running as that
user can connect to the host and submit scripts.

The pipe name is `pyrevit-agent-<pid>-<nonce>`, where the nonce is 32 random hex characters
chosen at host start and recorded in the instance file, so another process can't guess the
name and create the pipe first. The host creates every pipe instance natively with the
reject-remote-clients flag on every target framework (the managed constructors don't set it). The CLI
refuses to send a request unless the registered name has that form or the nonce-less form
`pyrevit-agent-<pid>`, the process serving the pipe is
the Revit recorded in the instance file, and that process runs as the current user (compared by
user SID). A process whose owner can't be read is
refused with its own message. The host never runs elevated. This keeps a request from reaching a pipe
another local process created while the host was down. It does not stop a process of the same
user, which is inside the trust boundary above.

Remote use is through Remote Desktop only. An RDP session is an interactive logon, so
`pyrevit mcp` started inside it reaches Revit. SSH is refused on purpose: an SSH logon
carries the Network SID, so connecting fails with `UnauthorizedAccessException`, even
under the same account.

Discovery: each host writes `%APPDATA%\pyRevit\agent\instances\<pid>.json` with the pipe
name, the Revit version, the process id and the clone and engine the session runs, and removes it
when Revit exits.
Discovery excludes registrations and attempts to delete their files only when the recorded process is missing, its readable name is not `Revit` (case-insensitive), or its readable start time exceeds the registration timestamp by more than two seconds.
A matching process name and start time establish liveness without requiring an available pipe.
If process metadata or the registration timestamp cannot establish liveness, discovery checks for the recorded named pipe without connecting, up to three times at 300 ms intervals.
Any successful pipe check includes the registration in discovery.
If all pipe checks fail, discovery excludes the registration from the current result but retains its file for subsequent discovery.
The host keeps a free pipe instance waiting while fewer than four connections are open, and waits 500 ms after a pipe error; a temporarily absent pipe does not establish that the host has stopped.
After ten failed attempts in a row to create the pipe, the host stops listening, logs an error, removes its registration and keeps no pipe until pyRevit is reloaded. The agent panel then shows the host as off; the agent session stays as it was and carries on after the reload.
Excluded registrations do not appear in `ambiguous_revit` messages.

## Existing pieces this builds on

| Piece | Where | Used for |
|---|---|---|
| Queued ExternalEvent dispatcher | `ShellExternalEventDispatcher` in `dev/pyRevitLabs.PyRevit.Shell/ShellLauncher.cs` | Pattern for the agent request queue (task-based wait, no spin) |
| Script execution | `ScriptExecutor`, `ScriptRuntimeConfigs.Variables` | Running agent scripts on the IronPython / CPython engines |
| Config accessors | `PyRevitConfigs` | `[agent]` settings, shared by the host and the CLI |

Deliberately **not** reused:

- **Routes server** (`pyrevit.routes`): it has no authentication
  (`# TODO: auth` in `pyrevitcore_api.py`) and falls back to `0.0.0.0`.
  Code execution must never be exposed through it.
- **`ScriptExecutor.RequestExecuteScript`**: it spins on `IsPending` and uses a single
  handler slot that a concurrent request can overwrite. The agent host owns its own
  queue.

## Where the code lives

| Area | Contents |
|---|---|
| `dev/pyRevitLabs.PyRevit.Runtime/Agent/` | Host, dispatcher, pipe server, run guard, approval and isolate preview, script runner, inspector, API lookup; sessions, change awareness, and the agent panel with its activity log, its list of changes since the last save (`AgentChangeLedger`, fed by `AgentChangeWatch`), its grant to give agents access (`AgentUserGrant`) and its terminal (`AgentTerminalView`, an xterm.js page from `Agent/Terminal/`, over the pseudoconsole in `AgentTerminalProcess`). It lives in the runtime so it can call `ScriptExecutor` directly; every per-year runtime build shares the source. The panel's view is XAML embedded in the runtime and loaded at run time, so the per-year builds need no WPF markup compilation. |
| `pyRevitCore` `pyRevit.panel/Agent Panel.smartbutton` | Opens the agent panel; hides itself while the host is disabled. |
| `pyRevitAssemblyBuilder` `SessionManagerService` | Starts, refreshes or stops the host on every `LoadSession` to match the config. |
| `pyrevitlib/pyrevit/agent/` | In-engine runner: executes the agent source, captures output, serializes `result`. Must stay parseable by IronPython 2.7, IronPython 3.4 and CPython 3. |
| `pyRevitLabs.PyRevit` `PyRevitConfigs` | `Get/SetAgentEnabled`, `Get/SetAgentPolicy`, `Get/SetAgentEngine`, `Get/SetAgentSessionStart`, `Get/SetAgentRecordingStart`, `Get/SetAgentReckless`, `Get/SetAgentUserSkillsEnabled`, `Get/SetAgentTabHighlight`, `Get/SetAgentTerminalEnabled`, `Get/SetAgentTerminalCommands`, `GetAgentTerminalFolder`, `GetAgentTerminalFolderSetting`, `SetAgentTerminalFolder`, `GetAgentTerminalFolders`, `GetAgentTerminalFoldersSetting`, `SetAgentTerminalFolders`, and `GetAgentPin` for the [admin lock](teams/agent-admin-lock.md). |
| `pyRevitCLI` | `PyRevitAgentClient` (discovery and pipe protocol), `PyRevitCLIAgentCmds` (`agent`, `configs agent`, `mcp install` and `uninstall`), `PyRevitMcpServer` (`pyrevit mcp`). |
| `pyRevitDevTools` `Debug.panel/Agent Tests.pulldown` | In-Revit end-to-end tests that drive the host through `AgentHost.HandleRequest`. |
| `dev/pyRevitLabs.PyRevit.Runtime/Agent/AgentRecorder*.cs`, `AgentRecording*.cs` | The [recorder](agents/records.md#recorder): facade, Revit event watch, and the Revit-free consent, store and reader (the reader is also compiled into `pyRevitCLI` for `get_recording`). |
| `dev/pyRevitLabs/tests/pyRevitLabs.PyRevit.Runtime.Agent.Tests` | Unit tests of the run guard against Revit test doubles, and of the parts with no Revit dependency: sessions, the activity log, change awareness, the change list, the panel's view models, the terminal's process and view startup, and the recording consent, store, reader, limits and throttle; run in CI. |

## Pipe protocol

Newline-delimited JSON-RPC 2.0, one request per connection. Revit accepts up to four
connections at once, each served on its own thread, and closes one that sends nothing for 30
seconds; the dispatcher still runs their requests one at a time on the main thread. A line longer than 16,777,216
characters (up to three bytes each in UTF-8) is answered with a `request_too_large` error
(outcome `not_run`; the message says the request was refused and nothing ran) without being run, on any connection; the CLI and MCP server refuse lines they read past
the same limit. Reading a line character by character costs about 1.5 to 2 s for a 16 MB line
on .NET 8 and about twice that on .NET Framework, well inside the 30 second idle limit.
Methods: `ping`,
`get_context`, `run`, `inspect_elements`, `show`, `capture`, `lookup_api`, `recording_start`,
`recording_stop`, `recording_status`, and the session requests `session_status`,
`request_session`, `pause_session` and `end_session`.
`recording_start` takes the recording's limits and a `reason`; while recordings start in the
agent panel it answers with the recorder's status and `requested: true` instead of starting one.
`get_context` with `keep_changes` reports `since_last_call` without clearing it;
`run_automation` uses it before its run. `run`, `inspect_elements`, `show` and `capture` take a
`document` key and work in the active document without one. Errors
carry a stable `data.type`, such as `revit_busy`, `no_active_document`, `policy_readonly`, `disabled_by_admin`, `agent_disabled`, `engine_locked`,
`invalid_params` or one of the session refusals in
[Sessions and the agent panel](agents/sessions.md#sessions-and-the-agent-panel). Only a line that isn't JSON is
`parse_error` (-32700). A parameter of the wrong JSON type, or a `capture` width outside
320-2400, is `invalid_params`. Any other unexpected failure is `internal_error` with
`data.outcome` `unknown`, because the work may already have run. When a failed `capture`
could not be rolled back either, the details also carry `rollback_failure`.

## What became of a request that got no answer

A client that gets `revit_busy`, or loses the connection, has to know whether its request ran
before it sends it again. Every request goes out under a request id (the CLI and MCP server
use `req-` and twelve hex digits as the JSON-RPC `id`), and a failure says what is known:

| `outcome` | Meaning | What to do |
|---|---|---|
| `not_sent` | The request never reached the host: nobody was listening, another client held the pipe, or the pipe belongs to another process. | Send it again. |
| `not_run` | The host refused the request before running any of it and discarded it. It is removed from the queue and never runs later. | Send it again once Revit is idle. |
| `unknown` | The request was sent and the answer was lost (the connection broke or closed, or the client stopped waiting), or the host stopped waiting for a run stuck past its time limit (`run_hung`). It may have run, may still be running or waiting to run, or may never run. | Look it up by request id before sending it again. |

Every `revit_busy` the host raises is a `not_run`. For a `run` request the host also leaves a
run folder with `status` and `decision` `not_run`, and returns its `run_id` and `run_dir` in the
error's `data`. Without it a refused request would leave no trace. A run that did start records
the request id in `request.json` and `response.json` (`request_id`), so a request can be found
either way. Lookups work for the ids the CLI and MCP server generate (`req-` and twelve hex
digits). A request another client sent under a different `id` is stored under that id, but
`pyrevit agent show` and `get_run` only search for the generated form:

```
pyrevit agent show req-0123456789ab
```

The MCP tool `get_run` accepts the same request ids. Errors from the MCP server carry
`outcome`, `request_id` and, when the host recorded one, `run_id`. A request that is still
queued has no record yet, and one that never arrived has none at all. A pipe error after
sending, an answer that cannot be read, a client that stops waiting after sending (a cancelled
call, or a ping with no answer in time: `no_answer`), a host `internal_error`, or an MCP
`server_error` raised while processing the host's answer leaves the outcome `unknown`. Before
sending, the MCP server checks the type, numeric range and array length of each argument given
against the tool's `inputSchema`; required arguments and enum values are left to the tool and
the host. An explicit JSON `null` is checked like any other value: it is `invalid_params` unless
the property's schema lists `null`, which only `revit` does. An `invalid_params` from that check has no `request_id`: nothing was sent. An
`invalid_params` the host returns comes with the `request_id` of the request it refused.

A missing record does not prove that resending is safe. A request waits to start for
`start_timeout_s` (30 seconds by default, up to an hour for a client that sets it on the pipe) and
leaves no record until it starts or is refused, so it may still run. Look the request up again
after that wait has passed, and send it again only if there is still no record.

## <span id="reference"></span>Where the other topics are

The agent runtime topics that are not about its design are on these pages.

| Topic | Page |
|---|---|
| <span id="getting-started"></span>Getting started | [Get started with agents](agents/get-started.md) |
| <span id="configuration"></span>Configuration | [Configuration](agents/configuration.md) |
| <span id="admin-lock"></span>Admin lock | [Agent admin lock](teams/agent-admin-lock.md) |
| <span id="run-document-tab"></span>Run document tab | [Approval and policy](agents/approval.md#run-document-tab) |
| <span id="mcp-tools"></span>MCP tools | [MCP tools](agents/tools.md) |
| <span id="automation-operations"></span>Automation operations | [MCP tools](agents/tools.md#automation-operations) |
| <span id="navigation-links"></span>Navigation links | [MCP tools](agents/tools.md#navigation-links) |
| <span id="sessions-and-the-agent-panel"></span>Sessions and the agent panel | [Sessions and the agent panel](agents/sessions.md) |
| <span id="skills"></span>Skills | [Skills](agents/skills.md) |
| <span id="installing-the-skills-as-files"></span>Installing the skills as files | [Skills](agents/skills.md#installing-the-skills-as-files) |
| <span id="skills-over-mcp"></span>Skills over MCP | [Skills](agents/skills.md#skills-over-mcp) |
| <span id="script-contract"></span>Script contract | [Scripts for agents](agents/scripts.md#script-contract) |
| <span id="library-calls-refused-or-adapted-during-a-run"></span>Library calls refused or adapted during a run | [Scripts for agents](agents/scripts.md#library-calls-refused-or-adapted-during-a-run) |
| <span id="which-python-runs-the-script"></span>Which Python runs the script | [Scripts for agents](agents/scripts.md#which-python-runs-the-script) |
| <span id="reckless-mode"></span>Reckless mode | [Approval and policy](agents/approval.md#reckless-mode) |
| <span id="choosing-how-to-run-a-script"></span>Choosing how to run a script | [CLI workflows](agents/cli.md#choosing-how-to-run-a-script) |
| <span id="cli"></span>CLI | [CLI workflows](agents/cli.md) |
| <span id="mcp-server-does-not-connect-or-tools-are-missing"></span>MCP server does not connect or tools are missing | [Troubleshooting](agents/troubleshooting.md) |
| <span id="run-records"></span>Run records | [Run records and the recorder](agents/records.md#run-records) |
| <span id="recorder"></span>Recorder | [Run records and the recorder](agents/records.md#recorder) |
| <span id="extension-trace-api"></span>Extension trace API | [Run records and the recorder](agents/records.md#extension-trace-api) |
| <span id="the-guarded-run"></span>The guarded run | [The guarded run and known limits](agent-runtime-guard.md#the-guarded-run) |
| <span id="decisions-and-known-limits"></span>Decisions and known limits | [The guarded run and known limits](agent-runtime-guard.md#decisions-and-known-limits) |
| <span id="engine-warm-up"></span>Engine warm-up | [The guarded run and known limits](agent-runtime-guard.md#engine-warm-up) |
| <span id="deep-recursion-on-ironpython"></span>Deep recursion on IronPython | [The guarded run and known limits](agent-runtime-guard.md#deep-recursion-on-ironpython) |
| <span id="testing-agent-skills-and-library-changes-through-mcp"></span>Testing agent skills and library changes through MCP | [Testing](testing.md#testing-agent-skills-and-library-changes-through-mcp) |
| <span id="in-revit-agent-tests"></span>In-Revit agent tests | [Testing](testing.md#in-revit-agent-tests) |
| <span id="running-several-clones-side-by-side"></span>Running several clones side by side | [pyRevit Developer's Guide](dev-guide.md#running-several-clones-at-the-same-time) |
