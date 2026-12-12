# Agent runtime

!!! warning "Status: experimental"

    The agent runtime is experimental and off by default. Enable it with
    `pyrevit configs agent enable` (see [Getting started](#getting-started)). The setting is stored in the
    clone's own config when it has one, otherwise in the shared user config. A clone without its own config
    therefore shares the setting with every other clone that reads the user config.

The agent runtime lets any MCP-capable coding agent (Claude Code, Codex, Cursor, VS Code,
OpenCode, ...) read and change a live Revit model by sending **Python programs**, not by calling
hundreds of per-API tools. The Revit API is the toolset; MCP is only the control
protocol. The human stays in control: by default, the model changes a run makes are approved inside Revit.

## Getting started

Everything below is also available in Revit under **pyRevit → Settings → Agent Runtime
(MCP)**. That section enables the host, sets the policy and default engine, shows whether
the host is listening, and has one button per MCP client to register the server. The agent
runtime is independent of the Routes server and doesn't need it enabled.

1. **Enable the agent host.** Run this with the `pyrevit.exe` of the clone you want the
   agent to use, then reload pyRevit or restart Revit.

    ```shell
    pyrevit configs agent enable
    ```

2. **Register the MCP server with your client.** The registration command does not change
   whether the host is enabled.

    ```shell
    pyrevit mcp install claude        # Claude Code, user scope
    pyrevit mcp install codex         # OpenAI Codex (alias: chatgpt)
    pyrevit mcp install cursor        # Cursor (~/.cursor/mcp.json)
    pyrevit mcp install vscode        # VS Code (user mcp.json)
    pyrevit mcp install opencode      # OpenCode (~/.config/opencode/opencode.json[c])
    ```

    Add `--project` to register for the current directory instead (Claude Code:
    `.mcp.json`, Cursor: `.cursor/mcp.json`, VS Code: `.vscode/mcp.json`, OpenCode:
    `opencode.json[c]`). Codex only supports user-level servers.
    A JSON config file that
    contains comments is never rewritten; the command prints the entry to add by hand.

    The ChatGPT desktop app and Codex share one MCP configuration, `~/.codex/config.toml`,
    so `pyrevit mcp install chatgpt` is another name for `pyrevit mcp install codex`. When the
    `codex` command line tool can't be found, the command writes the `[mcp_servers.pyrevit]`
    table into that file itself, creating it if needed. Only that table is replaced; other
    tables, comments outside that table and the `[mcp_servers.pyrevit.tools.*]` sub-tables are kept;
    comments inside the replaced table are not. The table sets
    `tool_timeout_sec = 3600`, Codex's tool timeout, which defaults to 60 seconds. A run can take
    up to `timeout_s` (at most 3600 seconds), and the approval prompt in Revit is answered
    outside that budget, so a run that waits for approval can exceed 3600 seconds in total. When
    that happens Codex stops waiting and reports a timeout, while the run may still finish in Revit.
    It doesn't set
    `default_tools_approval_mode`; that choice stays with you. Restart the app or Codex afterwards.
    `pyrevit mcp uninstall codex` (or `chatgpt`) removes that table and its
    `[mcp_servers.pyrevit.*]` sub-tables; `install` keeps the `tools.*` sub-tables.
    A definition of `pyrevit` written as a dotted key or inline table under `[mcp_servers]` is
    refused; replace that existing definition with a `[mcp_servers.pyrevit]` table by hand, since
    adding a second table would make the TOML invalid with a duplicate key. A `config.toml` that
    isn't valid UTF-8 is also refused; convert the file to UTF-8 before saving the registration,
    because adding the table by hand doesn't fix the encoding. The
    first edit saves the original file as `config.toml.pyrevit.bak` next to it, and later edits
    keep that first backup.
    A project install is refused when the current folder or the client's config folder is a
    link or junction, or the config file itself is a link, so the file isn't written outside the
    project. The check runs when the command starts and walks every folder above the target, so a
    only folders that report the reparse-point attribute (junctions, symlinks, mount points) are
    refused; cloud placeholder folders such as a OneDrive root are not detected. The check doesn't
    guard against a swap afterwards. The client's own tool
    (`claude`) is looked up in absolute `PATH` entries and the usual install folders only; relative
    entries are skipped. The entry pins the absolute path of this `pyrevit.exe`, so review
    a project file before you commit it.

3. **Start Revit** (or reload pyRevit), and open a model.
4. **Start an agent session.** Open **pyRevit → Agent Panel** (next to Python Shell) and
   tick the documents agents may work in (the active one is ticked), then click **Start**.
   Agents can read or change models only while a session is active, and only in its documents;
   **Add** next to another open document adds it later. When an agent asks for a session first,
   the panel opens with the agent's reason; click **Start** or **Decline**. See [Sessions and the agent panel](#sessions-and-the-agent-panel).
5. **Check the connection:**

    ```shell
    pyrevit agent status
    ```

6. **Ask your agent about the model**, for example *"How many doors on Level 2 have no
   Mark?"* or *"Set the Comments of the selected walls to 'Check fire rating'"*. Changes
   show an approval prompt in Revit, with the changed elements selected and temporarily
   isolated in the active view. *Keep* commits them as one undo entry named
   `Agent: <title>`; *Discard* rolls them back.

!!! note "Upgrading from an earlier build"

    Agents need a session. Until the user starts one in the agent panel, model tools answer
    `session_inactive`, and agents call `request_session` to ask for one. On a dedicated agent
    machine, run `pyrevit configs agent sessionstart auto` and reload pyRevit: the first model
    request then starts a session on every open document.

To remove the server: `pyrevit mcp uninstall <client>`. `pyrevit mcp uninstall --all` removes
the user-level entry from every client, and the pyRevit uninstaller runs it with `--owned`, which
keeps entries that point at another pyRevit install. It only cleans the profile of the account
running it, never other users' profiles, so on a shared machine each user who registered the
server removes their own entry. When that command runs elevated, it doesn't start the `claude`
or `codex` command line tools, so those two entries stay; run `pyrevit mcp uninstall claude`
(or `codex`) from a normal prompt. Project-level entries
(`--project`) are never removed automatically. To turn the host off: `pyrevit configs agent disable`.

!!! warning "Model data leaves the machine and is recorded locally"

    Whatever the agent reads (element names, parameter values, results) is sent to
    the agent's model provider. Check this against your project's confidentiality rules
    before enabling the agent runtime. The runtime also stores each run's script, request,
    response, large result, captured images and exported files in plaintext under
    `%APPDATA%\pyRevit\agent` for at least 14 days; see [Run records](#run-records).

## Reference

### Configuration

| Setting | Command | Values |
|---|---|---|
| `[agent] enabled` | `pyrevit configs agent (enable \| disable)` | Starts the in-Revit host on the next pyRevit load. Default `false`. Disabling also refuses every later request with `agent_disabled` at once. The host never starts in a Revit running as administrator. |
| `[agent] policy` | `pyrevit configs agent policy (readonly \| ask \| auto)` | `readonly`: queries and dry runs only; it does not sandbox Python or prevent file, network, or process side effects. `ask` (default): each modify run needs approval in Revit. `auto`: modify runs are committed without the prompt; each is still one undo entry, guarded and recorded. A stricter policy applies at the next request. A looser one applies only after you confirm it in a Revit prompt before the next modify run; No keeps the stricter one until Revit restarts. |
| `[agent] engine` | `pyrevit configs agent engine (ironpython \| cpython)` | Engine for runs that don't name one. Default `ironpython` (the attached IronPython). |
| `[agent] session_start` | `pyrevit configs agent sessionstart (user \| auto)` | `user` (default): model requests need a session the user starts in the agent panel. `auto`: the first model request starts a session on every open document, and documents opened later join it; nothing but the user's **Pause** stops agents. Read only when pyRevit loads. Revit's first load takes the setting as it is; after that, `auto` applies only once you confirm it in a Revit prompt on reload, like a looser policy, and No keeps `user` until Revit restarts or the setting changes again. A reload from inside an agent run neither asks nor applies `auto`. Going back to `user` ends a session that started automatically. Also in pyRevit Settings. An administrator can pin it (see [Admin lock](#admin-lock)). |
| `[agent] recording_start` | `pyrevit configs agent recordingstart (user \| auto)` | `user` (default): a [recording](#recorder) starts with the user's click in the agent panel, and a start the CLI or an agent asks for waits there as a request. `auto`: such a start begins recording at once. Read only when pyRevit loads, and confirmed in a Revit prompt the same way as `session_start`. Also in pyRevit Settings. An administrator can pin it (see [Admin lock](#admin-lock)). |
| `[agent] reckless` | `pyrevit configs agent reckless (enable \| disable)` | Default `false`. `true` runs scripts without the runner's in-script checks: no timeout and no transaction tracking. Turning it on needs your confirmation in Revit, like a looser policy. See [Reckless mode](#reckless-mode) for the risks. |

Run any of these commands without a value to print the current setting.

### Admin lock

An administrator can pin agent settings for every user of a machine, for example to keep the
host off because model data must not leave the company. Pins live in the `[agent.admin]` section
of the machine-wide config, `%ProgramData%\pyRevit\pyRevit_config.ini`, and override the user's
`[agent]` values.

```text
pyrevit configs agent lock                          list the pinned settings
pyrevit configs agent lock enabled (true | false)
pyrevit configs agent lock policy (readonly | ask | auto)
pyrevit configs agent lock engine (ironpython | cpython)
pyrevit configs agent lock skills (true | false)
pyrevit configs agent lock reckless (true | false)
pyrevit configs agent lock sessionstart (user | auto)
pyrevit configs agent lock recordingstart (user | auto)
pyrevit configs agent unlock (enabled | policy | engine | skills | reckless | sessionstart | recordingstart | --all)
```

`lock` and `unlock` need an elevated prompt. `lock` also limits the machine config to
Administrators and SYSTEM for writes, makes Administrators its owner, and leaves everyone else
read access, so a standard user cannot remove a pin.

| Pin | Effect |
|---|---|
| `enabled` | Fixed. `false` keeps the host off whatever the user chose, `true` keeps it on. |
| `policy` | A ceiling, not a fixed value. Users get the stricter of their own policy and the pin, so a pin of `ask` still lets a user choose `readonly`, but not `auto`. |
| `engine` | Fixed. Also the default for runs that don't name one, and a run that names the other engine is refused with `engine_locked`. |
| `user_skills` | Fixed. `false` stops the MCP server loading user-authored skills. |
| `reckless` | Fixed. `false` keeps every run under the runner's in-script checks, and a run already in reckless mode returns to them at the next run. `true` turns [reckless mode](#reckless-mode) on for every user, who still has to confirm it in Revit before it applies. |
| `session_start` | Fixed. `user` keeps sessions starting in the agent panel; in a running Revit it applies on the next agent request, without a reload, and ends a session that started automatically. `auto` applies on the next pyRevit load and, after Revit's first load, only once the user confirms it in Revit. |
| `recording_start` | Fixed. `user` keeps recordings starting with the user's click in the agent panel; in a running Revit it applies on the next agent request, without a reload. `auto` applies on the next pyRevit load and, after Revit's first load, only once the user confirms it in Revit. |

`tab_highlight` is cosmetic and can't be pinned. The pins are read from the machine config only, and
the `[agent.admin]` section is not copied when that config seeds a new user's profile.
`pyrevit configs seed` keeps the machine config's `[agent.admin]` section and never copies one from
your own config; it refuses to replace a machine config it can't parse, so no pin in it is lost.

What users see:

- `pyrevit configs agent ...` and the Settings window show the effective value and that an
  administrator set it. The Settings window disables the pinned controls (for a `policy` pin,
  only the options above the ceiling) and skips them when saving.
- Changing a pinned setting fails with `"<setting>" is managed by your administrator`, from the
  CLI, the Settings window and the `userconfig.agent_*` properties alike.
- A running Revit sees a new pin on the next agent request, with no reload. With `enabled` pinned
  to `false` the host answers `ping`, with `disabled_by_admin: true` so `pyrevit agent status` and
  the MCP `list_revit_instances` tool show it up front, and refuses everything else with
  `disabled_by_admin`; it stops listening on the next pyRevit reload or Revit restart. A `policy`
  pin that caps at `readonly` refuses modify runs with `policy_readonly`, naming the administrator.
  `get_context` reports `agent.policy_managed`.

Pins fail closed: an `enabled`, `user_skills` or `reckless` value that is not `true` or `false`
reads as `false`, a `policy` that isn't one of the three values reads as `readonly`, an unknown
`engine` reads as `ironpython`, and a `session_start` or `recording_start` that isn't `user` or
`auto` reads as `user`. A key that is present but blank, such as `enabled =` left by an
unset template variable in a hand-deployed file, counts as a pin with an invalid value, not as
no pin. A machine config that exists but can't be read or parsed, for example because another
process holds it open exclusively, locks everything in the same way (host off, policy `readonly`,
no user skills, no reckless runs, sessions and recordings start in the agent panel) until it can be read again; a missing file pins nothing.

Every config-named `.ini` in `%ProgramData%\pyRevit` is read, not only the one pyRevit would load,
and the strictest value per key wins: `false` over `true`, the lower policy, `user` over `auto`, and
`ironpython` when files disagree on the engine. Only a file owned by Administrators, SYSTEM or a
service (such as TrustedInstaller) can loosen a setting. Standard users can usually create files
in that folder, so any other file keeps only its tightening pins (`false` flags, a policy below
`auto`, `user` start modes); its `true` flags, `auto` values and engine are ignored, with a
warning that names the file. `lock` makes Administrators the owner of the file it writes; a file
you deploy by hand should be owned by Administrators or SYSTEM too.
An elevated write leaves Administrators owning the file it rewrites, so `lock`, `unlock` and
`configs seed` first check who owned each file they change. When it wasn't Administrators or
SYSTEM, they remove that file's `true` flags, `auto` values and engine in the same write and name
them in a warning, instead of putting a value a standard user wrote in force. A file added next to
the real one can therefore only tighten the lock, before and after an administrator edits it.
`lock` and `unlock` update every file and then list the pins in force. `lock` refuses to touch a
machine config it can't parse rather than rewrite it and lose its other settings, and
`configs seed` refuses to seed from a config it can't parse.

Only `[agent.admin]` counts. A plain `[agent]` section in the machine config is a seeded default
that users copy and then change, not a lock, so existing seeded configs are not locked by this
feature.

To roll a lock out without running the CLI on every machine (Intune, GPO, a deployment script),
put the `[agent.admin]` section in the machine config and set the file permissions as
`lock` does:

```ini
[agent.admin]
enabled = false
```

!!! warning "What the lock is not"

    It controls the official pyRevit build. It is not a security boundary against an
    administrator, a modified pyRevit build, or another add-in that talks to Revit. It is only as
    strong as the permissions on `%ProgramData%\pyRevit`:

    - A user who can only create files there can't loosen a pin, but can add a file that makes it
      stricter or, with a file that doesn't parse, locks the agent off for everyone on the machine.
    - A user who owns the folder, or holds delete or change-permissions rights on it, can delete or
      rename the file and so remove the pin. `lock` checks the folder and prints a warning with an
      `icacls` example when it finds this; it doesn't change the folder itself, because other tools
      may rely on its permissions. The default `%ProgramData%` permissions don't allow it unless a
      standard user created the folder.

    The lock is read from the OS ProgramData folder and ignores `PYREVIT_PROGRAMDATA_PATH_OVERRIDE`,
    which `pyrevit configs seed` and the normal config lookup do honor. A site that sets the override
    seeds one folder and locks another, so put the pins in the real `%ProgramData%\pyRevit`.
    A machine config carrying the read-only attribute (`pyrevit configs seed --lock`) is a separate,
    whole-config lock and works alongside the pins.

    Inside Revit, the machine config is read from the all-users folder that the CLI resolves too. With
    only `PYREVIT_PATH_OVERRIDE` set, that is a `ProgramData` subfolder of the override, so a Revit
    started that way skips the machine config and its read-only lock. Set
    `PYREVIT_PROGRAMDATA_PATH_OVERRIDE` to the real `%ProgramData%\pyRevit` to keep it.

### Run document tab

The document captured at the start of a run has an amber pyRevit accent tab with black text throughout execution and the Keep/Discard prompt.
The tooltip reads `Agent: <run title>` during execution and `Agent: <run title> (awaiting approval)` during approval.
The highlight identifies the run document, not a document inspected by an earlier `get_context` request.
All tabs for the same native document identity are highlighted, even when document titles match.
The first successful paint remains visible for at least 1.5 seconds; consecutive runs on that document share the highlight without an intermediate restore.
Tab Coloring remains underneath the temporary overlay and resumes when it ends.

**Settings > Agent Runtime (MCP) > Highlight the document tab during agent runs** controls `[agent] tab_highlight`, which defaults to `true` and applies to the next run without reloading pyRevit.
The configuration accessor is `PyRevitConfigs.GetAgentTabHighlight()` / `SetAgentTabHighlight(bool)`; no flat Python userconfig alias is provided.
Three consecutive visual failures disable highlighting until pyRevit is reloaded and produce one log entry without changing a run's outcome.

### MCP tools

| Tool | Changes the model | Purpose |
|---|---|---|
| `get_skill` | no | Task guidance in markdown (see [Skills](#skills)); the server's instructions tell agents which skill to read first |
| `list_skills` | no | The available skills with their source and SHA-256 digest (see [Skills](#skills)) |
| `list_revit_instances` | no | Running Revit sessions with the agent host, each one's agent session state, and `busy` when it is serving another call |
| `request_session` | no | Ask the user to start an agent session. The agent panel opens with the `reason` (at most 300 characters), at most once a minute. Only the user can start the session |
| `get_context` | no | Revit and pyRevit versions, agent policy and whether an administrator set it (and `reckless: true` when [reckless mode](#reckless-mode) is on), `scripting` (engine and Python version scripts run on), document, `open_documents`, active view, selection, levels. The document and each open document carry a `key` that names it while it stays open; a reopened file gets a new one. The active view, selection and levels are left out (null) when the active document isn't in the session, which `document.in_session` says |
| `inspect_elements` | no | Class, category, type, level, location, bounding box and parameters of up to 50 elements of the `document` it names, active or not; a repeated id is described once |
| `lookup_revit_api` | no | Signatures of a Revit API type or member (`name`, up to 256 characters), reflected from the running Revit. Also its namespace and Python import line, and a `creation` list: static factories and the `doc.Create.New…` methods that return the type. A missing member returns `found: false` with the closest names, including matching values of other enums. Takes `name`, or `query` as an alias to match `lookup_pyrevit_api` |
| `show_elements` | no | Select, zoom to, or temporarily isolate / hide elements (by id or category) in the active view, or reset the temporary mode. The `document` it names must be the active one. Up to 20000 integer ids and 100 distinct categories (a repeated category counts once), and the categories may match at most 20000 elements (`too_many_elements` otherwise); an id with no element is listed in `missing_ids`. No approval prompt. If Revit can't zoom, the response has `zoomed: false` and a `zoom_failed` error instead of a dialog blocking Revit. `isolate` and `hide` leave out ids the active view doesn't show and list them in `not_in_view_ids`; `select` lists them there too but still selects them, so `zoom` can open a view that shows them; while a temporary isolate is on, the elements it hides count as not shown, so `reset` before isolating others. `view` is the view acted on; when zooming makes Revit open another view, `active_view` names it. |
| `navigate_revit_link` | no | Select, zoom to, isolate or temporarily hide the elements of a `link` returned by `inspect_elements` (see [Navigation links](#navigation-links)) |
| `capture_view` | no | PNG of a view of the `document` it names, for visual checks. `export` renders any view of the document through Revit, named by name, id or sheet number, and a schedule on a temporary sheet that is rolled back (a schedule rejects `detail_level` and `display_style` with `view_not_supported`, and so does one filtered by sheet on Revit 2023 and later, which would render empty there; Revit 2021 and 2022 can't report it); `viewport` renders an open view through Revit cropped to what its window shows now (zoom, pan, temporary isolate; no selection highlight), in a rolled-back transaction, and fails with `view_too_narrow` when the window shows a region more than 4 times taller than wide, before changing anything (activate the view and enlarge its window, or use `export`); `screen` captures the active view window as the user sees it (selection, temporary isolate) and fails with `view_not_active` for any other view; every mode needs the document to be the active one, because Revit switches to any document it renders, and `screen` fails with `view_obscured` when another application's window covers any part of it (click-through overlays such as the GeForce overlay don't count); view `3d` renders a temporary 3D view of model categories only, framed by a section box around the model (or `elements`, up to 20000 integer ids) and seen from `direction`, which is rolled back. `eye` and `target` (feet) switch it to a perspective camera without a section box; `section` (`origin`, `normal`, optional `depth`) renders a temporary section or elevation for a horizontal `normal`, or a plan cut at `origin` height for `[0, 0, -1]`, framed on `elements` or the model; ids in `elements` that don't exist are listed in `missing_ids`, also on an error. `detail_level` (`coarse`, `medium`, `fine`) and `display_style` (`wireframe`, `hidden_line`, `shaded`, `shaded_edges`) apply to the temporary view and, in `export` and `viewport` modes, to a named view for that capture only, inside the same rolled-back group (a view template that controls them is detached there; in a workshared model a view you don't own is duplicated and the copy is changed, so nothing is borrowed; `viewport` refuses such a view while its temporary hide/isolate is on). A view name shared by several views fails with `view_ambiguous` and lists their ids, types and sheet numbers (pass `view_type`, a Revit `ViewType` name such as `FloorPlan`, to keep only views of that type; not valid with `active` or `3d`), except in `screen` mode when one of them is the active view; a digits-only selector is tried as an id first, then as a name. When the capture turns annotation crop on (`export` of a cropped view that shows annotation outside the crop, and `viewport`) and an annotation crosses the crop edge, Revit hides that annotation entirely and the response has `annotation_clipped: true`; the field is absent otherwise. Saved under `%APPDATA%\pyRevit\agent\captures`. |
| `run_query` | never | Run a read-only script; model changes are always rolled back, but the script itself has full access to the machine, so the tool isn't marked read-only for MCP clients. `workspace` appends a folder of the agent's own modules to `sys.path`, after the library paths, so its modules don't take precedence over standard library or pyRevit modules by path order (give them unique names: a top-level name that another import finder or an earlier `sys.path` entry, a ZIP included, can already resolve, such as a standard library module, resolves there and never to the workspace; a workspace folder that is already on `sys.path` is moved last for the run and put back afterwards); they are re-imported fresh every run. `timeout_s` (default 300) stops a script that runs too long. |
| `run_modify` | after approval | Run a changing script against the `document` it names, or a reviewed modify operation by `operation` id with its `inputs` (exactly one of `script` and `operation`). `dry_run=true` previews the change set and rolls back |
| `get_run` | no | A recorded run: response, script, and pages of a large result |
| `get_recording` | no | A [recording](#recorder) the user made: a JSON timeline of element changes, pyRevit commands and output, logs, extension breadcrumbs and screenshot files. Without `recording_id` it lists recent recordings. Works without Revit |
| `lookup_pyrevit_api` | no | Signature, docstring and import line of a pyrevitlib or rpw function, a module listing, or a search by words. A symbol on the [reviewed unsafe list](#library-calls-refused-or-adapted-during-a-run) carries `tier` (`deny`, `managed` or `warn`) and `warning`; a listed name outside the indexed paths returns `found: false` with `flags` holding the same fields. When the list cannot be read, the result carries `flags_unavailable` with the reason. Works without Revit |
| `lookup_revit_api_versions` | no | The Revit years (2021 onward) a Revit API type or member exists in, its obsolete-since year and Autodesk's replacement hint, read from `pyrevitlib/pyrevit/agent/revit_api_catalog.json`, which ships with pyrevitlib (an older clone's `dev/checks/revit_api_catalog/catalog.json` is the fallback). A type lists up to 100 of its members that differ between years; `truncated: true` means more were left out, so look the member up by `type.member`. A member the type does not list itself is looked up on its base types: the result reports the years the declaring base lists, limited to the requested type's years, and names the base in `declared_on`. When those years start after the requested type's first year, `earlier_years_unknown: true` and a `note` say the earlier years are unknown, not unsupported: the catalog omits members whose availability did not change, so a member the type declared itself before it moved to the base (`StairsEditScope.IsPermitted`, on `EditScope` since 2022) looks the same as one added to the base. Constructors (`Type..ctor`) are not inherited, so they are never looked up on a base. A Revit class the catalog names only as a base or derived class (such as `FamilyInstance` or `Room`) is unchanged: it resolves as a class present in every catalog year, with no members of its own. A known type with a member that neither it nor its bases list returns `found: true` and `changed: false` (the member is unchanged or unknown, not proof it is absent); an unknown type returns `found: false`. Takes `name`. Works without Revit; fails with `catalog_unavailable` when neither file exists |
| `list_automation` | no | The marked pyrevitlib and rpw operations (see [Automation operations](#automation-operations)), with `invocable`, `run_modify_operation` and the `inputs` each takes. Works without Revit |
| `run_automation` | never | Run an invocable operation by id with a JSON input object, in the `document` it names when the operation needs one. Runs as a query, so changes are rolled back; it accepts no Python source |

`run_query`, `run_modify`, `inspect_elements`, `show_elements` and `capture_view` take
`document`: a key from `get_context`. All of them require it, except `run_query` while no document is open (see below). Element ids are always read in that document, so ids
from one document can't reach another. A key for a closed document is refused with
`unknown_document`. A title or path is not a key and is refused the same way; when it
names exactly one open document, the message gives that document's key. The CLI's `pyrevit agent run` takes `--document` and works in the active
document without it.

While no document is open, `run_query` also runs without `document`: the script's `doc` and
`uidoc` are `None`, so it can open the first model with `OpenAndActivateDocument`, and the
decision of a run that succeeds is `no_document`. This needs `[agent] session_start` set to `auto`, because a session
started in the [agent panel](#sessions-and-the-agent-panel) needs a document. While a document is open, a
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

### Automation operations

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

!!! tip "Long approvals"

    A `run_modify` call waits until the user answers the prompt in Revit. The server
    sends progress notifications every 10 seconds while it waits. If your client still
    times out, raise its MCP tool timeout (Claude Code: the `MCP_TOOL_TIMEOUT`
    environment variable, in milliseconds).

!!! note "While the prompt is open"

    Revit's taskbar button flashes (`FlashWindowEx`) until the prompt closes, and it can
    also stop earlier when Revit comes to the front. The prompt holds Revit's main thread, so other
    ExternalEvent add-ins such as Routes wait until it is answered, and other agent requests wait
    or get `revit_busy`. For unattended automation, set `policy = auto` before starting Revit.
    Switching from `ask` to `auto` while Revit is running makes the next modify run ask you to
    confirm the change, so answer that before leaving Revit unattended.
    Unattended agents also need a session: start one before you leave, or set
    `[agent] session_start` to `auto`.

### Sessions and the agent panel

The **pyRevit Agent** panel is a dockable pane where the user decides when agents may work.
Open it with **pyRevit → Agent Panel**. The button is hidden while the agent host is
disabled. Revit shows the panel only while a document is open, so the button is unavailable until you
open one.

- **Start** starts a session on the documents ticked under *Documents agents may work in*.
  The active document is ticked until you tick another. Documents with no window, such as a
  family an agent opened, aren't offered. Only a click in the panel starts or resumes a session.
  Agents and the CLI can only ask for one, pause it, or end it.
- *In the session* lists the session's documents. **Remove** takes one out while another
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

With `[agent] session_start` set to `auto`, the first model request starts a session on every
open document, and each document opened or created after that joins it. The panel shows the
activity as usual, without **Start**, **Add** or **End**: **Pause** is how to stop agents, and
closing the panel doesn't pause. Agents and the CLI can't end the session either. It ends when
its last document closes, and the next request starts another. Setting `session_start` back
to `user` and reloading pyRevit ends it too (`session_start_changed`), and the next request
needs a session started in the panel.

A session is the user's consent, not a sandbox. What pyRevit enforces:

- A request is refused unless the document it names is in an active session.
- A run that changes an open document outside the session has those changes undone, and the
  session is paused.
- No public pyRevit API starts or resumes a session, adds a document to one, or makes
  sessions start automatically. The agent panel holds the only grant for those actions, the
  session's own state machine refuses a caller without it, and `auto` needs the confirmation
  above.
- The activity log shows every resume, and a red entry when something other than the panel
  tried to start or resume a session, add a document or start a recording and was refused
  (at most one entry a minute for each of the four). A resume you didn't click is a sign that
  code in Revit acted for you.

What it does not enforce: a script runs inside Revit with the full Revit API, so it can read
documents outside the session, and it can leave code behind that acts after the run, as the
limits under [The guarded run](#the-guarded-run) describe. Code that goes out of its way to
reach pyRevit's non-public state through reflection isn't stopped either: with the panel's
grant it resumes a session as the panel would, which the log shows as a resume, and by
writing the session's state directly it leaves no entry at all. Connect only agents you trust.

While a document outside the session, or none, is active, the panel says so, and `get_context`
names an active document outside the session without its view, selection or levels. Agents still work in the session's
documents by their keys; only `show_elements` and `capture_view` need the
document to be active, and get `wrong_document` until the user switches to it.

**Record** starts a [recording](#recorder) and **Stop recording** ends it, with or without a
session. A start the CLI or an agent asked for shows as a request with its reason and limits,
to record or decline. A recording carries on when the panel is closed, and stops by itself at
its time limit.

The panel also shows the policy, the MCP client that called last, the last request, and what a
waiting request is held up by (the approval prompt or a Revit dialog). Its activity log lists
the latest 200 requests of this Revit session, grouped by session: title and reason, outcome,
changes by category, elements to click and select, for runs the script, output, exported
files, errors and engine, and for captures a thumbnail of the image, which opens in the
default image viewer when clicked. A run whose changes pyRevit couldn't undo, and one it
discarded because the agent that sent it had disconnected, say so in the row. Between requests the log marks a document added to the session, taken out or left open, each resume of the session, and each refused attempt to give agents access from outside the panel. Lookups (`get_context`, `lookup_revit_api`) are hidden unless **Show lookups** is
on. The log lives in memory; run records stay on disk.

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

### Skills

The guidance agents read lives in markdown, not in the CLI, so it can change without a
rebuild:

- `pyrevitlib/pyrevit/agent/skills/INSTRUCTIONS.md` is the short entry text the MCP
  server sends on `initialize`. `{skills}` is replaced with the list of skills. Keep it last,
  and the text before it under 4,096 characters: Claude Code keeps only that much of a
  server's instructions, and `list_skills` gives back a list cut short.
- Each skill is a folder with a `SKILL.md` that starts with `name` and `description`
  front matter, and may hold more markdown files.

The table lists the shipped skills by the people an agent works for. `revit-scripting`, the core
contract for raw Revit API scripts, applies to every role.

| Role | What the agent does for them | Shipped skills |
|---|---|---|
| Project user (modeller, drafter) | Queries and changes the project model: elements, views, sheets, tags, dimensions, schedules | `modeling`, `views`, `drawings`, `scheduling`, `revit-files` |
| Content creator (family author) | Builds and edits the families project users place | `family-editing`, `family-geometry` |
| Extension developer | Writes pyRevit buttons and extensions and tests them | `extension-authoring`, `pyrevit-library` |
| BIM manager or coordinator | Checks models against office standards and reports across models; the [configuration](#configuration) is theirs to set | `scheduling`, `revit-files`, `pyrevit-library` |
| pyRevit contributor | Changes pyRevit itself | No role-specific skill; see [Testing agent skills and library changes through MCP](#testing-agent-skills-and-library-changes-through-mcp) |

Agents read a skill with `get_skill(name)`, and other markdown files in its folder with
`get_skill(name, file)`. `list_skills` reports each skill's source and SHA-256 digest before
the agent reads it. The server loads only shipped skills by default. Enable user skills with
`pyrevit configs agent skills enable` to load folders from `%APPDATA%\pyRevit\agent\skills`.
Those folders are trusted-account guidance, not organizational policy: a same-name user skill
is ignored, and user guidance cannot replace shipped safety instructions or host enforcement.
Names, descriptions, files and paths are bounded and validated; reparse-point paths are ignored.

#### Installing the skills as files

Coding agents that read skill folders ([opencode](https://opencode.ai/docs/skills/), [Codex](https://learn.chatgpt.com/docs/build-skills), [Antigravity](https://antigravity.google/docs/skills), Cursor, [VS Code](https://code.visualstudio.com/docs/agent-customization/agent-skills), [Claude Code](https://code.claude.com/docs/en/skills))
can load the shipped skills from disk instead of calling `get_skill`. Copy them with:

```
pyrevit agent skills install [--scope=<project|user>] [--target=<targets>] [--path=<folder>] [--force] [--prefix]
pyrevit agent skills status [--json] [--scope=<project|user>] [--target=<targets>] [--path=<folder>]
pyrevit agent skills uninstall [--scope=<project|user>] [--target=<targets>] [--path=<folder>] [--force]
```

`--scope=project` (default) writes below `--path`, the project root (default: the current folder),
and never into the skills folder itself. `--scope=user` writes into the user profile and cannot be
combined with `--path`, which may not be a skills folder itself. The user folder comes from the Windows profile API, so
`USERPROFILE` or `HOME` overrides are ignored and a user-scope run always targets the real profile.
`--target` takes a comma-separated list; the default is `agents`.

| Target | Project folder | User folder | Read by |
|---|---|---|---|
| `agents` | `.agents/skills` | `~/.agents/skills` | [opencode](https://opencode.ai/docs/skills/), [Codex](https://learn.chatgpt.com/docs/build-skills), [Antigravity](https://antigravity.google/docs/skills) (project), Cursor, [VS Code](https://code.visualstudio.com/docs/agent-customization/agent-skills) (local sessions) |
| `antigravity` | `.agents/skills` | `~/.gemini/config/skills` | [Antigravity](https://antigravity.google/docs/skills) |
| `claude` | `.claude/skills` | `~/.claude/skills` | [Claude Code](https://code.claude.com/docs/en/skills), [opencode](https://opencode.ai/docs/skills/), Cursor, [VS Code](https://code.visualstudio.com/docs/agent-customization/agent-skills) |
| `copilot` | `.github/skills` | `~/.copilot/skills` | [VS Code](https://code.visualstudio.com/docs/agent-customization/agent-skills) |
| `opencode` | `.opencode/skills` | `~/.config/opencode/skills` | [opencode](https://opencode.ai/docs/skills/) |

Each shipped skill folder is copied whole (markdown files only) under its own name. User skills and
`INSTRUCTIONS.md` are never copied. Each copy gets a `.pyrevit-skill.json` file that records
that pyRevit wrote it, the shipped version and two digests. It is an ownership record that is checked
against the folder content, not proof of origin: a folder counts as pyRevit-owned only while the record names
that very folder (a copied folder with a copied record is treated as your own), its markdown files match the
recorded digest and it holds nothing else. Digests ignore line endings (CRLF and CR count as LF), so a copy
committed to git and checked out with other line endings is not reported as `edited`.

- `install` is idempotent: a current copy is left alone and a stale pyRevit-owned copy is refreshed.
  `current` means the folder content equals what the installer would write for the shipped skill, whatever the
  record claims; a folder that differs only from the shipped skill reads `stale` and is refreshed. A refresh
  re-checks the copy after moving it aside and keeps it (reported as `edited`) if it changed in between, which
  narrows but does not remove the window for an edit made at the same moment.
- A folder with the skill's name that is not pyRevit-owned (no valid marker, a plain file, or a link) is never
  overwritten, replaced or deleted. The skill is skipped with a warning, or installed as `pyrevit-<name>` with
  `--prefix`; the folder and the `name` line of the copied `SKILL.md` change together.
- An owned copy that was edited, or that holds extra files (notes, scripts, images), is reported as `edited`
  and kept. `--force` replaces it on `install` and removes it on `uninstall`, after a warning that names
  the extra files, which are deleted with it.
- `status` reports `current`, `stale`, `edited`, `missing`, `foreign` or `failed` per skill and target, and warns
  once per client (for example "OpenCode reads 10 skills from 2 folders") when it would read the same
  pyRevit-owned skills from several folders. It always exits 0, even for a stale
  copy; use `--json` to script against the states.
- `uninstall` removes only owned folders named like a shipped skill (a marked folder with another name is kept
  with a warning unless `--force`), and leftover `.pyrevit-tmp-*` folders of an interrupted run. A folder is first
  renamed to a `.pyrevit-tmp-*` name and then deleted, so a locked file never leaves a half-removed skill that
  reads `foreign`: the name is free, the warning names the leftover, and a later `install` or `uninstall` removes it. Read-only files and folders do not count as locked: the read-only attribute is cleared before the delete.
- A skill or skills folder that cannot be handled (a locked file, a link on the way to the folder) is reported as
  `failed` and the run goes on with the other skills and targets; `install` and `uninstall` then exit with an
  error and the old copy stays. Two commands never work in the same skills folder at once, and leftovers of an
  interrupted run are cleaned only when they are older than ten minutes and still match their record.
- OneDrive and other cloud placeholders are reparse points, so they are treated as links: a skill folder that is
  a placeholder is `foreign`, and an installed `.md` file that is one keeps the skill `edited`, which `--force`
  turns into `failed` rather than following the link.
- The command refuses links (junctions, symlinks) on the way to a skills folder, and skill files over 128 KiB.
- Shipped descriptions stay at most 240 characters, because some clients budget the metadata of all skills
  and may shorten or drop longer ones; `install` and `status` warn about longer ones.
- The Antigravity CLI needs `/skills reload` after an install. Claude Code reads `.claude/skills`, so add
  `--target=claude`.

Installed copies are guidance, not policy: they cannot carry or change approvals and cannot change host
policy. The MCP tools `list_skills` and `get_skill` and the server instructions are unchanged and remain the
fallback for every client.

#### Skills over MCP

`pyrevit mcp` speaks two protocol revisions on one process, chosen per request:

- **2025-06-18** (with the fallbacks 2025-03-26 and 2024-11-05): a client that sends `initialize` gets exactly the
  stateful behavior and output of earlier releases.
- **2026-07-28**: a request whose `params._meta` carries `io.modelcontextprotocol/protocolVersion` and
  `io.modelcontextprotocol/clientCapabilities` is answered statelessly; there is no handshake. A client probes
  with `server/discover` and falls back to `initialize` when that fails. `supportedVersions` is exactly
  `["2026-07-28"]`; another requested version gets error -32022 with the supported list (the echoed `requested` value is cut to 256 characters), and a missing `_meta`
  key gets -32602. Results carry `resultType: "complete"`, and `server/discover`, `tools/list`, `resources/list`,
  `resources/read` and the skills results also carry `ttlMs` (300000) and `cacheScope` (`public`, except `server/discover` and `tools/list`, which list skill names and are `private` once user skills are enabled).
  A request may carry the optional `io.modelcontextprotocol/clientInfo` in `_meta`; its `name` is sent to Revit with
  that request's calls, so the agent panel can show the client, and is never remembered for later requests.
  Progress and `notifications/cancelled` work as before. `ping` still answers; `subscriptions/listen` and
  `resources/templates/list` are not implemented.

To a 2026-07-28 client the server always declares the Skills extension `io.modelcontextprotocol/skills` and
`resources` in `server/discover`; it does not wait for the client to advertise it. It serves `skills/list`,
`skills/get`, `resources/list` and `resources/read` on `skill://<name>/...` URIs:

- Only the skills shipped with pyRevit are served. User skills (`%APPDATA%\pyRevit\agent\skills`) are never
  listed and a URI for one is refused with -32602.
- A skill is `skill://<name>/SKILL.md`; its `frontmatter` is its `SKILL.md` front matter, and `resources` is the
  complete manifest (`SKILL.md` and every other markdown file, each once). The front matter must be flat
  `key: value` scalar lines (no indentation, lists, comments, block or flow values, repeated keys) with `name`
  and a non-empty `description`. A value is either a plain scalar that starts with no YAML indicator (tags,
  anchors, aliases, `%`, `@`, backtick and the like) and holds no ` #` comment or `: `, or a single- or
  double-quoted scalar without escapes, doubled quotes or embedded quotes. What is served then equals what a
  YAML parser reads; anything richer is not translated, the skill is skipped instead.
- `digest` is `sha256:` plus the lowercase hex SHA-256 of the file's raw bytes and `size` is its byte length.
  `resources/read` returns the text decoded from those same bytes, so a client can verify both.
  Claude Code binds its approval of a skill to these digests, so a pyRevit upgrade that changes a skill asks
  again.
- Markdown files only, 128 KiB per file and 256 files per skill. A skill is skipped whole, with one line on
  standard error (standard output carries only the protocol), when its folder name differs from its `name`,
  its front matter is not flat or has no description, it breaks a limit, a file is not UTF-8, or its folder holds
  anything other than listed markdown files (links, other file types). A stray file such as `.DS_Store`,
  `Thumbs.db`, `desktop.ini` or a `__pycache__` folder inside a shipped skill therefore makes the extension skip
  that skill, because its manifest must be complete; `list_skills` and `get_skill` keep serving it. There is one
  page of results; a non-empty `cursor` is refused.
  `resources/directory/read` is not offered (`directoryRead` stays false).
- The tools `list_skills` and `get_skill` and the server `instructions` are unchanged and remain the fallback for
  every client, including those that only speak the older revisions. The `instructions` (in `initialize` and in
  `server/discover`) list every skill by name, with the description for shipped skills only; the name of a user
  skill appears there when user skills are enabled, its description never. The extension itself never serves
  user skills.
- A request without the modern `_meta` keys is a legacy request by design: `server/discover` and the skills
  methods without them answer -32601, and a client that probes with `_meta`, as the specification requires,
  works. Every modern success result carries the server name and version in `_meta`.
- In the modern era `tools/call` for an unknown tool or a missing tool name is still answered as a tool result with
  `isError` (the legacy shape, plus the modern envelope) or the usual -32602, not as a new kind of protocol error,
  and a modern `ping` is answered although the revision removed it (harmless). A modern request needs a string or
  integer id: a null or fractional id is refused with -32600.
- Each answer is built fresh from the shipped folder when it is made, but skills answers carry `ttlMs` 300000,
  so a client may cache them for up to five minutes.

### Navigation links

`inspect_elements` returns an element `link` with a destination, document reference (its
`key`, title and path) and element ids. Pass that object to `navigate_revit_link` to select,
zoom to, isolate or temporarily hide the same elements. The Revit host checks that the link's
document is still open and is the active document immediately before presenting elements. If the document has closed or changed, it returns `stale_link`; activate the
intended document and inspect the elements again. Navigation only uses the fixed presentation
operation and never executes a command or changes model elements.

### Script contract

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

Printed output is captured and returned too, up to its first 64 KB (`output_truncated: true`
when there was more; the rest is dropped while the script prints). The cap counts every
character ever written, so `truncate(0)` or `seek` does not make room for more.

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
  [Run records](#run-records)): they last at least 14 days, and after that any host start or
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
  the file on disk stays unchanged unless the script writes it by other means. A family from `EditFamily` or a new document the script creates has no file yet;
  it is reported there with a `scope` statement and without a `rolled_back` field, doesn't fail
  the run, and isn't rolled back; it is discarded when closed.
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
- A transaction left open fails the run with `transaction_left_open`, and the host rolls
  back the run's group right away. If Revit refuses that rollback, for example while an
  inner transaction is still open or pending, the error keeps its type, its message gains
  the reason, and the decision is `rollback_incomplete`. The host never holds or finishes
  the script's own transactions.
- A failure in the host itself reports `host_error` with decision `rolled_back`, or
  `not_run` when it failed before the script started (for example when Revit refused to start
  the run's transaction group, or the script engine failed to start), or
  `committed` when the change set had already been kept, or `rollback_incomplete` when the
  run's rollback failed, or left the model different from before the run (an element the
  run deleted is still missing, or one it added is still there), so its changes may remain
  in the active document. A script engine that reports a failure (`engine_error`) before the
  script's first statement ran is `not_run` too.
- Every `rollback_incomplete` run, in any mode, carries `rollback_failure`: the exception
  Revit threw, the status it returned, or the element check that found the changes still in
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
  `RecursionError`; see [Deep recursion on IronPython](#deep-recursion-on-ironpython). A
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
  no timeout, outside the guard (see the limits under [The guarded run](#the-guarded-run)).
- Revit dialogs are closed automatically and reported in `dialogs`. Warnings are removed
  and reported in `failures`, and errors roll back the failing transaction.
- The guard cancels save, save as and synchronize for the run's documents while the run lasts.
  It is not a sandbox: a script can leave code behind that acts after the run.
  Closing is blocked for documents open when the run started.
  The script may close documents it creates or opens during the run.

The timeout, loop rewriting, handler narrowing, start recording and transaction tracing
above are skipped when [reckless mode](#reckless-mode) is on. Every other rule in this
section still applies.

#### Library calls refused or adapted during a run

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

### Reckless mode

Reckless mode runs agent scripts the way a pyRevit button runs its script: compiled as
submitted, with no trace function. It is for users who accept the risks below in exchange
for speed. A script that loops or calls into Python many times can run many times faster
on IronPython, where every traced line or checked loop header costs several microseconds.

It is off by default. Turn it on or off with the CLI, or set `reckless = true` under
`[agent]` in the pyRevit config:

```shell
pyrevit configs agent reckless enable
pyrevit configs agent reckless disable
pyrevit configs agent reckless          # prints the current setting
```

The host reads the setting at the start of each run, so a change applies to the next run
without reloading pyRevit. Turning it off applies at once. Turning it on applies only after
you confirm it in a Revit prompt before the next run of any mode, so a script that rewrites
the config doesn't make later runs reckless; No keeps it off until the setting is turned off
and on again or Revit restarts. A script that rewrites the config doesn't turn it on for its own run. A reckless run's
response, its `response.json` record and the compact MCP result carry `"reckless": true`,
and `get_context` reports `agent.reckless: true` while it is in force. An administrator can
pin the setting for every user of the machine; see [Admin lock](#admin-lock).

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

### Deep recursion on IronPython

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
call; see [Script contract](#script-contract)), an IronPython run's recursion limit is 500
instead of 1000, because frames with several `with` or `try` blocks overflow Revit's stack
between 750 and 900 calls when traced. A script that raises its limit is put back to 500 on
its next call, and the previous limit is restored when the script ends. CPython runs keep
their limit. The cap lives in the runner's trace function, so a script that removes it with
`sys.settrace(None)` and then raises its own limit is no longer held at 500; handler-dense
recursion past about 750 calls can then still crash Revit.

### Which Python runs the script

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

### Engine warm-up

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

### Choosing how to run a script

The CLI has three ways to get Python into Revit. They differ in who starts Revit and what the script runs against:

| Command | Revit lifetime | Target | Audience |
|---|---|---|---|
| `pyrevit run` | Starts a new Revit from a generated journal and quits it when the script ends | Model files passed on the command line or listed with `--models` | Batch automation, CI |
| `pyrevit agent run` | Injects the script into a Revit that is already running | The active document, or the one `--document` names, through the [guarded run](#the-guarded-run): approval policy and [run records](#run-records) | People and shell scripts |
| `pyrevit mcp` | Same agent host as `agent run`, reached through a stdio server | The document each call names | MCP clients such as Claude Code; started by the client, not typed by hand |

`pyrevit run` and `pyrevit agent run` share the verb but not the mechanism: `run` launches its own Revit and never touches a session you have open, while `agent run` needs a Revit with the agent runtime enabled and acts on a model open in it. `pyrevit run` is documented under [Runner commands](extensions.md#runner-commands).

`pyrevit launch` is not a fourth way to run a script. It starts a Revit session on a clone and engine without changing the attachment (see [Running several clones side by side](#running-several-clones-side-by-side)); `agent run` and `mcp` can then target that session by clone name with `--revit`.

### CLI

```text
pyrevit agent status [--json]              running Revit sessions with the agent host
pyrevit agent context [--revit=<year|pid|clone>]  get_context of a session
pyrevit agent capture [<view>] [--view-type=<ViewType>] [--mode=export|viewport|screen] [--width=<pixels>]
                  [--out=<png_file>] [--revit=<year|pid|clone>]
                  [--document=<key>] [--title=<t>]   PNG of a view, like capture_view
pyrevit agent inspect <element_id>... [--no-parameters] [--revit=<year|pid|clone>]
                  [--document=<key>] [--title=<t>]   inspect_elements
pyrevit agent lookup <api_name> [--revit=<year|pid|clone>]  lookup_revit_api
pyrevit agent run <script_file> [--mode=query|dry_run|modify] [--engine=<e>]
                  [--title=<t>] [--inputs=<json>] [--revit=<year|pid|clone>]
                  [--timeout=<seconds>] [--workspace=<folder>]
                  [--document=<key>]       in the document with that key
                                           (default: the active document)
pyrevit agent runs [--limit=<n>]           recent runs
pyrevit agent show <run_id|req-id>           request, script and response of a run, by run id or request id
pyrevit agent session (status | pause | end) [--revit=<year|pid|clone>]
pyrevit agent session request [--reason=<reason>] [--revit=<year|pid|clone>]
                                           ask the user to start a session; the CLI
                                           can't start or resume one
pyrevit mcp [--revit=<year|pid|clone>]     the MCP server (stdio); started by MCP clients
pyrevit mcp (install | uninstall) (claude | codex | chatgpt | cursor | vscode | opencode) [--project]
pyrevit mcp uninstall --all [--owned]      every client's user-level entry; --owned keeps
                                           entries that point at another pyRevit install
```

`capture`, `inspect` and `lookup` are the CLI forms of the `capture_view`, `inspect_elements` and `lookup_revit_api` tools, for clients without MCP. `capture` takes the view the way the tool does (a name, sheet number or id; the active view without one; `3d` for a temporary 3D view; `--view-type=FloorPlan` and the like keep only views of that type when a name is shared, as `view_type` does) and prints the host's answer without the image data. The host keeps the PNG under `%APPDATA%\pyRevit\agent\captures`; `--out` writes it to a file of your choice as well, and `path` in the output then names that file. `inspect` takes up to 50 element ids of one document.

`run`, `context`, `capture` and `inspect` read or change the model, so they need an [agent session](#sessions-and-the-agent-panel) like the MCP tools and are refused with `session_inactive` without one; `status`, `lookup`, `runs`, `show` and `session` are not. `run`, `capture` and `inspect` work in the active document unless `--document` names another by its key from `agent context`; `capture` still needs that document to be the active one. `--title` says what a `capture` or `inspect` is for in the agent panel, as it does for `run`.

`--timeout` defaults to 300 and is capped at 3600; [reckless mode](#reckless-mode) ignores it.
`--workspace` must be an existing local folder; network (UNC) paths are refused, and so is a folder that is a link or junction or sits behind one (the error names the link). The
check runs when the request is parsed, not at import time. Only folders that report the
reparse-point attribute (junctions, symlinks, mount points) are refused; cloud placeholder
folders such as a OneDrive root are not detected. An extension on a network share needs its module copied to a local folder before it can be used as a `workspace`. Give workspace modules unique names: the folder is last on
`sys.path`, so a name a library module has resolves to the library.

When its output is redirected to a pipe or file, the CLI writes UTF-8 without a BOM for every command. Readers must decode it as UTF-8; in PowerShell, set `[Console]::OutputEncoding = [System.Text.Encoding]::UTF8` first, or a legacy code page shows non-ASCII text as mojibake. In Windows PowerShell 5.1, `>` is equivalent to `Out-File` with no parameters, which writes UTF-16LE, so to keep the CLI's UTF-8 bytes redirect in `cmd` (`cmd /c "pyrevit ... > out.json"`) or pipe to `Out-File -Encoding utf8`. Read a BOM-less UTF-8 file with `Get-Content -Encoding UTF8`, because Windows PowerShell 5.1 otherwise decodes it with the system's active (ANSI) code page, which `[Console]::OutputEncoding` does not change.

The `agent` and `mcp` commands ship with the pyRevit CLI of the same build. An older `pyrevit`
on `PATH` doesn't know them and prints the global usage; upgrade the CLI or call the one from
the build that provides the agent runtime. If that still happens after an upgrade, another
install comes first on `PATH`: `where.exe pyrevit` in a new terminal lists every `pyrevit.exe` in the
order Windows resolves them (`pyrevit env path which` does the same on a CLI that has it), and
the first one is the one that runs. Update or uninstall that install.

### MCP server does not connect or tools are missing

Claude Code was observed not to list a server's tools after a `/mcp` reconnect when the server had failed at session start (see [issue 4018](https://github.com/pyrevitlabs/pyRevit/issues/4018)). Restart the client session after a failed connect.

Stale `pyrevit.exe` processes lock `bin\` and can block a rebuild. List them with their command lines:

```powershell
Get-CimInstance Win32_Process -Filter "Name='pyrevit.exe'" | Select-Object ProcessId,CreationDate,CommandLine
```

If you have confirmed that no client is using an `mcp` process, stop it by its process ID (`Stop-Process -Id`). Before rebuilding a repository checkout, use `dev/scripts/Stop-McpServers.ps1` only if you want to stop all MCP servers running from that clone's `bin\` folder, including servers still in use (see [Testing agent skills and library changes through MCP](#testing-agent-skills-and-library-changes-through-mcp)); the script lives under `dev/`, so it exists only in a checkout.

Builds before 7.1.0 can leave `mcp` processes running after the client closes stdin. From 7.1.0 an idle server exits as soon as stdin closes; while tool calls are still running it waits for them at most 5 minutes, then cancels them and waits at most 10 more seconds before exiting.

To check the handshake by hand from the repository root (`.\bin\pyrevit.exe` is relative to it), pipe an `initialize` request into the server and read the returned JSON line. A banner or a corrupt first frame shows up here:

```powershell
'{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}' | .\bin\pyrevit.exe mcp
```

To time the exchange, discard the output:

```powershell
Measure-Command { '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}' | .\bin\pyrevit.exe mcp | Out-Null }
```

`Measure-Command` measures start to exit, not time to the first line. On a healthy install it usually returns well under a second. Revit does not need to be running for the handshake or for local tools such as `list_skills`. Tools that need a live Revit session, such as `get_context`, fail with the error code `no_revit` when no agent host is running, with the message "No running Revit with the pyRevit agent host was found. Start Revit with '[agent] enabled = true' (pyrevit configs agent enable)."

`get_context.pyrevit.bin_stale: true` means the binaries were built from another commit than the clone; it is a rebuild hint, not a connection failure (see above).

### Run records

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
  them in Revit or close the document without saving. If the host does not find the prompt, it logs a
  warning and leaves the prompt open; the user can still approve it and the run then commits, and the
  open prompt keeps blocking other requests until it is answered. Check the model before sending the run
  again. Under policy `ask`, sending it again gets a new prompt. Only a disconnect counts: a client that
  stays connected but stops reading keeps the prompt up. A client that sends more than 16 lines or 32
  million characters while the prompt is up is treated as disconnected.
- `result.json`: present when the result was too large to return inline
- `exports\`: present when the run exported files into its `export_dir`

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

### Recorder

!!! note "pyRevit 7.2.0 or later"

    The recorder is not part of pyRevit 7.1.0.

An agent only sees a bug through what the user says afterwards. The recorder records what happens in Revit between two
explicit user actions, so the agent can read the sequence that led to a bug.

```shell
pyrevit agent record start [--no-screenshots] [--screenshot-interval=5] [--max-screenshots=20]
                           [--max-events=5000] [--max-duration=1800] [--reason=<reason>]
                           [--revit=<year|pid|clone>]
pyrevit agent record stop
pyrevit agent record status
pyrevit agent recordings [--limit=<count>]
```

The options take numbers in these ranges: `--screenshot-interval` 0 to 3600 seconds (`0` allows a screenshot at every opportunity until `--max-screenshots` is reached), `--max-screenshots` 0 to 100 (`0` takes none), `--max-events` 1 to 20000 and `--max-duration` 1 to 14400 seconds. All but the interval must be whole numbers. A value that is not a number or is outside its range is refused with the option's name.

A recording shows an agent what the user did in every open document, so starting one takes the
user's consent, apart from an [agent session](#sessions-and-the-agent-panel), which lets agents
act in chosen documents:

- **Record** in the agent panel starts a recording with the default limits.
- `pyrevit agent record start`, the pipe's `recording_start`, starts nothing by itself. It
  leaves a request with its `--reason` and limits, which the user takes or declines in the panel,
  and answers at once with `requested: true`. `record status` shows the `pending_request` until
  the user answers, the `declined_request` after a decline, and the recording once it runs. A
  new request replaces the pending one.
- With `[agent] recording_start` set to `auto`, a start from the CLI or an agent begins
  recording at once. A change to `auto` while Revit runs applies only once the user confirms it
  in a Revit prompt on reload.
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

#### Extension trace API

```python
from pyrevit import recorder

recorder.mark("my-extension", {"step": "placed sheets", "count": 12})
```

`recorder.mark(source, data)` adds a `mark` event with the JSON-serializable `data`. It does nothing
and never raises when no recording is active (`recorder.is_recording()` tells which). Without
it, the recorder still captures logger and console output.

### Testing agent skills and library changes through MCP

A change to a skill under `pyrevitlib/pyrevit/agent/skills` or to a pyrevitlib helper it describes
is best checked by running its snippets through the MCP server in a Revit started from your clone
or git worktree with `pyrevit launch <clone> <engine> <year>`. A launch uses a manifest of its own
and leaves the attachment alone; run it as a background process, since it stays up while that Revit
runs. Details are in [Running several clones side by side](#running-several-clones-side-by-side).
`pyrevit attach dev default --installed` still works for a single session, but it rewrites the shared
per-year `pyRevit.addin` that the next plain Revit start loads. The steps in between are easy to get
wrong:

1. **Rebuild only for C# changes.** C# files under `dev/` and the build pipeline under `build/`
   need a rebuild. Python under `pyrevitlib` or `dev/tests` and the skill markdown don't.
2. **Close Revit, stop the MCP servers, then rebuild.** Revit loads pyRevit from the clone's `bin\`
   and keeps its DLLs open, and each client session runs `bin\pyrevit.exe mcp` from there too.
   A build started while either runs fails with "The process cannot access the file ... because it
   is being used by another process", for example on `pyRevitLabs.Language.dll` (Revit) or
   `Colorful.Console.dll` (a server). Servers of other client sessions count too.

    ```shell
    pwsh dev/scripts/Stop-McpServers.ps1
    cd build
    dotnet run -c Debug -- --trust-cert
    dotnet run -c Debug -- local
    ```

    `--trust-cert` is needed once per Windows user and again after the certificate is renewed (about
    a year after it was created, within 30 days of expiry): `local` refuses to start until the developer
    certificate is trusted, and Windows asks you to confirm the new root, see `build/README.md`.
    `local` runs `ci` and then signs `bin\` with that certificate, so Revit loads the build without
    the unsigned add-in dialog. A plain `ci` build is unsigned.

    `-WhatIf` lists the servers without stopping them. Clients start a new server on the next
    tool call, so don't call an MCP tool between the script and the build; afterwards the
    new server starts by itself, or the client needs a reconnect.
3. **Restart Revit after a build.** Close the launched Revit and run `pyrevit launch` again. The
   "Security - Unsigned Add-In" dialog appears for unsigned builds only, such as a plain `ci`
   build; accept it with **Load Once**, because the MCP host doesn't answer before that. A `local`
   build is signed and doesn't raise it. Python-only changes need no rebuild, but they need a restart or
   reload to take effect: IronPython can `reload()` a changed module, while
   CPython keeps modules already in `sys.modules` across a pyRevit reload, see
   [Differences from IronPython](build-extensions/scripting/cpython.md#differences-from-ironpython).
   Restarting Revit loads the edits on both engines.
4. **Repeat full test runs on the other IronPython.** `ironpython` runs on 2.7.12 or 3.4.2
   depending on the engine the session was started with, while `cpython` is unaffected. Start one
   session per engine with `pyrevit launch <clone> default <year>` and
   `pyrevit launch <clone> 342 <year>`, one after the other or side by side, and select the session
   with the `revit` argument of the MCP tools. `get_context` and every run's `engine` field show the
   version in use. Run the full tests once per IronPython. Nothing is attached, so there is no
   re-attach, and the next plain Revit start is unchanged.

    If you test a single session through an attachment instead, the engine is one setting per clone:
    `pyrevit attach <clone> default --installed` selects 2.7.12 and `pyrevit attach <clone> 342
    --installed` selects 3.4.2. The switch rewrites the `.addin` manifest, so the running Revit keeps
    its engine until it is restarted (and the **Load Once** dialog appears again on an unsigned build). Attach `default`
    again, restart Revit and accept **Load Once** before continuing, and don't switch the attachment
    while other sessions share the machine.
5. **Run the snippets in scratch documents.** `run_query` rolls back changes to the active
   document, so code that edits a family or project opens its own with `app.NewFamilyDocument(template)`
   or `app.NewProjectDocument(DB.UnitSystem.Metric)` and closes it with `Close(False)` in `finally`.
   Roll back an open transaction on that document first: `Close` raises while one is open, and the
   error hides the original failure. Put back any user setting the snippet touched, such as
   `app.SharedParametersFilename`.

The [in-Revit agent tests](#in-revit-agent-tests) cover the shipped skills and the pyrevitlib side
of the automation operations on both engines.

### Running several clones side by side

`pyrevit attach` writes one `pyRevit.addin` per Revit year, so only one clone and engine can be
attached to a year at a time, and rewriting it changes what the next Revit of that year loads.
Parallel review or test sessions should not attach at all. `pyrevit launch` starts Revit with a
manifest of its own and leaves the shared one alone:

```shell
pyrevit launch <clone name or path> default 2026 --language=ENU
pyrevit launch <clone name or path> 342 2026 --isolated
pyrevit launch <clone name or path> default 2026 <model path>
```

Run it as a background process: it prints the process id, the clone, the engine and the launch
directory, stays running while that Revit runs, and deletes its temporary files when Revit exits.
Revit writes the session's journal into the launch directory, the folder of the journal it was
started with, so before deleting it the launcher copies the journal and its worker logs into
Revit's standard `%LOCALAPPDATA%\Autodesk\Revit\Autodesk Revit <year>\Journals` folder as
`journal.launch-<launch directory>.0001.txt`; Revit numbers every launch's journals from 0001, so
the plain name would replace one of your own. An `--isolated` session's journals go there too:
isolation covers pyRevit's user folder, which is removed with the launch directory, not Revit's.
A launch directory left by a killed launcher is removed later without saving its journals.
The clone may be a registered name or any path to a built clone, such as a git worktree. The
engine is `default`, a version such as `342` or `2712`, or an engine id.

- **Per-launch manifest.** Revit reads add-in manifests from the folder of the journal it is
  started with, and a manifest there replaces a standard-folder manifest with the same add-in id.
  A manifest merely sitting in the working directory is ignored, so the launcher always starts
  Revit with a journal. The shared `Addins\<year>\pyRevit.addin` is neither read nor written, and
  the session reports the clone it loaded, not the one attached.
- **Closing one session** leaves the others, and the attachment, as they were. The next plain
  start of a Revit year loads whatever is attached.
- **`--isolated`** points the session at its own pyRevit user folder (`PYREVIT_PATH_OVERRIDE`),
  seeded with a copy of the config the clone would load anyway (the clone's own config, else yours),
  so config changes, caches and logs of the session don't reach the others. A config stored in the
  clone is ignored by such a session (`PYREVIT_IGNORE_LOCAL_CONFIG`). Instance records, run records and captures stay under
  `%APPDATA%\pyRevit\agent` (`PYREVIT_AGENT_DIR`), because clients look for sessions there.
  The config the session loads decides whether the agent host starts. That is the seeded copy
  unless the machine config takes precedence: it is read-only, the launch is elevated on an
  all-users install, or nothing was seeded. Without `[agent] enabled = true` the session stays
  unregistered for MCP, and the launch summary prints an `Agent Host:` line saying so and naming
  the machine config when that is the file to edit.
- **Model.** An optional model path after the year, such as
  `pyrevit launch dev default 2026 C:\Models\Tower.rvt`, is checked before anything is prepared
  and opened when Revit starts: the launch journal opens it the way Revit records a model passed
  on its command line, since Revit doesn't take a model and a journal together. Revit's own
  dialogs while opening, such as worksets or an upgrade, are left to the user. A path with
  characters outside ASCII is refused: Revit 2026 did not find such a model when the journal named
  it and stopped on "Failed to open document". Open that model once the session is up.
- **Unsigned Add-In dialog.** The signing of `bin\` by a `local` build removes the dialog; for an
  unsigned (`ci`) build accept **Load Once**.

Each instance record, and so `list_revit_instances`, carries `clone`, `clone_path`, `engine`,
`engine_version`, `commit`, `branch`, `config_root` and `per_launch`; `get_context` reports the same
under `pyrevit`. `branch` is the checked-out branch of a git clone, a git worktree included, or
the branch a clone deployed from an image was made from. The `revit` selector of the MCP tools and of `pyrevit agent` accepts a clone name or
path besides a year or process id, so two Revit 2026 sessions on different clones are told apart by
`revit: "<clone name>"`. A clone whose name is a number is selected as `clone:<name>`, because a bare
number is a process id or a year. When several sessions match, `ambiguous_revit` lists each with its clone and
engine; pick one by clone name, or by process id when one clone runs in several sessions.

## Design

### Architecture

```text
 Claude Code / Codex / Cursor / VS Code / OpenCode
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
refuses to send a request unless the registered name has that form (the older
`pyrevit-agent-<pid>` form is still accepted for one release), the process serving the pipe is
the Revit recorded in the instance file, and that process runs as the current user (compared by
user SID, so an elevated Revit of the same user matches). A process whose owner can't be read is
refused with its own message. Whether a non-elevated CLI can read an elevated process's owner is
unverified; the host never runs elevated. This keeps a request from reaching a pipe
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

### Existing pieces this builds on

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

### Where the code lives

| Area | Contents |
|---|---|
| `dev/pyRevitLabs.PyRevit.Runtime/Agent/` | Host, dispatcher, pipe server, run guard, approval and isolate preview, script runner, inspector, API lookup; sessions, change awareness, and the agent panel with its activity log and its grant to give agents access (`AgentUserGrant`). It lives in the runtime so it can call `ScriptExecutor` directly; every per-year runtime build shares the source. The panel's view is XAML embedded in the runtime and loaded at run time, so the per-year builds need no WPF markup compilation. |
| `pyRevitCore` `pyRevit.panel/Agent Panel.smartbutton` | Opens the agent panel; hides itself while the host is disabled. |
| `pyRevitAssemblyBuilder` `SessionManagerService` | Starts, refreshes or stops the host on every `LoadSession` to match the config. |
| `pyrevitlib/pyrevit/agent/` | In-engine runner: executes the agent source, captures output, serializes `result`. Must stay parseable by IronPython 2.7, IronPython 3.4 and CPython 3. |
| `pyRevitLabs.PyRevit` `PyRevitConfigs` | `Get/SetAgentEnabled`, `Get/SetAgentPolicy`, `Get/SetAgentEngine`, `Get/SetAgentSessionStart`, `Get/SetAgentReckless`, `Get/SetAgentUserSkillsEnabled`, `Get/SetAgentTabHighlight`. |
| `pyRevitCLI` | `PyRevitAgentClient` (discovery and pipe protocol), `PyRevitCLIAgentCmds` (`agent`, `configs agent`, `mcp install` and `uninstall`), `PyRevitMcpServer` (`pyrevit mcp`). |
| `pyRevitDevTools` `Debug.panel/Agent Tests.pulldown` | In-Revit end-to-end tests that drive the host through `AgentHost.HandleRequest`. |
| `dev/pyRevitLabs.PyRevit.Runtime/Agent/AgentRecorder*.cs`, `AgentRecording*.cs` | The [recorder](#recorder): facade, Revit event watch, and the Revit-free consent, store and reader (the reader is also compiled into `pyRevitCLI` for `get_recording`). |
| `dev/pyRevitLabs/tests/pyRevitLabs.PyRevit.Runtime.Agent.Tests` | Unit tests of the run guard against Revit test doubles, and of the parts with no Revit dependency: sessions, the activity log, change awareness, the panel's view models, and the recording consent, store, reader, limits and throttle; run in CI. |

### Pipe protocol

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
[Sessions and the agent panel](#sessions-and-the-agent-panel). Only a line that isn't JSON is
`parse_error` (-32700). A parameter of the wrong JSON type, or a `capture` width outside
320-2400, is `invalid_params`. Any other unexpected failure is `internal_error` with
`data.outcome` `unknown`, because the work may already have run. When a failed `capture`
could not be rolled back either, the details also carry `rollback_failure`.

### What became of a request that got no answer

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

### The guarded run

Every run executes in one ExternalEvent callback on the Revit main thread:

1. **Arm guards** (only while the run is active):
    - `DocumentSynchronizingWithCentral`, `DocumentSaving` and `DocumentSavingAs` are cancelled for documents open when the run started and for documents the script creates or opens during the run, when Revit marks the event cancellable.
      `DocumentClosing` is cancelled only for documents open when the run started.
      The script may close documents it creates or opens during the run; save is cancelled while the run lasts.
      After the guard is disposed, a committed or unchanged modify run's documents join the session; after any other run, the host closes the ones still open in the background without saving, and documents with an open view are left open.
    - `DialogBoxShowing` is captured and dismissed.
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
- Sessions and the recorder's consent are consent steps, not isolation. A session limits which
  documents a request may name and which documents a run may change, not what a script reads:
  a script can read any open document through the Revit API. Starting or resuming a session,
  adding a document and starting a recording need the agent panel's grant, and no public API
  gives that access, so a plain call left behind by a run can't grant it, and the attempt
  shows in the panel's activity log. Code that reads pyRevit's non-public state through
  reflection still can: a resume made with the panel's grant is logged like any other, and
  one made by writing the session's state directly is not logged.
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
  and block other requests. Four connections can be open at once; a fifth client waits for one to
  close, up to the CLI's 10-second connect timeout. Keep runs short, and run one agent per Revit.
- ExternalEvents only fire while Revit is idle, so a busy Revit returns `revit_busy`
  after 30 seconds. The error names Revit's open windows and whether an earlier agent
  request is still running: a modal dialog Revit shows while idle, such as the save
  reminder, isn't part of any run and blocks every request until the user answers it.
  `get_context` doesn't wait the full timeout for that: once Revit's main window is disabled by a
  modal dialog and the request has not started for about 1.5 seconds, it answers `revit_busy`, says
  that a modal dialog is open and names the open windows. This also covers a dialog that has no
  owner window, such as an add-in window shown with `set_owner=False`.
  The refused request is discarded and never runs after the dialog closes; see
  [What became of a request that got no answer](#what-became-of-a-request-that-got-no-answer).
- A rollback must not touch committed work, but rolling back a dry run once undid the
  previous committed run as well (that run used `StairsEditScope`; Revit's journal logged
  `UndoElement::simplify PROBLEMS`). The host remembers a sample of the elements each
  committed run created and checks them after every rollback and before every run; a
  loss comes back as `warnings` in the run result.
- A rollback can report success and still leave the model changed. In a workshared local
  bound to a central model, deleting or changing elements the local doesn't own makes Revit
  borrow them while the script's transaction commits. That flushes Revit's undo stack under
  the run's open group, whose `RollBack()` then still returns `RolledBack`.
  After every rollback the
  host therefore checks the run's change set against the model: an element the run deleted
  that is still missing, or one it added that is still there, makes the run
  `rollback_incomplete` with `status: error`, for dry runs and queries too, also when the
  group had already ended before the rollback was requested. Elements the run created
  itself don't count as deleted: loading a family creates elements Revit never reports as
  added, and overwriting the family later reports them as deleted. When the run reported
  an added element, only deleted ids up to the highest id left in the model after the
  rollback count as elements that existed before the run; a run that reported none counts
  every missing deleted element. The host can't undo the
  changes then, and the borrowed ownership stays with the local; the user has to
  undo in Revit or close the document without saving. The check does not cover
  modifications: the host records no state from before the run, so a script that only
  changes elements it doesn't own is reported `rolled_back` even if the changes stay. Run
  dry runs of destructive or modifying scripts on a detached or non-workshared copy.
- Revit regeneration inflates change sets: two new walls can report 100+ modified
  elements (rooms, tags, paths of travel, schedules). The MCP tools therefore return only
  counts, categories and the first 20 added, modified and deleted elements; the longer
  sample is in `get_run`.

### Decisions and known limits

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
  [Running several clones side by side](#running-several-clones-side-by-side).
- **Library guards are not a sandbox.** They refuse specific pyrevitlib calls while a run is active
  (see [Script contract](#script-contract)); code that reaches the same effect through .NET is not
  affected.
- **Uninterruptible calls.** A single blocking call can't be stopped on any engine; `run_hung`
  releases the caller. See the timeout rules in [Script contract](#script-contract).
- **`null` tool arguments.** A `null` argument is `invalid_params` unless the
  property's schema lists `null`; see
  [What became of a request that got no answer](#what-became-of-a-request-that-got-no-answer).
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

## In-Revit agent tests

The pyRevitDevTools extension has an **Agent Tests** pulldown under *pyRevitDev > Debug*. Its buttons
drive the host from inside Revit through `AgentHost.HandleRequest`, which runs the same JSON-RPC
requests the pipe carries synchronously on the Revit main thread. A command can't use the pipe
itself: the pipe executes requests through an ExternalEvent that never fires while a command runs.

| Button | Covers |
|---|---|
| Run Agent Tests | `get_context`, `inspect_elements`, `show`, `capture`, `lookup_api`; what each request refuses (invalid parameters, unsupported or closed views); query runs on both engines (results, error lines, timeouts, workspaces, records, dismissed dialogs); modify runs (decisions, change sets, rollback, open transactions, save and export blocks, other documents, documents a run keeps open, warnings, `readonly`, a policy changed during the run or outside Revit); the agent settings; sessions (start, pause, end, requests, the wrong document, added documents, automatic sessions, closing documents); change awareness; the agent panel (pane, log, refused runs, closing it pauses the session); the real named pipe (`ping`, `lookup_api`, errors, `revit_busy` while a command runs) |
| Run Agent Tests (CPython) | The same tests started from a CPython command, which also checks that the command survives nested agent runs |
| Run Agent Library Tests | The shipped and user skills, `lookup_pyrevit_api` and `list_automation` through a short-lived `pyrevit mcp` process, and the pyrevitlib side of the automation operations on both engines |
| Run Agent Approval Tests | The `ask` prompt's *Keep* and *Discard*. The prompt is a native Windows message box that `DialogBoxShowing` can't answer, so a helper thread presses the button; if a prompt stays on screen, click the button its title names |

The tests create two scratch projects in the temp folder, make sessions start in the panel and
start one on the scratch project, and set the policy to `auto` (or `ask` for the approval tests) while they run.
Starting, resuming and adding to a session need the agent panel's grant, so the tests read it
from the panel's private state to stand in for the user's click, and they need the panel
registered: restart Revit if pyRevit was attached after it started. They also answer the
prompt that confirms `session_start = auto`.
Then they end their session, close the projects without saving, reactivate the document that was
open before, and restore the policy and the session setting. They refuse to start while an agent
session the user started is open, so end yours in the panel first; one that started
automatically is ended for them. The settings tests change the real pyRevit config and
put every value back. The pipe tests are skipped when the host is disabled, and the other tests have
only been run with it enabled.
Keep the mouse off the Revit window until the tests finish. When the tests switch documents under
an open tooltip, Revit 2025 can end with "An unrecoverable error has occurred": WPF's tooltip
code meets a window Revit has just re-created, and nothing in Revit can catch the exception.
Each test is written to `%TEMP%\pyrevit-agent-tests.log` before it starts, so if Revit ever hangs, the
last line of that file names the test that was running.

`run_automation`, `navigate_revit_link` and the hints the MCP server adds to run errors call back
into Revit through the pipe, which can't answer while a command runs, so these buttons don't cover them.
