# CPython scripts

!!! note "CPython or IronPython"

    IronPython 2.7.12 is the default engine and the one pyRevit itself loads with. Use CPython when a script needs a C-based package such as `numpy` or `pandas`, or Python 3 syntax.

    The CPython engine runs Python 3.12.3 through pythonnet. `pyrevit.forms` works on both engines; the forms that are not ported raise `PyRevitCPythonNotSupported`. See [Forms across Python engines](../../architecture.md#forms-across-python-engines) for the list.

!!! tip ""

    Start with the short introduction to scripts at [Create Your First Command](../tutorials/first-command.md)  and [Create Your First CPython Command](../tutorials/first-cpython-command.md)  

!!! tip ""

    See [Python Script Facilities](script-facilities.md) for information about the script support module

## Language Safe Code

CPython scripts are always read using UTF-8 encoding. There is no need to provide the `# -*- coding: utf-8 -*-` directive

## Shipped Packages

[Packages listed here](https://github.com/pyrevitlabs/pyRevit/tree/develop/site-packages) are shipped with pyRevit by default for convenience

## Implement Revit API's .NET Interfaces with CPython and pythonnet

**RE**  [https://github.com/pyrevitlabs/pyRevit/issues/686](https://github.com/pyrevitlabs/pyRevit/issues/686)

pythonnet generates a .NET type for a Python class that implements a Revit API interface (for example: `Autodesk.Revit.DB.ISelectionFilter` in order to use with `Autodesk.Revit.UI.Selection.PickObject`), so Revit can call its methods. Set `__namespace__` on the class to a fixed string literal that is specific to your script:

```python
class CategoriesFilter(Selection.ISelectionFilter):
    __namespace__ = "myextension.categories_filter"

    def __init__(self, names):
        self.names = names

    def AllowElement(self, element):
        return element.Category.Name in self.names

    def AllowReference(self, refer, point):
        return False
```

- **Fixed value.** Running the script again, or reloading a module that defines the class, reuses the generated type, or generates a second one next to it when the class's members changed. Neither raises an error. Classes with the same namespace, name and members share one type, even across scripts, so pick a namespace specific to your script.
- **No per-run value.** A value such as `EXEC_PARAMS.exec_id` makes pythonnet generate a new type on every run and keep it until Revit closes.
- **Literal.** The `CLR-NAMESPACE` check of `pipenv run check-py3` flags a class that implements a callback interface such as `ISelectionFilter` or `IExternalEventHandler` without a string literal, see [Differences between engines](../../pyrevit-style.md#differences-between-engines). A class that implements only interfaces works without `__namespace__` too: pythonnet names its namespace after the module and keys the type by the script file.
- **Derived from a .NET class.** A class that derives from a .NET class, not only from interfaces, must set `__namespace__`. Without it, .NET callers get the base class's behavior and never reach your overrides.

For the mechanism, see [Forms across Python engines](../../architecture.md#forms-across-python-engines).

## Differences from IronPython

- **One interpreter per Revit session.** The interpreter starts with the first CPython command and stays up until Revit closes. Reloading pyRevit does not restart it, so modules already in `sys.modules` survive a reload, also with `engine: clean`.
- **One CPython script at a time.** A CPython script can't start another CPython script while it runs, for example with `sessionmgr.execute_command`. The second script is refused with a message in its output window and the first keeps running. Start it from an IronPython script, or once the first has finished. A CPython event hook fired by a running CPython script is skipped too, see [hooks](../extensions/hooks.md#cpython).
- **No named indexers.** pythonnet does not support `element.Parameter[...]` or `element.Geometry[options]`. Call `element.get_Parameter(...)` and `element.get_Geometry(options)`.
- **Interface-typed values.** A property typed as an interface returns the interface, not the concrete class. Read the object's `__implementation__` attribute to get the concrete object.
- **Module search paths.** The engine adds every folder in the `PYTHONPATH` environment variable to `sys.path`.
- **Handled events.** A `Button.Click` inside a `DataTemplate` runs after its ancestors' handlers, except inside a `ContextMenu` or `ToolTip`, where the handler attaches to the element itself. Bubbling mouse and key events with a preview counterpart keep the IronPython order. A `Preview*` handler inside a template runs at the window root, before handlers on intermediate ancestors. See [Forms across Python engines](../../architecture.md#forms-across-python-engines).
- **Object equality.** Plain class instances and namedtuples passed to .NET `object` targets are proxied. Hashable ones compare with Python `==` and `hash()`, unhashable ones by identity. An instance whose class defines `__iter__` or `__getitem__` is proxied as a list and compares by identity.
- **Dockable panels.** Registering a panel twice raises `PyRevitException`. `close_dockable_panel` on a pane without a window returns silently. `open_dockable_panel` on a pane Revit has not created yet shows it when Revit becomes idle. With a document open, the wait gives up with a warning after 60 seconds; with none open it has no limit.
- **Equal items.** With equal items in a source, `SelectedItem` can resolve to a different index on CPython than on IronPython, depending on the source type and on whether `SelectedItem` is set before `ItemsSource`. Set `SelectedIndex`, or avoid equal items, when the position matters. Unhashable items match only by identity. CPython cannot store unhashable Python objects in a .NET `List` or `ObservableCollection`.
