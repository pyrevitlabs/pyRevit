# Skills

This page is for agent authors and for users who install the shipped skills into their coding agent.

The guidance agents read lives in markdown, not in the CLI, so it can change without a
rebuild:

- `pyrevitlib/pyrevit/agent/skills/INSTRUCTIONS.md` is the short entry text the MCP
  server sends on `initialize`. `{skills}` is replaced with the list of skills. Keep it last,
  and the text before it under 4,096 characters: Claude Code keeps only that much of a
  server's instructions, and `list_skills` gives back a list cut short. Keep the first 512
  characters self-contained: Codex keeps only those. `{install_hint}` is replaced with one line,
  "Skills are also available as files: run `pyrevit agent skills install` (add `--target=claude` for Claude Code).", or with nothing.
- Each skill is a folder with a `SKILL.md` that starts with `name` and `description`
  front matter, and may hold more markdown files. What a skill line may contain is set by
  [Agent skill content](../contribute/agent-skills.md).

The table lists the shipped skills by the people an agent works for. `revit-scripting`, the core
contract for raw Revit API scripts, applies to every role.

| Role | What the agent does for them | Shipped skills |
|---|---|---|
| Project user (modeller, drafter) | Queries and changes the project model: elements, views, sheets, tags, dimensions, schedules | `modeling`, `views`, `drawings`, `scheduling`, `revit-files` |
| Content creator (family author) | Builds and edits the families project users place | `family-editing`, `family-geometry` |
| Extension developer | Writes pyRevit buttons and extensions and tests them | `extension-authoring`, `pyrevit-library` |
| BIM manager or coordinator | Checks models against office standards and reports across models; the [configuration](configuration.md#configuration) is theirs to set | `scheduling`, `revit-files`, `pyrevit-library` |
| pyRevit contributor | Changes pyRevit itself | No role-specific skill; see [Testing agent skills and library changes through MCP](../testing.md#testing-agent-skills-and-library-changes-through-mcp) |

Agents read a skill with `get_skill(name)`, and other markdown files in its folder with
`get_skill(name, file)`. `list_skills` reports each skill's source and SHA-256 digest before
the agent reads it. The server loads only shipped skills by default. Enable user skills with
`pyrevit configs agent skills enable` to load folders from `%APPDATA%\pyRevit\agent\skills`.
Those folders are trusted-account guidance, not organizational policy: a same-name user skill
is ignored, and user guidance cannot replace shipped safety instructions or host enforcement.
Names, descriptions, files and paths are bounded and validated; reparse-point paths are ignored.

### Installing the skills as files

Coding agents that read skill folders ([opencode](https://opencode.ai/docs/skills/), [Codex](https://learn.chatgpt.com/docs/build-skills), [Antigravity](https://antigravity.google/docs/skills), Cursor, [VS Code](https://code.visualstudio.com/docs/agent-customization/agent-skills), [Claude Code](https://code.claude.com/docs/en/skills), [GitHub Copilot](https://docs.github.com/en/copilot/how-tos/copilot-cli/customize-copilot/add-skills))
can load the shipped skills from disk instead of calling `get_skill`. Copy them with:

```
pyrevit agent skills [(-h | --help)]
pyrevit agent skills install [--scope=<project|user>] [--target=<targets>] [--path=<folder>] [--force] [--prefix] [(-h | --help)]
pyrevit agent skills status [--json] [--scope=<project|user>] [--target=<targets>] [--path=<folder>] [(-h | --help)]
pyrevit agent skills uninstall [--scope=<project|user>] [--target=<targets>] [--path=<folder>] [--force] [(-h | --help)]
```

`--scope=user` (default) writes into the user profile, so the skills apply to every project, and
cannot be combined with `--path`. `--scope=project` writes below `--path`, the project root (default: the
current folder), and never into the skills folder itself, which `--path` may not be. Giving `--path`
without `--scope` selects the project scope. The user folder comes from the Windows profile API, so
`USERPROFILE` or `HOME` overrides are ignored and a user-scope run always targets the real profile.
`--target` takes a comma-separated list; the default is `agents`. `--target=all` means every target in the table below, including any added later; when `all` is among the names, every target is selected and the other names are redundant (`--target=claude,all` is the same as `--target=all`). `install` never warns about duplicate copies; run `status` for that warning. For each of OpenCode, Cursor and VS Code, `status` scans every skills folder that client reads in the chosen scope, not only the selected targets, and reports how many skills it would read from more than one folder, with the folder paths (it does not name the skills). `status` skips it when every target is selected, because `all` installs those copies on purpose.

| Target | Project folder | User folder | Read by |
|---|---|---|---|
| `agents` | `.agents/skills` | `~/.agents/skills` | [opencode](https://opencode.ai/docs/skills/), [Codex](https://learn.chatgpt.com/docs/build-skills), [Antigravity](https://antigravity.google/docs/skills) (project), Cursor, [VS Code](https://code.visualstudio.com/docs/agent-customization/agent-skills) (local sessions), [GitHub Copilot](https://docs.github.com/en/copilot/how-tos/copilot-cli/customize-copilot/add-skills) |
| `antigravity` | `.agents/skills` | `~/.gemini/config/skills` | [Antigravity](https://antigravity.google/docs/skills) |
| `claude` | `.claude/skills` | `~/.claude/skills` | [Claude Code](https://code.claude.com/docs/en/skills), [opencode](https://opencode.ai/docs/skills/), Cursor, [VS Code](https://code.visualstudio.com/docs/agent-customization/agent-skills), [GitHub Copilot](https://docs.github.com/en/copilot/how-tos/copilot-cli/customize-copilot/add-skills) (project) |
| `copilot` | `.github/skills` | `~/.copilot/skills` | [VS Code](https://code.visualstudio.com/docs/agent-customization/agent-skills), [GitHub Copilot](https://docs.github.com/en/copilot/how-tos/copilot-cli/customize-copilot/add-skills) |
| `opencode` | `.opencode/skills` | `~/.config/opencode/skills` | [opencode](https://opencode.ai/docs/skills/) |

With `COPILOT_HOME` set, the user folder of `copilot` is the `skills` folder inside it, because GitHub
Copilot replaces `~/.copilot` with that folder. It must be an absolute path inside your profile,
otherwise `copilot` reads `failed` and the other targets still run. For VS Code, use `agents` then.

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
  `--target=claude`. In user scope the `claude` target always writes to `~/.claude/skills`; while `CLAUDE_CONFIG_DIR` is set,
  Claude Code may read another folder, and the user-scope `install`, `status` and `uninstall` say so.
- The server adds one line to its instructions, "Skills are also available as files: run
  `pyrevit agent skills install` (add `--target=claude` for Claude Code).", when `initialize` (or `server/discover`) finds no pyRevit-owned copy of the
  shipped skills, for any target, in its working folder or the user profile. It looks for a valid marker in the
  first 256 folders of each skills folder and reads no skill files, so a stale or edited copy counts as
  installed. The working folder is whatever the client launched the server with, often not your project, so
  the line can be shown or hidden wrongly: it is a hint, not a check. A check that fails, for example on a
  skills folder behind a link, hides the line and never fails the call.

Installed copies are guidance, not policy: they cannot carry or change approvals and cannot change host
policy. The MCP tools `list_skills` and `get_skill` and the server instructions remain the
fallback for every client; the instructions differ only by the install line above.

### Skills over MCP

`pyrevit mcp` speaks two protocol revisions on one process, chosen per request:

- **2025-06-18** (with the fallbacks 2025-03-26 and 2024-11-05): a client that sends `initialize` gets the
  stateful behavior and result shape of earlier releases. Its `instructions` are the current text, which adds the
  install line when no installed copy is found.
- **2026-07-28**: a request whose `params._meta` carries `io.modelcontextprotocol/protocolVersion` and
  `io.modelcontextprotocol/clientCapabilities` is answered statelessly; there is no handshake. A client probes
  with `server/discover` and falls back to `initialize` when that fails. `supportedVersions` is exactly
  `["2026-07-28"]`; another requested version gets error -32022 with the supported list (the echoed `requested` value is cut to 256 characters), and a missing `_meta`
  key gets -32602. Results carry `resultType: "complete"`, and `server/discover`, `tools/list`, `resources/list`,
  `resources/read` and the skills results also carry `ttlMs` (300000) and `cacheScope` (`public`, except `server/discover`, which is always `private` because its instructions carry the install line, and `tools/list`, which lists skill names and is `private` once user skills are enabled).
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
  anything other than listed markdown files (links such as junctions and symlinks, other file types). A stray file such as `.DS_Store`,
  `Thumbs.db`, `desktop.ini` or a `__pycache__` folder inside a shipped skill therefore makes the extension skip
  that skill, because its manifest must be complete; `list_skills` and `get_skill` keep serving it. There is one
  page of results; a non-empty `cursor` is refused.
  `resources/directory/read` is not offered (`directoryRead` stays false).
- The tools `list_skills` and `get_skill` and the server `instructions` remain the fallback for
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
