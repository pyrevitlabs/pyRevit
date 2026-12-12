---
name: extension-authoring
description: Use when turning a script into a pyRevit button or extension, bundle layout, bundle.yaml, search paths, reload and load check, e.g. "make this a button", "add a tool to the ribbon", "remove that tab".
---

# Extension authoring

A button outlives the conversation: it runs whenever the user clicks it, without the run guard, rollback or approval prompt that protect agent runs. Build it only from a script that already works, and only with the user's go-ahead.

## Workflow

1. **Prove the logic first.** Develop it with `run_query`, or `run_modify` with `dry_run=true`, until it does the job on the user's model.
2. **Agree on the button.** Before writing anything to disk, tell the user the extension, tab, panel and button names, the folder you will write to, and what the button does. Write files only after they agree.
3. **Write the bundle** in the layout below, with your own file tools. If you have none, write the files from a `run_query` script with `open()`; file writes aren't rolled back.

Writing files, changing the search paths and reloading all happen outside the model. No run mode rolls them back or shows the user an approval prompt, not even `run_modify`, so the user's agreement in the conversation is the only check: get it for each of these steps before you run it.
4. **Register the folder** if it isn't `%APPDATA%\pyRevit\Extensions` (see [Extension search paths](#extension-search-paths)).
5. **Reload pyRevit** (see [Reload](#reload)).
6. **Check it loaded** (see [Check the button](#check-the-button)), then ask the user to try it.

## Where agent-made extensions live

- By default, put them in `%APPDATA%\pyRevit\Extensions\`. pyRevit loads every `*.extension` folder there without any configuration.
- When the user wants them somewhere else, such as next to their scripts or in a repository, put them there and register that folder as a search path.
- Keep everything you make in one extension, for example `AgentTools.extension`, unless the user asks for another. Ask the user what to call it the first time.
- Never edit extensions you didn't create: not the ones shipped with pyRevit (`pyRevitTools`, `pyRevitCore`, ...) and not the user's own. Updates overwrite the shipped ones, and the user's own belong to them.

## Extension search paths

A search path is a folder that *contains* `*.extension` folders, not an extension folder itself. Changing the list changes the user's pyRevit config, so do it only when the user asked for it or agreed to it. With a shell, prefer `pyrevit extensions paths add <path>` and `pyrevit extensions paths forget <path>`. Otherwise run this with `run_query`, passing `inputs={"path": ..., "action": "add"}` or `"remove"`:

```python
import os
from pyrevit.userconfig import user_config

action = inputs.get("action")
if action not in ("add", "remove"):
    raise ValueError("'action' must be 'add' or 'remove': {!r}".format(action))
path = inputs.get("path") or ""
if not os.path.isabs(path) or (action == "add" and not os.path.isdir(path)):
    raise ValueError("Extension search path must be an absolute, existing folder: {!r}".format(path))
path = os.path.normpath(path)
paths = user_config.get_thirdparty_ext_root_dirs(include_default=False)
others = [p for p in paths if os.path.normcase(os.path.normpath(p)) != os.path.normcase(path)]
user_config.set_thirdparty_ext_root_dirs(others + [path] if action == "add" else others)
user_config.save_changes()
result = user_config.get_thirdparty_ext_root_dirs(include_default=False)
```

- Always pass an absolute path. A relative or empty one would register Revit's working folder.
- Removing a path takes its tabs off the ribbon after the reload; the folder stays on disk. Say so, and delete files only if the user asks.

## Reload

Reload pyRevit with `run_query`, so the new or removed extensions take effect. Only after the user agreed to the reload:

```python
from pyrevit.loader import sessionmgr
result = {"session": str(sessionmgr.reload_pyrevit())}
```

- Tell the user first: the ribbon rebuilds, which takes about 10-20 seconds, and any open pyRevit window closes.
- The agent host keeps serving during and after the reload; your next request works as usual.
- Don't reload while the user is in the middle of a pyRevit tool.

## Layout

```text
%APPDATA%\pyRevit\Extensions\
  AgentTools.extension\
    lib\                     optional: modules every button can import
    Agent Tools.tab\
      Rooms.panel\
        Number Rooms.pushbutton\
          script.py
          bundle.yaml
          icon.png           optional, 32x32 PNG
```

- The folder names are the UI: the tab is named after `*.tab`, the panel after `*.panel`, and the button after `*.pushbutton`, unless `bundle.yaml` sets `title`.
- The folder suffixes are required. Use `.pushbutton` for a plain button. A `.pulldown` or `.stack` groups several buttons; put `.pushbutton` folders inside it.
- A module shared by several buttons goes in the extension's `lib\` folder, which is on `sys.path` for every script in the extension. Copy helpers you kept in your `workspace` there; a button can't see your workspace.

## bundle.yaml

```yaml
title: Number Rooms
tooltip: Numbers the rooms on the active level from left to right.
author: pyRevit agent
context: doc-project
```

- `title` and `tooltip` are what the user sees. Say what the button does and to what.
- `context` greys the button out when it can't work: `selection` (something is selected), `doc-project`, `doc-family`, `active-3d-view`, or a category such as `OST_Rooms`. `zero-doc` greys nothing out; it keeps the button available when no document is open. Leave `context` out when the button works anywhere.

## From agent script to button script

The names an agent run injects don't exist in a button script. Replace them:

| Agent run | Button script |
|---|---|
| `doc`, `uidoc` | `from pyrevit import revit` then `revit.doc`, `revit.uidoc` |
| `DB`, `UI` | `from pyrevit import DB, UI` |
| `inputs` | ask the user: `from pyrevit import forms` then `forms.ask_for_string(...)`, `forms.SelectFromList.show(...)`, `forms.alert(...)` |
| `result = ...` | report to the user: `from pyrevit import script` then `script.get_output().print_md(...)`, or `forms.alert(...)` |
| `run_modify` approval | one `with revit.Transaction("Number rooms"):` block; the user undoes it with Ctrl+Z |

- **Engine:** a `script.py` runs on the session's IronPython (`get_context.scripting.engines.ironpython.python`), not on the agent run engine. Write for that version. `#! python3` on the first line switches the button to CPython, only when `scripting.engines.cpython.available` is true.
- **Modules in `lib\`:** on IronPython every click gets a new engine, unless the extension's `extension.json` declares `"rocket_mode_compatible": "True"` and the user has Rocket mode on, which it is by default. Only then do the extension's buttons share one engine and keep the modules they already imported. Don't declare it for an extension you write unless no module stores a document, view or selection at module level: such a module would keep the document of the first click. Read `revit.doc` inside functions in any case. In a compatible extension, a button that needs its modules imported again on every click sets a clean engine in its `bundle.yaml`. That replaces the extension's shared engine, so its other buttons import their modules again too, and it changes nothing in an extension that is not compatible:

  ```yaml
  engine:
    clean: true
  ```
  CPython has one interpreter for the whole Revit session, so a CPython button keeps its imported modules until Revit closes, with or without `clean`. An edited `lib\` module is not picked up automatically: restart Revit, or call `importlib.reload` on it and on the modules that depend on it.
- **Selection:** `revit.get_selection()` returns the selected elements. Check it's not empty and tell the user what to select when it is.
- **Failures:** let the button tell the user what went wrong with `forms.alert(...)` instead of raising, and keep every model change inside the transaction so a failure changes nothing.
- **No `print` for results the user must act on:** printed text goes to the pyRevit output window, which the user may close without reading.
- **Comments and docstrings:** no comments of any kind, as in every script (only the `#! python3` line is allowed). Docstrings are allowed in extensions, and only there. A module docstring at the top of `script.py` is not shown on the ribbon; set the button's tooltip with `tooltip` in `bundle.yaml`. Functions and classes in the extension's `lib\` may have docstrings that state their contract: what they need, what they change, what they raise.

Minimal button:

```python
from pyrevit import revit, DB, forms

rooms = [
    room for room in DB.FilteredElementCollector(revit.doc).OfCategory(DB.BuiltInCategory.OST_Rooms)
    if room.Area > 0
]
if not rooms:
    forms.alert("No placed rooms in this model.", exitscript=True)

with revit.Transaction("Number rooms"):
    for number, room in enumerate(sorted(rooms, key=lambda r: r.Location.Point.X), 1):
        room.Number = str(number)

forms.alert("Numbered {} rooms.".format(len(rooms)))
```

## Check the button

After the reload, check the ribbon and the commands with `run_query`, passing the extension folder and the tab title as `inputs`:

```python
import os
import clr
clr.AddReference("AdWindows")
from Autodesk.Windows import ComponentManager
from pyrevit.loader import sessionmgr

extension = os.path.normcase(os.path.normpath(inputs["extension"]))
tabs = [tab for tab in ComponentManager.Ribbon.Tabs if tab.Title == inputs["tab"]]
result = {
    "tab_visible": bool(tabs) and bool(tabs[0].IsVisible),
    "panels": [panel.Source.Title for panel in tabs[0].Panels] if tabs else [],
    "commands": [
        command.typename
        for command in sessionmgr.find_all_commands(cache=False)
        if os.path.normcase(command.script or "").startswith(extension)
    ],
}
```

- **New button:** `tab_visible` is true and its command is listed. Nothing listed means pyRevit didn't load the bundle: check the folder suffixes and that its parent folder is a search path, then ask the user whether the pyRevit output window showed a load error.
- **Removed tab:** `tab_visible` is false. Its commands can stay listed until Revit restarts, because Revit can't unload the assembly pyRevit built for them; that's expected.
- Then ask the user to click the button and tell you what happened. Don't click it for them with a script: the button has no run guard.
- To test the button's logic and its `context` from runs before the user clicks, read `testing.md` in this skill (`get_skill("extension-authoring", "testing.md")`).

## Changing or removing a button

- **Change:** edit the files, then reload. Keep the folder names unless the user wants the button renamed.
- **Remove:** after the user agrees, delete the button folder, or the whole extension folder, or remove its search path to keep the files. Then reload.

## Before you report done

- [ ] The user agreed to the names, the folder and any search path change before you wrote them.
- [ ] Only your own extension changed; no shipped or user extension was edited.
- [ ] After the reload, the check shows the tab visible and every new command listed.
- [ ] The user clicked the button and told you what happened.
- [ ] You told the user the extension's folder and how to remove it.
