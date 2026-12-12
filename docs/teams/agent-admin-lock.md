# Agent admin lock

This page is for IT and BIM managers who control the agent runtime on shared machines. Users see the effect in [Configuration](../agents/configuration.md).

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

A pin has the name of its `[agent]` key. The `lock` and `unlock` argument drops the underscore, and `user_skills` is `skills`: `session_start` is `sessionstart`, `recording_start` is `recordingstart`.

| Pin | Effect |
|---|---|
| `enabled` | Fixed. `false` keeps the host off whatever the user chose, `true` keeps it on. |
| `policy` | A ceiling, not a fixed value. Users get the stricter of their own policy and the pin, so a pin of `ask` still lets a user choose `readonly`, but not `auto`. |
| `engine` | Fixed. Also the default for runs that don't name one, and a run that names the other engine is refused with `engine_locked`. |
| `user_skills` | Fixed. `false` stops the MCP server loading user-authored skills. |
| `reckless` | Fixed. `false` keeps every run under the runner's in-script checks, and a run already in reckless mode returns to them at the next run. `true` turns [reckless mode](../agents/approval.md#reckless-mode) on for every user, who still has to confirm it in Revit before it applies. |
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
  CLI, the Settings window and the `userconfig.agent_*` properties alike. A `policy` pin refuses
  only values above its ceiling; a stricter policy can still be set.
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
