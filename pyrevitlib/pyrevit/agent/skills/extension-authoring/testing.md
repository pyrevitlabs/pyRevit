# Testing a button

A button runs outside the agent runtime's guard, so an agent tests what it can reach from a guarded run: the
button's logic, its `context`, and the code paths that differ between engines. Clicking stays with the user.
`pyrevit.forms` windows, `post_command` and `execute_in_revit_context` are refused in a run, because what they
start would run after the run ends, outside rollback and approval. Don't work around that with
`uiapp.PostCommand`, Revit events or window automation.

## Keep the logic importable

Put the work in functions in the extension's `lib\` folder and keep `script.py` to asking the user, calling
those functions and reporting. A function that takes the document and plain values can be tested from a run;
a script that opens forms can't.

The extension's `lib\` folder isn't on `sys.path` in a run. Pass it as the run's `workspace`, which also
re-imports its modules fresh on every run, so an edit shows up in the next run without a reload:

```python
import agenttools_rooms
result = agenttools_rooms.number_rooms(doc, start=1)
```

Call it with `workspace` set to the extension's `lib\` folder: through `run_query` when the function only
reads, through `run_modify` with `dry_run=true` when it changes the model. Give the modules names no library
module has; a library module of the same name wins.

## Check `context` without clicking

`UIApplication.CanPostCommand` and the ribbon item's `IsEnabled` report every button as enabled, so neither
shows whether `context` works. Ask the command's availability class instead. Pass the button's script path as
`inputs["script"]`, and the ids of elements to test with as `inputs["ids"]`:

```python
import os
from pyrevit import DB
from pyrevit.compat import get_elementid_from_value_func
from pyrevit.loader import sessionmgr

element_id = get_elementid_from_value_func()
script = os.path.normcase(os.path.normpath(inputs["script"]))
matches = [
    c for c in sessionmgr.find_all_commands(cache=False)
    if os.path.normcase(os.path.normpath(c.script or "")) == script
]
if not matches:
    raise ValueError("No command found for " + inputs["script"])
command = matches[-1]
categories = DB.CategorySet()
for value in inputs["ids"]:
    category = doc.GetElement(element_id(value)).Category
    if category is not None:
        categories.Insert(category)
result = {"available": command.is_available(categories)}
```

- The example takes the last match on purpose. A reload can't unload the commands of the previous load,
  so after a change to `bundle.yaml` the same script appears once per load, oldest first; the first match
  would answer for the old `context`.
- Test one state that should allow the button and one that should block it. A button without `context`
  has no availability class, and the check reports it available.
- The check needs an open document to look up the elements, so it doesn't show whether a button runs with
  no document open. Ask the user to try that case.
- A category context such as `context: OST_Walls` allows the button when any of the selected elements has
  that category, not only when all of them do.
- View and document conditions (`active-3d-view`, `doc-family`, ...) are read from the active view and
  document. Run the check with the view or document you want to test active.

## Engine differences

Buttons run on the session's IronPython, which can be 2.7 or 3.4, unless CPython 3.12 is selected. The first of
these that applies decides:

1. `type` under `engine:` in the bundle file. `cpython` selects CPython and `ironpython` selects IronPython, even
   for a script with a `#! python3` first line or in an extension that declares CPython. Any other value, and a
   bare `engine: cpython`, is ignored.
2. `"engine": "cpython"` in the extension's `extension.json`, for bundles without a `type`.
3. A first line that contains `python3` or `cpython` anywhere, so `# cpython compatibility` selects CPython
   as well as `#! python3`.

Code that runs fine in an agent run on one engine can fail on another:

- **`json.dumps` on IronPython 2.7** raises on `long` values, such as `ElementId.Value`, and on any
  non-ASCII text, even plain accented letters. Wrap ids in `int()` and pass `ensure_ascii=False`.
  A run's `result` is converted for you; this matters for JSON the button writes itself.
- **Event handlers:** `-=` on a Revit event in a later click or run doesn't detach a handler that `+=`
  attached in an earlier one, and the handler keeps running until Revit closes. Use the extension's
  `hooks\` scripts, or `revit.events`: `add_handler` returns the delegate that `remove_handler` detaches,
  and `replace_handler` keeps it in a named slot so the next click or reload can detach it.
