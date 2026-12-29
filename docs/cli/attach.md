# Attach to Revit

`pyrevit` can detect the exact installed Revit versions on your machine. You can use the commands below to attach any pyRevit clone to any or all installed Revits. Specify the clone to attach and the engine. The syntax of the commands on this page is in the command reference, under [`attach`](reference.md#attach), [`attached`](reference.md#attached), [`switch`](reference.md#switch) and [`detach`](reference.md#detach).

```powershell
$ pyrevit attach dev default --installed    # attach `dev` clone to all installed Revits using the default engine
$ pyrevit attach dev 342 --installed        # attach `dev` clone to all installed Revits using the IronPython 3.4.2 engine
$ pyrevit attach dev default 2026           # attach `dev` clone to Revit 2026 using the default engine
```

- `<engine_version>`: the id of a runtime engine, see [Engines](../runtime/engines.md)
- `--allusers`: attach for all users. The manifest is written to the all-users add-ins folder instead of `%APPDATA%\Autodesk\Revit\Addins`. See [Where Revit loads add-ins from](../help/installation-issues.md#where-revit-loads-add-ins-from)
- `--attached`: This option is helpful when updating existing attachments e.g. specifying a new engine but keeping the same attachments as before

A year whose Revit is not installed is attached anyway, with a warning that the attachment takes effect once that Revit is installed. A clone without binaries, such as one made with `--skip-bin`, is attached with a warning that names the missing engine file; `pyrevit clones update <clone_name>` downloads them.

List all the attachments:

```powershell
$ pyrevit attached

==> Attachments
dev | Product: "2026.1 Update" | Engine: DEFAULT (2712) | Path: "C:\pyRevit\dev"
```

An attachment for all users ends with `| AllUsers`.

You can also switch between the attached clones using the switch command:

```powershell
$ pyrevit switch main
```

The switch command will detect all the existing attachments and will remap them to the new clone using the same engine.

Detaching pyRevit from a specific Revit version or all installed:

```powershell
$ pyrevit detach --all
$ pyrevit detach 2026
```

Detaching a year whose Revit is not installed also removes that year's add-ins folder when nothing else is left in it.
