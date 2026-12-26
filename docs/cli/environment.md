# Environment info

Use the `env` command to get a report about the current pyRevit environment. It is the first thing to attach to a bug report. The syntax of the commands on this page is in the command reference, under [`env`](reference.md#env).

The report has one block per topic. Values between `<` and `>` below stand for your own.

#### Registered Clones

The registered clones, full git repositories and deployed copies separately. `dev` and `main` are the clone names in this example.

```text
==> Registered Clones (full git repos)
dev | Deploy: "basepublic" | Branch: "develop" | Version: "7.2.0.26332+1140" | Path: "C:\pyRevit\dev"
==> Registered Clones (deployed from archive/image)
main | Branch: "master" | Version: "7.1.0.26319+1907" | Path: "C:\pyRevit\main"
```

#### Attachments

Which clone and engine each installed Revit loads.

```text
==> Attachments
dev | Product: "2026.1 Update" | Engine: DEFAULT (2712) | Path: "C:\pyRevit\dev"
dev | Product: "2024.1.1 Update" | Engine: DEFAULT (2712) | Path: "C:\pyRevit\dev"
```

#### Extensions

The installed extensions, the search paths and the lookup sources.

```text
==> Installed Extensions
==> Default Extension Search Path
C:\Users\<user>\AppData\Roaming\pyRevit\Extensions
==> Extension Search Paths
==> Extension Sources - Default
https://github.com/pyrevitlabs/pyRevit/raw/master/extensions/extensions.json
==> Extension Sources - Additional
```

#### Installed Revit

The installed Revit versions and the running Revit instances.

```text
==> Installed Revits
2026.1 Update | Version: 26.1.0.35 | Build: 20250519_1515(x64) | Language: 1033 | Path: "C:\Program Files\Autodesk\Revit 2026\"
2024.1.1 Update | Version: 24.1.10.25 | Build: 20230830_0315(x64) | Language: 1033 | Path: "C:\Program Files\Autodesk\Revit 2024\"
==> Running Revit Instances
PID: 8924 | 2026.1 Update | Version: 26.1.0.35 | Build: 20250519_1515(x64) | Language: 1033 | Path: "C:\Program Files\Autodesk\Revit 2026"
```

#### User Environment

The Windows version, the user, the install scope and configuration file in use, and the installed .NET versions.

```text
==> User Environment
Microsoft Windows 10 [Version 10.0.26300]
Executing User: <domain>\<user>
Active User: <domain>\<user>
Admin Access: No
Install Scope: PerUser
Active Config: "C:\Users\<user>\AppData\Roaming\pyRevit\pyRevit_config.ini"
%APPDATA%: "C:\Users\<user>\AppData\Roaming"
Latest Installed .Net Framework: 4.8.1
Latest Installed .Net Runtime: 10.0.15
Installed .Net Target Packs: v4.5.2
Installed .Net SDKs: v10.0.115 v10.0.204 v10.0.303 v10.0.402 v10.0.403 v10.0.404
Active CPython Engine Version: 0
pyRevit CLI v7.2.0.26332+1140.71ed803920445cbda21ff8c9ffe6cad0101fd6d9
```

## Environment data as JSON

```powershell
$ pyrevit env --json
```

prints the same information as JSON, with these top-level keys: `meta`, `clones`, `attachments`, `extensions`, `searchPaths`, `lookupSources`, `installed`, `running`, `pyrevitDataDir`, `activeCpythonEngineVersion` and `userEnv`.

## Sharing the report

The report contains your user name and local paths. Add `--redact` to mask user names, user profile folders, server names and Git URLs before you post the report in an issue. The masking is best effort: it cannot know that a folder name or a repository path is confidential, so read the result before you share it:

```powershell
$ pyrevit env --redact
$ pyrevit env --json --redact
```

## The PATH entry of the CLI

`pyrevit env path` inspects and repairs the `PATH` entry that makes the `pyrevit` command available. `which` lists every `pyrevit.exe` on the machine and user `PATH` as stored in the registry, in the order a new terminal finds them, so the first line is the first `pyrevit.exe` that a terminal with the current `PATH` finds. In PowerShell, an alias or function named `pyrevit` runs before any executable, so it can run instead of that line, and a directory that a profile adds to `$env:PATH` can put another `pyrevit.exe` first. A terminal started by a process that began before a `PATH` change can still have the older value:

```powershell
$ pyrevit env path which
C:\Users\<user>\AppData\Roaming\pyRevit-Master\bin\pyrevit.exe
C:\Users\<user>\AppData\Local\Programs\pyRevit CLI\bin\pyrevit.exe
```

`list` prints the entries of the user `PATH`, and a `Duplicated entries:` block when an entry appears more than once:

```powershell
$ pyrevit env path list
User PATH entries:
    C:\Users\<user>\AppData\Local\Microsoft\WindowsApps
    C:\Users\<user>\AppData\Roaming\pyRevit-Master\bin
    C:\Users\<user>\AppData\Local\Programs\pyRevit CLI\bin
```

`ensure` adds a directory when it is missing, and `remove` drops every copy of it. Both compare the entry text as stored in `PATH`, ignoring case and trailing backslashes, and do not expand variables, so an entry stored as `%APPDATA%\pyRevit-Master\bin` is removed by that text, which PowerShell passes unchanged in single quotes (`'%APPDATA%\pyRevit-Master\bin'`). The second example removes an entry stored with the expanded path:

```powershell
$ pyrevit env path ensure "$env:LOCALAPPDATA\Programs\pyRevit CLI\bin" --first
$ pyrevit env path remove "$env:APPDATA\pyRevit-Master\bin"
```

`--scope` is `user` (the default) or `machine`, for `list`, `ensure` and `remove`. `--first` makes the directory the first entry of that `PATH`, so it wins over the other entries of the same scope. A terminal that receives the updated environment sees the change.
