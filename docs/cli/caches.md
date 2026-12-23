# Caches

The syntax of the commands on this page is in the command reference, under [`caches`](reference.md#caches).

Cache files are stored under `%APPDATA%\pyRevit\<revit-year>`, or under the folder that `PYREVIT_PATH_OVERRIDE` names when it is set (see [Trying CLI commands without touching your own setup](../dev-guide.md#trying-cli-commands-without-touching-your-own-setup)). You can clear all or specific Revit version caches:

```powershell
$ pyrevit caches clear --all    # clear all caches for all Revits
$ pyrevit caches clear 2026     # clear all caches for Revit 2026
```

!!! warning ""

    Revit keeps the cache files locked while it runs, so `caches clear` first ends the running Revit processes of that year, without giving users a chance to save. With `--all`, that is every year that has a cache folder. Save and close Revit before clearing its caches.

### Clearing BIM360 Caches

You can also use the pyRevit CLI to clear local BIM360 caches for the installed Revit versions. The cache is the `CollaborationCache` folder under `%LOCALAPPDATA%\Autodesk\Revit\Autodesk Revit <revit-year>`, or, from Revit 2024, the folder that `CacheLocation` in the `[CloudModelCache]` section of `Revit.ini` names. When that folder does not exist, the command clears the default `CollaborationCache` folder instead:

```powershell
$ pyrevit caches bim360 clear --all    # clear all bim360 caches for all Revits
$ pyrevit caches bim360 clear 2026     # clear all bim360 caches for Revit 2026
```

!!! warning ""

    Like `caches clear`, `caches bim360 clear` ends the running Revit processes of each year whose cache it deletes, without giving users a chance to save. It ends only the processes of that year, so when several Revit years name the same cache folder, close every Revit that uses it before clearing.
