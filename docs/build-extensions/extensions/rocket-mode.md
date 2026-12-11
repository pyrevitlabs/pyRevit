# Rocket mode

Rocket mode lets pyRevit reuse an IronPython engine from one click to the next, so a tool does not import its modules again on every run. The user turns it on or off in [Settings](../../get-started/configure.md#general), and it is on by default. It applies to an extension only if the extension declares that it is compatible.

## What a reused engine keeps

Without Rocket mode, every click gets a new engine. With Rocket mode, the commands of a compatible extension share one engine until pyRevit reloads.

| In a reused engine | Between two runs |
|---|---|
| Imported modules, with their module-level variables | Kept |
| Variables of the script itself | Not carried over |
| Search paths, `sys.argv`, and [runtime variables](../scripting/runtime-variables.md) such as `__revit__` | Set again |

The script file runs again on every click. A module it imports runs only the first time.

## Declare an extension compatible

Set the field in the [`extension.json`](metadata.md) file of the extension, then reload pyRevit:

```json
{
    "rocket_mode_compatible": "True"
}
```

An extension without the file or the field is not compatible, and each of its commands gets a new engine on every click.

This file is the only place that declares compatibility. The [extension catalog](../../custom_extension.md) has no such field. The **Rocket-Mode** column of the Extension Manager, which the **Extensions** button opens, shows the value of an installed extension and is empty for one that is not installed.

## What to look out for

An extension is compatible if no tool depends on its modules being imported again. Check the modules the scripts import, from `lib/` folders and from bundle folders.

### Values of one run stored in a module

A module-level variable is set when the module is first imported. A document, view, selection or output window stored there stays the one of the first run, also after the user switches or closes documents.

```python
from pyrevit import revit, DB

doc = revit.doc


def get_levels():
    return DB.FilteredElementCollector(doc).OfClass(DB.Level)
```

Read the value inside the function, or pass it as an argument:

```python
from pyrevit import revit, DB


def get_levels():
    return DB.FilteredElementCollector(revit.doc).OfClass(DB.Level)
```

The same applies to default argument values, and to anything read from `EXEC_PARAMS`, such as whether the button was Shift-clicked.

Using these values at the top level of the script file is fine, because the script runs again on every click.

### Data collected in a module

Lists, dictionaries, caches and flags in a module keep their content from earlier runs. Reset them at the start of a run, or keep them in the script. A cache of elements or element ids has to tell documents apart.

Changes made to an imported module, such as replacing one of its functions, also stay for the other buttons.

### Modules with the same name

Python remembers an imported module by its name. In a reused engine, `import helpers` returns the `helpers` module that another button already imported, even if this button has its own `helpers.py` next to its script. Give modules unique names, or put shared code in one module in the [extension `lib/` folder](structure.md).

To list the `.py` files that share a name, apart from button scripts, `config.py` and `__init__.py`, run this in PowerShell from the extension folder:

```powershell
Get-ChildItem -Recurse -Filter *.py |
  Where-Object Name -notmatch '(script|^config|^__init__)\.py$' |
  Group-Object Name | Where-Object Count -gt 1 |
  ForEach-Object { $_.Group.FullName }
```

It compares file names only. Files in packages with different names do not clash, and two packages with the same name clash even if their files differ.

### Full-frame engines

An engine gets full frames when it is created, so a [full-frame](../scripting/ironpython.md#engine-options) button in a compatible extension also has to ask for a clean engine.

### Startup and hook scripts

The [startup scripts](startup-script.md) of all compatible extensions share one engine with the startup code of pyRevit. Their module names have to be unique across extensions, so a prefix with the extension name helps.

[Hook scripts](hooks.md) run on a cached engine whether Rocket mode is on or off, so the points above apply to the modules they import.

## Other engines

- **CPython**: Rocket mode does not change which modules stay imported. One interpreter runs for the whole Revit session, so the points about modules apply to [CPython scripts](../scripting/cpython.md) with any setting.
- **C# and VB.NET**: Rocket mode has no effect.
- **DynamoBIM**: see [DynamoBIM engine configs](../bundles/command-bundles.md#dynamobim-scripts).

## Keep one button on a clean engine

A compatible extension can have a button that needs a new engine for every run. Turn on the [clean engine option](../scripting/ironpython.md#engine-options) for it. When the user clicks it, the new engine replaces the cached one of the extension, so the other buttons continue on it and see the modules this button imported.

## Test before you declare

1. Turn Rocket mode on, set the field and reload pyRevit.
2. Click every button twice, and repeat in a different order.
3. Repeat after switching to another document, and after closing the first one.
4. If a tool misbehaves, [Ctrl-Alt-Shift-click](../scripting/click-modes.md#ctrl-alt-shift-click-reload-engine) it to run it on a new engine. If that fixes it, something is kept from an earlier run.

`__cachedengine__` is `True` in a run that reuses an engine.
