# Get started with agents

This page is for people who want a coding agent to work in an open Revit model. It goes from enabling the host to a first request.

Everything below is also available in Revit under **pyRevit → Settings → Agent Runtime
(MCP)**. That section enables the host, sets the policy and default engine, shows whether
the host is listening, and has one button per MCP client to register the server. The agent
runtime is independent of the Routes server and doesn't need it enabled.

The simplest way is one command. It registers pyRevit with the AI apps it finds (Claude Code,
Codex, Cursor, VS Code, opencode, GitHub Copilot), installs the skills for them in your user profile, and
enables the agent host:

```shell
pyrevit agent setup
```

It prints one line per app and what to do next: reload pyRevit or restart Revit if setup just turned
the agent host on (the host starts on the next pyRevit load), restart those apps, then ask the
assistant about the open Revit model. Running it again leaves registrations and skills already in place alone,
installs any missing skills and turns the agent host on if it is off, also with `--json`. An app
that is not found is skipped; use `--client` to set one up anyway. An app already connected to a
different pyRevit install is left alone unless you add `--force`. A skill you edited by hand is
never overwritten, and the line for that app names it and the command that replaces it
(`pyrevit agent skills install --scope=user --target=<claude|agents> --force`); `--force` on
`agent setup` only replaces another install's registration. For GitHub Copilot, setup also refreshes
skills pyRevit installed earlier with `--target=copilot`, because Copilot loads those instead of the
ones in `~/.agents/skills`; it adds none there, and names an edited one. If an administrator locks the agent host
setting, the plain output says so and the setting stays as it is. Setup also leaves the agent host
alone when run from an elevated terminal, because that can change the machine-wide setting; run
`pyrevit configs agent enable` on purpose there. `--json` prints no host note, so check it with
`pyrevit configs agent`. If `CODEX_HOME` is set, setup reads Codex's registration from it, and
writes the config file directly only when it is an absolute folder inside your profile; otherwise
use the `codex` command line tool. A relative `CODEX_HOME` blocks Codex setup until you set an absolute
folder or unset it.
`CLAUDE_CONFIG_DIR` works the same way for Claude Code: an absolute folder is read for the existing
registration, a relative one blocks Claude Code setup. Skills still go to `~/.claude/skills`, and
the line for Claude Code says Claude Code may not read them while `CLAUDE_CONFIG_DIR` is set.
Claude Code and the other apps are set up from a normal, non-elevated terminal.

Cursor, VS Code and opencode read both skill folders, so they may list each skill twice when Claude
Code is also set up. That is harmless.

The steps below do the same by hand. They register the server but do not install skills; for that
run `pyrevit agent skills install --scope=user --target=claude` for Claude Code, or
`--target=agents` for Codex, Cursor, VS Code, opencode and GitHub Copilot.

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
    pyrevit mcp install copilot       # GitHub Copilot app and CLI (~/.copilot/mcp-config.json)
    ```

    Add `--project` to register for the current directory instead (Claude Code:
    `.mcp.json`, Cursor: `.cursor/mcp.json`, VS Code: `.vscode/mcp.json`, OpenCode:
    `opencode.json[c]`, GitHub Copilot: `.github/mcp.json`). Codex only supports user-level servers.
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

    `copilot` registers one entry that the GitHub Copilot app and Copilot CLI share. Copilot in
    VS Code is a separate client, `vscode`. The entry sets `timeout` to one hour, because
    Copilot's tool timeout defaults to 30 seconds. `COPILOT_HOME` moves the user file: pyRevit
    edits it there only when it is an absolute folder inside your profile, and a relative one
    blocks the user-level registration. Copilot loads a project's servers only after you trust
    the folder. It ignores `.github/mcp.json` when the same folder has a `.mcp.json`, such as the
    one `pyrevit mcp install claude --project` writes, so the Copilot project install is refused
    there and prints what to add to `.mcp.json` by hand. A `pyrevit` entry in `.mcp.json` also
    wins over the user-level one, and without `timeout` it keeps the 30-second default.
    `pyrevit mcp install claude --project` warns when `.github/mcp.json` already lists `pyrevit`.
    `pyrevit mcp uninstall copilot --project` removes only the `.github/mcp.json` entry and fails
    while `.mcp.json` lists `pyrevit`, so remove that one by hand.
    `agent setup` counts Copilot as installed when it finds the desktop app or the `copilot`
    command; the `copilot` launcher that VS Code puts on `PATH` doesn't count.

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
   the panel opens with the agent's reason; click **Start** or **Decline**. See [Sessions and the agent panel](sessions.md#sessions-and-the-agent-panel).
   On a dedicated agent machine, set `[agent] session_start` to `auto` so the first model request starts a session. Revit asks you to confirm it once after each launch, when pyRevit loads, so answer that before leaving the machine (see [Configuration](configuration.md)).
5. **Check the connection:**

    ```shell
    pyrevit agent status
    ```

6. **Ask your agent about the model**, for example *"How many doors on Level 2 have no
   Mark?"* or *"Set the Comments of the selected walls to 'Check fire rating'"*. Changes
   show an approval prompt in Revit, with the changed elements selected and temporarily
   isolated in the active view. *Keep* commits them as one undo entry named
   `Agent: <title>`; *Discard* rolls them back.

To remove the server: `pyrevit mcp uninstall <client>`, which also says when there was no entry
to remove; for Claude Code, the `claude` tool reports that as an error. `pyrevit mcp uninstall --all` removes
the user-level entry from every client, and the pyRevit uninstaller runs it with `--owned`, which
keeps entries that point at another pyRevit install. It only cleans the profile of the account
running it, never other users' profiles, so on a shared machine each user who registered the
server removes their own entry. When that command runs elevated, it doesn't start the `claude`
or `codex` command line tools, so those two entries stay; run `pyrevit mcp uninstall claude`
(or `codex`) from a normal prompt. Project-level entries
(`--project`) are never removed automatically. To turn the host off: `pyrevit configs agent disable`.
