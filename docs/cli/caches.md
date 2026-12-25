# Caches

The syntax of the commands on this page is in the command reference, under [`caches`](reference.md#caches).

Cache files are stored under `%APPDATA%\pyRevit\<revit-year>`, or under the folder that `PYREVIT_PATH_OVERRIDE` names when it is set (see [Trying CLI commands without touching your own setup](../dev-guide.md#trying-cli-commands-without-touching-your-own-setup)). You can clear all or specific Revit version caches:

```powershell
$ pyrevit caches clear --all    # clear all caches for all Revits
$ pyrevit caches clear 2026     # clear all caches for Revit 2026
```

Revit keeps the cache files locked while it runs, so save your work and close Revit before clearing its caches. While a Revit of an affected year is running, `caches clear` names its processes, deletes nothing, and exits with an error. With `--all`, the affected years are those that have a cache folder, and when no year has one, running Revit processes are ignored. A running Revit whose year the CLI cannot read, for example one running as administrator, always counts as affected, and `--force` does not end it.

`--force` ends those processes and then clears, for example in an unattended script:

```powershell
$ pyrevit caches clear 2026 --force
```

!!! warning ""

    `--force` ends the Revit processes without giving users a chance to save.

### Clearing BIM360 Caches

You can also use the pyRevit CLI to clear local BIM360 caches for the installed Revit versions. The cache is the `CollaborationCache` folder under `%LOCALAPPDATA%\Autodesk\Revit\Autodesk Revit <revit-year>`, or, from Revit 2024, the folder that `CacheLocation` in the `[CloudModelCache]` section of `Revit.ini` names. When that folder does not exist, the command clears the default `CollaborationCache` folder instead:

```powershell
$ pyrevit caches bim360 clear --all    # clear all bim360 caches for all Revits
$ pyrevit caches bim360 clear 2026     # clear all bim360 caches for Revit 2026
```

Like `caches clear`, `caches bim360 clear` refuses while a Revit of an affected year is running, and takes `--force`. The affected years are those whose cache folder exists. It checks and ends only the processes of those years, so when several Revit years name the same cache folder, close every Revit that uses it before clearing.
