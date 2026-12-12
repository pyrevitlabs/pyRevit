# IronPython scripts

!!! tip ""

    Start with the short introduction to scripts at [Create Your First Command](../tutorials/first-command.md)  

!!! tip ""

    See [Python Script Facilities](script-facilities.md) for information about the script support module

## Language Safe Code

If you are using unicode characters in your code e.g. `__title__ = "测试包"`, you need to start the script with the line below and save the file in UTF-8 encoding.

```python
# -*- coding: utf-8 -*-
```

## Setting Script Metadata

pyRevit looks for certain global scope variables in each script that provide metadata about the script and follow the `__<name>__` format.

!!! warning ""

    It's preferred to use the [Bundle Metadata](../bundles/metadata.md) files for this purpose. The convention described here is only for convenience when creating very simple IronPython scripts.

!!! warning ""

    pyRevit reload is required for changes to take effect.

#### Title

Similar to [Bundle Metadata](../bundles/metadata.md)  

**Button Title**: When using the bundle name as the button name in Revit UI is not desired, or you want to add a newline character to the command name to better display the button name inside Revit UI Panel, you can define the `__title__` variable in your script and set it to the desired button title.

```python
__title__ = 'Test\\nBundle'

# title can also be in various locales
# pyRevit pulls the correct title based on Revit language
__title__  = {
  "en_us": "Test Bundle",
  "chinese_s": "测试包"
}

```

#### DocString (Tooltip)

Similar to [Bundle Metadata](../bundles/metadata.md)  

**Button Tooltip**: Tooltips are displayed similar to the other buttons in Revit interface. Set the tooltip with `tooltip` in the `bundle.yaml` file of the bundle. It can be a single text, or one text per locale:

```yaml
tooltip:
  en_us: Create new patterns in Revit
  chinese_s: 创建新模式
```

The module docstring at the top of the script is a normal python docstring and is not shown in the button tooltip.

Setting `__doc__` in the script is legacy inline metadata. The ribbon tooltip takes it only while **Read script metadata** is turned on in the pyRevit settings, and a `tooltip` in `bundle.yaml` takes precedence.

```python
__doc__ = 'This is the text for the button tooltip associated with this script.'
```

#### Author

Similar to [Bundle Metadata](../bundles/metadata.md)  

**Button Author/Creator:** You can define the script author as shown below. This will show up on the button tooltip.

```python
__author__ = 'Ehsan Iran-Nejad'

# or
__authors__ = ["Ehsan Iran-Nejad", "Gui Talarico"]
```

#### Help URL

Similar to [Bundle Metadata](../bundles/metadata.md)  

**Button F1 Help URL:** You can define the help URL of the script. When this is provided, hitting F1 button when hovering over the button will open this URL in the default browser.

```python
# bundle help url
__helpurl__ = "https://www.youtube.com/watch?v=H7b8hjHbauE&t=8s&list=PLc_1PNcpnV57FWI6G8Cd09umHpSOzvamf"

# help url can also be in various locales
# pyRevit pulls the correct help url based on Revit language
__helpurl__  = {
  "en_us": "https://www.youtube.com/watch?v=H7b8hjHbauE&t=8s&list=PLc_1PNcpnV57FWI6G8Cd09umHpSOzvamf",
  "chinese_s": "https://www.youtube.com/watch?v=H7b8hjHbauE&t=8s&list=PLc_1PNcpnV57FWI6G8Cd09umHpSOzvamf"
}
```

Revit will also show a tip for this F1 action, at the bottom of the tooltip.

![F1 help tip at the bottom of a button tooltip](../../assets/build-extensions/scripting/ironpython/2019-08-28-10-57-49.png)

The screenshot is from an earlier release.

#### Supported Revit Versions

Similar to [Bundle Metadata](../bundles/metadata.md)  

You can specify the min and max Revit versions that support your script.

```python
__min_revit_ver__ = 2022
__max_revit_ver__ = 2025
```

#### Beta Tools

Similar to [Bundle Metadata](../bundles/metadata.md)  

You can mark your script as beta. By default beta tools will not be loaded in the interface. This option helps you work on your tool in private and turn off beta only when it is tested and ready.

```python
__beta__ = True
```

#### Button Highlighters

Similar to [pyRevit Bundles](../bundles/command-bundles.md)  

You can provide highlighting directives in the script as well. Revit highlights the button and the tooltip in the interface.

```python
# highlight as new
__highlight__ = 'new'

# highlight as updated
__highlight__ = 'updated'
```

#### Context Directives

You can define the required context for your script. See [Bundle Context](../bundles/context.md)  

```python
__context__ = [ "selection", "active-section-view"]
```

## Engine options

A script runs in an IronPython engine. Three options change how pyRevit creates and cleans up that engine. All are off by default.

| Option | Turn it on when | In `bundle.yaml` | In the script |
|---|---|---|---|
| Clean engine | The extension is compatible with [Rocket mode](../extensions/rocket-mode.md), and this tool still needs its modules imported again on every run | `clean: true` | `__cleanengine__ = True` |
| Full-frame engine | The code, or a module it imports, reads the call stack, such as the local variables of a function through `sys._getframe` | `full_frame: true` | `__fullframeengine__ = True` |
| Persistent engine | Global variables of the script have to survive the run, as for event handlers and modeless windows | `persistent: true` | `__persistentengine__ = True` |

In the [bundle file](../bundles/metadata.md) the options go under `engine`:

```yaml
engine:
  clean: true
  full_frame: true
```

An option is on if the bundle file or the script turns it on.

**Clean engine.** Without Rocket mode, or in an extension that is not compatible with it, every run already gets a new engine. `clean: false` does not make pyRevit reuse one.

**Full-frame engine.** An engine without full frames uses less memory. In it, `sys._getframe(0).f_locals` inside a function returns the variables of the module, not those of the function. An engine gets full frames when it is created. In a compatible extension, set `clean: true` together with `full_frame: true`, or the button can run on an engine that another button created without them.

**Persistent engine.** pyRevit clears the global variables of a script after each run, unless this option is on. The option does not make pyRevit reuse the engine for the next click.

To run a button once on a new engine, [Ctrl-Alt-Shift-click](click-modes.md#ctrl-alt-shift-click-reload-engine) it.

## Recursion limit

Scripts run on Revit's main thread, whose 1 MB stack cannot be enlarged. Deep recursion through
functions that catch exceptions overflows that stack when the recursion limit is high, and Revit
closes without an error message. pyRevit therefore caps the limit a script can set.

`sys.setrecursionlimit(n)` applies at most 1000, the limit of the engine. When a script asks for
more, pyRevit prints one warning to the output that names the requested and the applied limit, and
`sys.getrecursionlimit()` returns the applied limit. Lower values are applied as requested.
Recursion past the limit raises `RuntimeError` (`RecursionError` on IronPython 3), which the script
can catch.

The warning is written to the script's `sys.stderr` and shown once per script run, and once per
change handler call in checkboxes and combo boxes. The Python Shell shows it once per shell session.
A host that does not show a script's `sys.stderr` does not show the warning. Keyword calls such as `sys.setrecursionlimit(limit=500)` work. An engine that a script
creates itself, or `reload(sys)`, is not capped.

The engines that pyRevit creates for smart buttons, combo boxes and checkboxes have no limit until a
script sets one. The engines of other scripts and of `pyrevit run` start at 1000.

In an [agent run](../../agent-runtime-guard.md#deep-recursion-on-ironpython) that traces the script, the
limit is held at 500: a script that asks for a limit above 500 gets 500 at its next function call.

## Shipped Packages

[Packages listed here](https://github.com/pyrevitlabs/pyRevit/tree/develop/site-packages) are shipped with pyRevit by default for convenience
