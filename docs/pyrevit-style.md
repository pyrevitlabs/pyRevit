# Writing pyRevit-style code

What a pyRevit Python script should look like, for new contributors and for AI agents. The rule behind everything below: **use `pyrevit` first, drop to raw Revit API only for what it doesn't cover.** The library already absorbs Revit-version differences, engine quirks, and API traps.

Scope:

- **Python scripts only** (IronPython 2.7, IronPython 3.4, CPython 3). C# bundles follow the C# conventions in [AGENTS.md](https://github.com/pyrevitlabs/pyRevit/blob/develop/AGENTS.md#code-style); VB.NET, Ruby, Dynamo and Grasshopper bundles are not covered.
- **`script.py` and `config.py` stand for `*script.py` and `*config.py`.** pyRevit picks the entry point by file name ending, so `export_script.py` and `export_config.py` work the same as the bare names.
- [Button metadata](#button-metadata) applies to every bundle language.

## The shape of a button script

```python
"""Lists all sheets revised under any revision."""

from pyrevit import forms, script
from pyrevit import revit, DB
from pyrevit.revit import query

output = script.get_output()

sheets = query.get_elements_by_categories([DB.BuiltInCategory.OST_Sheets])
revised_sheets = [sheet for sheet in sheets if sheet.GetAllRevisionIds()]
if not revised_sheets:
    forms.alert("No revised sheets found.", exitscript=True)

for sheet in sorted(revised_sheets, key=lambda sheet: sheet.SheetNumber):
    output.print_md("**{}** {}".format(sheet.SheetNumber, output.linkify(sheet.Id)))
```

- Titles, tooltips, icons and authorship belong in `bundle.yaml` next to `script.py` (see [Extensions](extensions.md)).
- Module-level handles come first and are named the same everywhere: `logger`, `output`, and `selection` when needed. Don't invent alternatives.
- A short script can simply run top to bottom, as above. Once it has helper functions and the flow after them is more than about thirty lines, or has several distinct stages (collect input, validate, modify, report), put that flow in a `main()` called at the bottom of `script.py`. Don't add `main()` just because a script has a helper function or two.
- Logic that gets reused or tested on its own lives in small named functions.
- Helpers a script outgrows go in separate modules next to `script.py` in the bundle folder (it is on `sys.path` automatically), rather than into one 1500-line file. A `lib/` subfolder is optional.

## Imports

```python
from pyrevit import forms, script
from pyrevit import HOST_APP
from pyrevit import revit, DB, UI
from pyrevit.revit import query, create, update
from pyrevit.compat import get_elementid_value_func
```

- `DB` and `UI` come from `pyrevit`, never `import Autodesk.Revit.DB` or `clr.AddReference("RevitAPI")`.
- Standard library first, then `pyrevit`, then bundle-local modules, separated by blank lines.
- .NET types come from `pyrevit.framework`, not from `System` directly: `from pyrevit.framework import List, Dictionary, ObservableCollection, Forms, Drawing, Media, Path, File`. The module already loads the right assemblies for the running Revit (.NET Framework vs .NET 8/10) and engine, so the import works everywhere instead of only where you tested it. It re-exports the common `System`, `System.Collections.Generic`, `System.IO`, `System.Windows` and `System.Windows.Forms` types. Check there before writing `from System... import`, e.g. `from pyrevit.framework import List` instead of `from System.Collections.Generic import List`.
- Build a .NET `List[T]` from a Python iterable with `to_clr_list(T, iterable)` from `pyrevit.framework`, not `List[T](iterable)`. The constructor call relies on IronPython's collection coercion and raises `TypeError` under CPython. `to_clr_list` fills the list with `Add` and behaves the same on every engine.
- Within the `pyrevit` imports, group by role on separate lines: the helpers that talk to the user (`forms`, `script`), then the host and environment constants (`HOST_APP`), then the wrappers that talk to Revit (`revit`, `DB`, `UI`).

## Use the library before writing raw API

| Need | Use |
|---|---|
| Document, view, selection | `revit.doc`, `revit.uidoc`, `revit.active_view`, `revit.get_selection()` |
| Transaction | `with revit.Transaction("Name"):` |
| Finding things | `revit.query.*` (`get_types_by_class`, `get_param`, `get_name`, `get_all_views`, ...) |
| Creating things | `revit.create.*` (walls, floors, views, sheets, tags, legends, ...) |
| Changing things | `revit.update.*` (`update_param_value`, `set_section_box`, ...) |
| Element id as int across Revit versions | `get_elementid_value_func()` from `pyrevit.compat` |
| Version branches | `HOST_APP.is_newer_than(2021)`, `HOST_APP.is_older_than(...)`, `HOST_APP.is_exactly(...)` |

Search before you write: `pyrevit.revit.db.query`, `create` and `update` hold hundreds of helpers. Reaching for `FilteredElementCollector` to find a level, a family symbol or a view by name usually means a `query.find_*` / `query.get_*` function already exists.

## Transactions

- Always use the context manager. Never call `Start()` / `Commit()` by hand.
- `revit.Transaction` rolls back and re-raises exceptions from the `with` body. Exceptions from `Commit()` are caught, rolled back and logged instead; they do not reach an outer `try`/`except`.
- Group related edits with `revit.TransactionGroup`.
- Read-only work needs no transaction. Don't open one "just in case".
- Keep transactions short. Gather first, then open one transaction and apply.

```python
with revit.Transaction("Rename sheets"):
    for sheet in sheets:
        sheet.Name = new_name_for(sheet)
```

## User interaction

Use `pyrevit.forms` for every prompt instead of building WinForms/WPF by hand.

```python
forms.check_selection(exitscript=True)
views = forms.select_views(multiple=True)
choice = forms.CommandSwitchWindow.show(["Option A", "Option B"], message="Pick one:")
picked = forms.SelectFromList.show(items, multiselect=True, name_attr="Name")
forms.alert("Done.", sub_msg="3 sheets updated.")
```

- A cancelled dialog returns a falsy value. Check it and call `script.exit()` or `forms.alert(..., exitscript=True)`.
- Validate preconditions up front with `forms.check_*` helpers (`check_selection`, `check_modeldoc`, `check_workshared`, `check_viewtype`, ...).
- Larger dialogs: subclass `forms.WPFWindow` with a sibling `.xaml` file.
- Long loops get a `forms.ProgressBar`.

## Output

- Use `output = script.get_output()` and `output.print_md(...)` for results. Plain `print` is fine for one-liners.
- Make elements clickable with `output.linkify(element.Id)`.
- Report problems with `logger.error(...)` / `logger.warning(...)`, never silent `except: pass`.
- Inside an `except` block, use `logger.exception("What failed")`. It logs at error level and appends the full traceback; `logger.error(..., exc_info=True)` does the same. Don't `import traceback` for this.
- Escape user-controlled text before HTML output with `coreutils.escape_for_html`.

## Settings and data files

- Persisted user settings: `script.get_config("section")`, then `script.save_config()`.
- Per-script data files: `script.get_data_file(...)`, `script.get_instance_data_file(...)`. Never hardcode paths.
- Bundle-relative files: `script.get_bundle_file("name.ext")`.

## Button metadata

Everything the user sees on the ribbon before clicking lives in `bundle.yaml`. This section applies to bundles in any script language; read `config.py` below as the bundle's `*config.<ext>`.

### Context

Set `context` so the button is disabled when it cannot work, instead of failing after the click. Pick the narrowest flags that are true for every code path of the script: `doc-project`, `doc-family`, `doc-workshared`, `selection`, `active-plan-view`, `active-3d-view`, ... The full grammar is in [Extensions](extensions.md#bundleyaml).

```yaml
context:
  - doc-project
  - selection
```

### Alternate run modes

A button can do something else on shift-click. How the mode is wired decides whether you add the dot marker yourself:

| Alternate mode lives in | Dot marker |
|---|---|
| a `*config.<ext>` next to `*script.<ext>` | Added by pyRevit automatically. **Don't add your own**, or the title shows two dots. |
| the script itself (in Python, via `EXEC_PARAMS.config_mode`) | Add ` ●` (space and U+25CF) to the end of the title yourself. |
| nowhere (no alternate mode) | None. |

Either way, describe the mode in the tooltip: first paragraph says what a plain click does, then a blank line, `Shift-click:` on its own line, and the alternate action on the next line.

```yaml
title: Get Centroid ●
tooltip: |-
  Calculate the centroid of the selected elements and place three model lines that intersect at that point.

  Shift-click:
  Choose the line style to use for the centroid markers.
```

- Write both parts as imperative sentences ending in a full stop: "Select group members instead of their parent group.", not "Selects..." or "Group members are selected".
- Use a `|-` block scalar so the blank line and line break survive. Don't squeeze it into a quoted string with `\n`.
- If the title has translations, add the dot to each one.
- Describe each additional mode as its own label-and-line pair after the previous one, separated by a blank line.

## Writing for several engines

A script runs on IronPython 2.7 (the default), on IronPython 3.4 in a session attached to it, or on CPython 3.12. The user's setup picks the engine, not the author, so code that only works on the engine it was tested on breaks on the others.

- **Baseline: IronPython 2.7 and Python 3 at once.** Use `"...{}".format(x)`, not f-strings. No `print x`, `iteritems()`, `xrange`, `basestring`, `unicode`. `six` ships in `site-packages/` and imports on every engine (`six.iteritems(d)`, `six.string_types`) where the two syntaxes differ.
- **Pin an engine only when the script needs it.** A script that needs Python 3 syntax or a C-based package starts with a `#! python3` line, or sets `engine.type: cpython` in its `bundle.yaml`. `engine.type: ironpython` pins IronPython, which can be 2.7 and then rejects Python 3 syntax. Only a pinned script uses f-strings and other Python 3 syntax. [Script engines](extensions.md#script-engines) gives the order in which the engine is chosen, and [CPython scripts](build-extensions/scripting/cpython.md) lists what differs there.
- **Engine traps.** Source encoding, integer division, file encodings and similar traps that differ per engine are listed in [Known traps per engine](testing.md#known-traps-per-engine).
- **Check the code.** `pipenv run check-py3 <path>` reports what a linter can see. The docstring at the top of [`check_py3_compat.py`](https://github.com/pyrevitlabs/pyRevit/blob/develop/dev/checks/check_py3_compat.py) lists every rule, and [What the linters catch](testing.md#what-the-linters-catch) says what it misses.

## Style rules

Conventions from [AGENTS.md](https://github.com/pyrevitlabs/pyRevit/blob/develop/AGENTS.md). Only `ruff format` is automated; the rest is checked in review:

- **No inline comments.** Make the code self-explanatory with names and small functions. Exceptions: tooling pragmas (`# noqa`, `# type: ignore`) and `TODO` / `FIXME` with an owner and ticket.
- **Docstrings on public symbols of importable library code only**, Google style, and only where they add what the code can't say: purpose, contract, side effects, exceptions, invariants. Don't restate the signature. Scripts and bundle-local helpers are exempt; the exact scope is in [AGENTS.md](https://github.com/pyrevitlabs/pyRevit/blob/develop/AGENTS.md#language-rules).
- `ruff format` formats Python on commit. Run `pipenv run ruff check --fix <path>` before finishing.
- Names: `snake_case` functions and variables, `PascalCase` classes, `UPPER_CASE` constants. Revit API members keep their original `PascalCase`.
- Prefer early returns over deep nesting. Prefer `for`/comprehensions over `map`/`filter` chains.

## Anti-patterns

| Don't | Do |
|---|---|
| `clr.AddReference("RevitAPI")` + `from Autodesk.Revit.DB import *` | `from pyrevit import DB` |
| `__revit__.ActiveUIDocument.Document` | `revit.doc` |
| `t = Transaction(doc, "x"); t.Start() ... t.Commit()` | `with revit.Transaction("x"):` |
| `System.Windows.Forms.MessageBox.Show` | `forms.alert` |
| `from System.Collections.Generic import List` | `from pyrevit.framework import List`, or `to_clr_list` to build one |
| Hand-rolled collector to find a level/view/type by name | `query.find_level`, `query.find_view`, `query.find_type` |
| `element.Id.IntegerValue` | `get_elementid_value_func()(element.Id)` |
| `if revit_version == "2022": ...` string compares | `HOST_APP.is_newer_than(2021)` |
| `except: pass` | catch the specific exception and `logger.error(...)` |
| `import traceback` + `logger.error(traceback.format_exc())` | `logger.exception("What failed")` |
| One 1500-line `script.py` | Small functions, a `main()`, and helper modules next to `script.py` |

### Differences between engines

These work on IronPython and break or differ on CPython, or the other way round. The last column names the `check-py3` rule that reports the pattern; `None` means only a run on the engine finds it.

| Don't | Do | Linter |
|---|---|---|
| `List[DB.ElementId](python_list)` | `to_clr_list(DB.ElementId, python_list)` from `pyrevit.framework` | `CLR-LIST` |
| `Element.Name.GetValue(element)` and `.SetValue(...)`, which only exist on IronPython | `query.get_name(element)` and `element.Name = new_name` | None |
| `str(ex)` of a .NET exception in an alert or a log, which includes the stack trace on CPython | `coreutils.get_exception_message(ex)` | None |
| `element.Parameter[...]`, `element.Geometry[options]` | `element.get_Parameter(...)`, `element.get_Geometry(options)` | `CLR-NAMED-INDEXER` |
| `pickle.dump(data, file)` for a file another engine may read, a pickled .NET enum, or text held as a Python 2 byte `str` | `pickle.dump(data, file, protocol=2)` of plain Python values, with text as `unicode` (`six.text_type`): CPython's default `pickle.load` decodes a Python 2 byte `str` as ASCII and raises `UnicodeDecodeError` on non-ASCII bytes | None |
| rpw `FlexForm` | `pyrevit.forms` (`SelectFromList`, `CommandSwitchWindow`, ...) | None |
| A Python subclass of a WPF `UserControl` loaded with `wpf.LoadComponent`, or a hand-written `INotifyPropertyChanged` | `forms.WPFWindow` or `forms.WPFPanel` loading XAML with a `Window` or `Page` root, and `forms.Reactive` for bound models | None |
| `child.Owner = self` or `WindowInteropHelper(self)` in a form: under CPython `self` is not the native window | Pass `owner=self` to the `pyrevit.forms` dialog that opens as a child. A form's own owner is the Revit window, which `forms.WPFWindow` sets | `FORM-NATIVE` |
| `clr.Reference` out-parameters in a script | The wrappers, such as `geom.intersect_curves` and `create.load_family` | `CLR-REF` |
| A Python class that implements a Revit callback interface, without a literal `__namespace__`, or with a per-run one such as `EXEC_PARAMS.exec_id` | Set a literal `__namespace__` on the class, see [CPython scripts](build-extensions/scripting/cpython.md#implement-revit-apis-net-interfaces-with-cpython-and-pythonnet) | `CLR-NAMESPACE`, which accepts only a string literal |
| Returning, indexing or storing `dict.keys()`, `.values()`, `.items()`, `map()`, `filter()` or `zip()` | Wrap it in `list(...)` | `PY3-VIEW` |
| `str(value)` of a float in text the user reads | `"%.12g" % value`: IronPython 2.7 rounds to 12 digits and Python 3 does not | None |
| A non-ASCII literal in text the user reads | Check the text on every engine; IronPython 2.7 needs the source encoding line, see [Known traps per engine](testing.md#known-traps-per-engine) | None |

## For AI agents

- Look a function up before writing it: search `pyrevitlib/pyrevit/revit/db/{query,create,update}.py`, or use the MCP `lookup_pyrevit_api` tool.
- Scripts you run through the MCP runtime (`run_query`, `run_modify`) follow the agent skills, which override this guide where they differ, for example no `pyrevit.forms` there. The language level of such a run comes from `get_context.scripting`, not from the baseline in [Writing for several engines](#writing-for-several-engines): f-strings are fine on IronPython 3.4 and CPython. See [Scripts for agents](agents/scripts.md#which-python-runs-the-script).
- Match the surrounding file's style over this guide when they conflict, and keep pre-existing comments.
- Before finishing: `pipenv run ruff check --fix <path>`, `pipenv run check-py3 <path>`, `python dev/checks/check_revit_api_compat.py <path>` (see [Revit API compatibility lint](revit-api-compat.md)), and test the button in Revit with a dev clone (see [Developer guide](dev-guide.md)).
