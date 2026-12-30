# Doctor, launch and update

The syntax of the commands on this page is in the command reference, under [`doctor`](reference.md#doctor), [`launch`](reference.md#launch) and [`update`](reference.md#update).

## Repair an installation with `doctor`

`pyrevit doctor` removes what a broken or half-removed installation leaves behind. Close Revit first: without `--dryrun` the command stops when `Revit.exe` is running.

```powershell
$ pyrevit doctor --list                    # list the doctor commands
$ pyrevit doctor purge-all --dryrun        # report what would be removed, change nothing
$ pyrevit doctor purge-all                 # remove it
```

| Command | What it does |
|---|---|
| `purge-installs` | Cleans up records of old installations from the registry |
| `purge-files` | Deletes install and data folders, Revit add-in manifests and PATH entries |
| `purge-all` | Runs `purge-files` and `purge-installs` and removes MCP registrations |

| Option | Effect |
|---|---|
| `--dryrun` | Reports what would be removed without changing anything |
| `--force` | Also purges uninstall entries whose install is still present (`purge-installs`, `purge-all`) |
| `--keep-config` | Keeps `pyRevit_config.ini`. Without it the file is backed up to Documents and deleted (`purge-files`, `purge-all`) |
| `--keep-extensions` | Keeps the Extensions folder in the pyRevit data folders. Without it the folder is backed up to a zip in Documents and deleted (`purge-files`, `purge-all`) |

When pyRevit is broken or not installed, download `pyrevit-doctor.exe` from the [releases page](https://github.com/pyrevitlabs/pyRevit/releases) and run it on its own. It takes the same commands and options and needs the .NET 8 runtime or newer.

## Start Revit on a clone with `launch`

`pyrevit launch` starts Revit on a pyRevit clone and engine without changing the attachment. The command stays running while Revit runs and removes its temporary files when Revit exits.

A launched session loads the clone's loader and the add-ins that ship with Revit, not the add-ins installed in the `Addins` folders under `%APPDATA%` and `%PROGRAMDATA%`, as with [a `run` session](run.md#add-ins-in-a-run-session).

```powershell
$ pyrevit launch dev default 2026                    # the dev clone on the default engine
$ pyrevit launch dev default 2026 --isolated         # the default engine, with its own config folder
$ pyrevit launch dev default 2026 --isolated --filelogging   # and a runtime log
$ pyrevit launch "C:\pyRevit\dev" default 2026 "C:\Models\Test.rvt"
```

The command prints the session it started; the report below is the output of the isolated example above. With `--isolated`, `Config Root` is the session's own config folder: Revit runs with `PYREVIT_PATH_OVERRIDE` set to it, so settings changed in that session stay there and are deleted with the launch directory when Revit exits; copy any you need before closing Revit. An elevated Revit of an all-users install reads and writes the machine-wide config in `%PROGRAMDATA%\pyRevit` instead, and a machine-wide config with the Windows read-only attribute is used by every session, elevated or not, so an isolated session does not protect those settings (see the [configuration file](../teams/configuration-file.md)). `Agent Host` appears only for isolated launches. It says whether the agent host is enabled in the config the session uses, and which config to change when it is not. An `Agent Reckless` line follows when [reckless mode](../agents/approval.md#reckless-mode) is on for the session. Revit's own console messages can follow:

```text
==> Launched Revit
Process Id: 8924
Product: 2026.1 Update | Version: 26.1.0.35 | Build: 20250519_1515(x64) | Language: 1033 | Path: "C:\Program Files\Autodesk\Revit 2026\"
Clone: dev | Branch: "develop" | Version: "7.2.0.26332+1140" | Path: "C:\pyRevit\dev"
Engine: DEFAULT (2712)
Launch Directory: "C:\Users\<user>\AppData\Local\Temp\pyrevit\launch\b706c39202294487945ac357f1baaaa7"
Config Root: "C:\Users\<user>\AppData\Local\Temp\pyrevit\launch\b706c39202294487945ac357f1baaaa7\pyRevit"
Agent Host: enabled
```

| Argument | Meaning |
|---|---|
| `<clone_name_or_path>` | Name of a registered clone, or the path of a clone |
| `default` or `<engine_version>` | The default engine, or an engine id from [Engines](../runtime/engines.md) |
| `<model_file>` | Model file Revit opens once it has started |
| `--isolated` | Gives the session its own pyRevit folder, seeded with a copy of the current config. It loads extensions from the extension search paths in that config, but not from `%APPDATA%\pyRevit\Extensions` unless that is one of them |
| `--filelogging` | Turns file logging on in that config, so [`pyrevit agent log`](../agents/cli.md#reading-a-sessions-log) can print the session's runtime log. Needs `--isolated`. The launch is refused when the session loads the machine config instead: set `[core] filelogging = true` there and leave the option out |
| `--language=<code>` | Revit UI language code, for example `ENU` |

## Refresh CLI data with `update`

`pyrevit update` updates the remote resources the CLI uses, such as the Revit product information. It does not update pyRevit itself: use [`pyrevit clones update`](clones.md) and [`pyrevit extensions update`](extensions.md) for that.
