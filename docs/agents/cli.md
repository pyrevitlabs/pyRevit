# CLI workflows

This page is for people who drive the agent runtime from a shell instead of an MCP client. The usage of every command is in the [command reference](../cli/reference.md).

## Choosing how to run a script

The CLI has three ways to get Python into Revit. They differ in who starts Revit and what the script runs against:

| Command | Revit lifetime | Target | Audience |
|---|---|---|---|
| `pyrevit run` | Starts a new Revit from a generated journal and quits it when the script ends | Model files passed on the command line or listed with `--models` | Batch automation, CI |
| `pyrevit agent run` | Injects the script into a Revit that is already running | The active document, or the one `--document` names, through the [guarded run](../agent-runtime-guard.md#the-guarded-run): approval policy and [run records](records.md#run-records) | People and shell scripts |
| `pyrevit mcp` | Same agent host as `agent run`, reached through a stdio server | The document each call names | MCP clients such as Claude Code; started by the client, not typed by hand |

`pyrevit run` and `pyrevit agent run` share the verb but not the mechanism: `run` launches its own Revit and never touches a session you have open, while `agent run` needs a Revit with the agent runtime enabled and acts on a model open in it. `pyrevit run` is documented under [Runner commands](../extensions.md#runner-commands).

`pyrevit launch` is not a fourth way to run a script. It starts a Revit session on a clone and engine without changing the attachment (see [Running several clones side by side](../dev-guide.md#running-several-clones-at-the-same-time)); `agent run` and `mcp` can then target that session by clone name with `--revit`.

## Commands

The usage of every command is in the [command reference](../cli/reference.md#agent). What each does:

| Command | What it does |
|---|---|
| `pyrevit agent status` | Lists the running Revit sessions with the agent host; `--json` prints it as JSON |
| `pyrevit agent context` | Prints `get_context` of a session |
| `pyrevit agent capture` | Saves a PNG of a view, like `capture_view` |
| `pyrevit agent inspect` | Describes elements by id, like `inspect_elements` |
| `pyrevit agent new-project` | Creates a project from a template, saves it and opens it, like `create_project` |
| `pyrevit agent new-family` | Creates a family from a template, saves it and opens it, like `create_family` |
| `pyrevit agent open` | Opens an existing project or family, like `open_document` |
| `pyrevit agent lookup` | Looks up a Revit API type or member, like `lookup_revit_api` |
| `pyrevit agent run` | Runs a script file in a Revit session, as `query`, `dry_run` or `modify`; the document defaults to the active one. It prints the result and output within the same [inline limits](tools.md#calls-and-results) as the MCP tools. A script that needs a larger result reads `result` from `response.json` in the printed `run_dir`, or the file `result_path` names when the result was over the host's 262,144-character limit; `result_note` says which. `response.json` also holds `os_user` and `revit_user`, so pass on only the fields you need |
| `pyrevit agent runs` | Lists recent runs |
| `pyrevit agent show` | Prints the request, script and response of a run, by run id or request id, and `result.json` when the host saved the result there |
| `pyrevit agent log` | Prints the [runtime log](#reading-a-sessions-log) of a session |
| `pyrevit agent session` | Shows, pauses or ends the session, or asks the user to start one; the CLI can't start or resume one |
| `pyrevit agent record`, `pyrevit agent recordings` | Start, stop and list [recordings](records.md#recorder) |
| `pyrevit agent setup` | Connects pyRevit to the AI apps on this machine in one step; see [Get started](get-started.md) |
| `pyrevit mcp` | The MCP server on stdio, started by MCP clients |
| `pyrevit mcp install`, `pyrevit mcp uninstall` | Register or remove the server in an MCP client's config; `--all --owned` keeps entries that point at another pyRevit install |

`capture`, `inspect` and `lookup` are the CLI forms of the `capture_view`, `inspect_elements` and `lookup_revit_api` tools, for clients without MCP. `capture` takes the view the way the tool does (a name, sheet number or id; the active view without one; `3d` for a temporary 3D view; `--view-type=FloorPlan` and the like keep only views of that type when a name is shared, as `view_type` does) and prints the host's answer without the image data. The host keeps the PNG under `%APPDATA%\pyRevit\agent\captures`; `--out` writes it to a file of your choice as well, and `path` in the output then names that file. `inspect` takes up to 50 element ids of one document.

`new-project`, `new-family` and `open` are the CLI forms of the [`create_project`, `create_family` and `open_document`](tools.md#creating-and-opening-documents) tools. `new-project` takes its template with `--template`; `new-family` takes an optional `.rft` template before the path. Relative paths are resolved against the current folder.

`run`, `context`, `capture` and `inspect` read or change the model, so they need an [agent session](sessions.md#sessions-and-the-agent-panel) like the MCP tools and are refused with `session_inactive` without one; `status`, `lookup`, `runs`, `show`, `log` and `session` are not. `new-project`, `new-family` and `open` need one too, except under policy `ask`, where the approval prompt is the user's consent; see [Creating and opening documents](tools.md#creating-and-opening-documents). `run`, `capture` and `inspect` work in the active document unless `--document` names another by its key from `agent context`; `capture` still needs that document to be the active one. `--title` says what a `capture`, `inspect`, `new-project`, `new-family` or `open` is for in the agent panel, as it does for `run`.

`--timeout` defaults to 300 and is capped at 3600; [reckless mode](approval.md#reckless-mode) ignores it.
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

## Reading a session's log

A session writes a runtime log while file logging is on. The log holds the messages of every level, whatever the debug level of the session is, so INFO lines such as `Load time: ... seconds` and DEBUG lines are in it.

```powershell
$ pyrevit launch dev default 2026 --isolated --filelogging
$ pyrevit agent log --revit=dev               # the whole log of that session
$ pyrevit agent log --revit=dev --tail=50     # its last 50 lines
```

For a session you start yourself, run `pyrevit configs filelogging enable` before Revit starts. `agent log` finds sessions through the agent host, so it needs a session with the agent runtime enabled. It prints the path of the log, a file in `%APPDATA%\pyRevit\<year>`, before the lines.

## Selecting a Revit session

Each instance record, and so `list_revit_instances`, carries `clone`, `clone_path`, `engine`,
`engine_version`, `commit`, `branch`, `config_root` and `per_launch`; `get_context` reports the same
under `pyrevit`. `branch` is the checked-out branch of a git clone, a git worktree included, or
the branch a clone deployed from an image was made from. The `revit` selector of the MCP tools and of `pyrevit agent` accepts a clone name or
path besides a year or process id, so two Revit 2026 sessions on different clones are told apart by
`revit: "<clone name>"`. A clone whose name is a number is selected as `clone:<name>`, because a bare
number is a process id or a year. When several sessions match, `ambiguous_revit` lists each with its clone and
engine; pick one by clone name, or by process id when one clone runs in several sessions.
