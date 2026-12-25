# Understanding pyRevit Architecture

This guide provides an overview of pyRevit’s architecture to help new contributors understand how the software works.

Whether you want to create tools, troubleshoot issues, or contribute code, understanding these components will help you navigate the project.

## Components of pyRevit

1. **pyRevit Add-In (pyRevitLoader)** — `dev/pyRevitLoader/`
    - A small piece of C# code that starts pyRevit inside Revit.
    - Calls the C# session manager directly to build the UI and button commands (no IronPython bootstrap).

2. **pyRevit Python Libraries (pyrevitlib)** — `pyrevitlib/pyrevit/`
    - Python packages that simplify working with the .NET Revit API.
    - Provide tools to create ribbon buttons, run scripts, and more.

3. **Extensions** — see [Extensions](extensions.md) for bundle structure, `bundle.yaml`, script engines, and hooks.
    - These are the tools and features users see inside Revit.
    - They are mostly written in python, but can also be C#/VB.NET scripts, dynamo projects, and so on
    - Bundled extensions appear in the "pyRevit" tab, offering many tools.
    - Users can add extensions by:
        - Enabling listed extensions in `extensions/extensions.json` via the "Extensions" button in pyRevit.
        - Creating custom extensions and adding their paths to the configuration.

4. **pyRevit Command-Line Interface (CLI)** — `dev/pyRevitLabs/pyRevitCLI/`
    - A tool for managing configurations, running scripts in bulk, and troubleshooting.
    - Useful for corporate setups and advanced users.
    - The `pyrevit env` report includes the configured CPython engine version (`activeCpythonEngineVersion` in JSON).

5. **Telemetry client** — `pyrevitlib/pyrevit/telemetry/`
    - Posts usage records to a telemetry server URL that the user or admin configures (`telemetry_server_url`, `apptelemetry_server_url`).
    - Script telemetry and application-event telemetry are both off by default. The receiving server is not part of this repository.

6. **Agent runtime** (beta) — `dev/pyRevitLabs.PyRevit.Runtime/Agent/`, `pyrevitlib/pyrevit/agent/`, `pyrevit mcp`
    - Lets MCP-capable coding agents run Python in a live Revit session through a local named pipe. By default, model changes are approved in Revit; see [Approval and policy](agents/approval.md).
    - See [Agents (MCP)](agents/index.md) for use and [Agent runtime design](agent-runtime.md) for the design.

Command execution itself lives in a separate component, **PyRevit.Runtime** (`dev/pyRevitLabs.PyRevit.Runtime/`) — see [How pyRevit Commands run](#how-pyrevit-commands-run).

## How pyRevit Loads in Revit

!!! tip "TL;DR:"

    - Revit reads the `.addin` manifest in the Addins folders
    - The `.addin` manifest points to `pyRevitLoader.dll`
    - `pyRevitLoader.dll` calls the C# session manager to build the UI and the button commands
    - The C# session manager runs `session_preload.py` / `session_postload.py` to drive the session services written in Python

### .addin Manifest

- The installer creates a file with `.addin` extension, called manifest, in the Revit Addins folder, instructing Revit to load pyRevit when it starts.
- The Addins folder can be located in one of these paths, depending on pyRevit installation:
    - `C:\ProgramData\Autodesk\Revit\Addins` (for all users)
    - `%APPDATA%\Autodesk\Revit\Addins` (for the current user only)
- The manifest points to `pyRevitLoader.dll`, which acts as the entry point for pyRevit.

### pyRevitLoader.dll

The `pyRevitLoader.dll` file is a small C# program that:

- Ensures required .NET assemblies are loaded.
- Calls the C# session manager to load the session.

???+ info

    the source code is in `PyRevitLoaderApplication.cs` and it is an implementation of the Revit API `IExternalApplication` _interface_ (the standard way to create a plugin for Revit).

There are multiple builds of `pyRevitLoader.dll`, one per combination of:

- .NET target:
    - `net8.0-windows` for Revit 2025 and newer.
    - `net48` (.NET Framework) for Revit 2021-2024.
- IronPython version:
    - 2.7.12, the default.
    - 3.4.2, an alternative engine.

They share the same source code and are _compiled against_ the different .NET targets and IronPython versions.

A `net8.0-windows` loader runs on whichever .NET runtime the Revit host provides. Revit 2025 and 2026 run on .NET 8 until their 2025.5 and 2026.5 updates move them to .NET 10, and Revit 2027 and newer run on .NET 10 (see [Revit versions and .NET](adding-revit-version.md#revit-versions-and-net)).

The C# loader requires Revit 2021 or newer, so `release/pyrevit-hosts.json` carries no pre-2021 record. See [Which Revit versions are listed](adding-revit-version.md#which-revit-versions-are-listed).

!!! note

    Only one IronPython runtime engine can be attached at a time; switching it (Settings UI or `pyrevit attach`) rewrites the `.addin` manifest to the matching `pyRevitLoader.dll` build. CPython selection is separate and doesn't touch the manifest. Manifests can also go stale from clone switches or mixed attachments — `pyrevit attach`/`switch` fixes them by recreating the manifest.

On .NET (Revit 2025 and newer) the loader and the script runner keep Roslyn out of the default load context. Revit does not isolate add-ins, so a Roslyn version that pyRevit placed in the default context would stop any add-in that needs a newer one from starting. `RoslynLoadContext` serves `Microsoft.CodeAnalysis`, `Microsoft.CodeAnalysis.CSharp` and `Microsoft.CodeAnalysis.VisualBasic` from a private load context, and `AssemblyLoadPolicy` skips those files when the loader preloads the assemblies of `bin/netcore`. A request for a newer Roslyn than the one pyRevit ships is left unanswered, so an add-in that loads a newer Roslyn after pyRevit loads its own copy. When the default context already holds a Roslyn assembly with exactly the version pyRevit ships, pyRevit uses it instead of a second copy.

The runtime binds a reference to an assembly the default context already holds at the same or a higher version without any resolving event, so an add-in's newer Roslyn would also capture the Roslyn references of any pyRevit assembly bound in the default context. No code that runs in the default context therefore touches a Roslyn type: the Roslyn-using code of `pyRevitLabs.Common` (`CodeCompiler`, `ExtensionAssemblyCompiler`) runs on a copy of `pyRevitLabs.Common` loaded into the private context. `IsolatedRoslyn` is the bridge. The C# and Visual Basic script compiles of the CLR engine and the command assembly build of `AssemblyBuilderService` call it with paths, text and framework collections, and it reaches `RoslynEntryPoints` in the private copy through delegates it resolves once. The command line tool and .NET Framework (Revit 2021-2024) have no private context; the bridge calls the same code in the same assembly and Roslyn loads into the host process.

At startup the loader also binds the three assemblies, whether or not the session builds any command assembly, so a Roslyn assembly loaded by name from the default context, for example by an IronPython script, is resolved to the shipped version first. A missing or unloadable Roslyn file is reported through `System.Diagnostics.Trace` (visible in a debugger or DebugView) and startup continues, so a later compile can fail with a load error. Revit's journal can still list a version conflict warning for an add-in that ships a newer Roslyn; the add-in starts. The isolation does not help when another add-in has already put a different version of the same Roslyn assembly into the default context: a Roslyn assembly requested from the default context then binds to that version.

### Session loading

`PyRevitLoaderApplication.OnStartup` calls `SessionManagerService.LoadSession`, which:

- Runs `session_preload.py` to set up environment variables, the logging/script console, telemetry, and API routes.
- Loads extensions and creates UI elements like ribbons and buttons in C# (see [below](#extensions-discovery)).
- Registers and activates hooks, which enable features like event-driven scripts.
- Runs `session_postload.py` to finalize the session (cleanup, doc colorizer, routes server, auto-update, output teardown).
- Configures the [agent host](agent-runtime.md) last, because it may wait for the user to confirm an `auto` start setting.

A reload re-enters the same `LoadSession` entry, so initial startup and reload share one code path.

???+ info

    `session_preload.py` and `session_postload.py` are small scripts that call
    [pyrevit.loader.sessionmgr.perform_preload][] and
    [pyrevit.loader.sessionmgr.perform_postload][]. They drive the session services
    written in Python, such as the runtime variables and the startup output window
    before the UI is built, and assembly registration and auto-update after it.

### Extensions discovery

- pyRevit scans known paths and user defined folders to find extensions.
- For each extension, it builds a .net assembly to create buttons, tabs, and other UI elements.

???+ info

    The session load runs in C#, in `dev/pyRevitLoader/pyRevitAssemblyBuilder/`: `SessionManager/ExtensionManagerService.cs` finds and parses the extensions with `pyRevitExtensionParser`, `AssemblyMaker/` generates the command assemblies, and `UIManager/` builds the tabs, panels and buttons.

    The Python counterparts, [pyrevit.userconfig.PyRevitConfig.get_ext_root_dirs][] and [pyrevit.extensions.extensionmgr.get_installed_ui_extensions][], serve other Python consumers such as the extension package manager and the preflight checks.

## How pyRevit Commands run

!!! tip "TL;DR:"

    Command execution is handled by the c# project `pyRevitLabs.Pyrevit.Runtime`

Each button generated by the [Extension discovery](#extensions-discovery) is bound to a command derived by the `ScriptCommand.cs` source code.

This code deals with:

- detecting the modifier keys hold while clicking the button, and change the behavior accordingly
- calling `ScriptExecutor.ExecuteScript` with the script (Python or any other supported type) for the command

???+ info

    The `ScriptCommand` class implements Revit’s `IExternalCommand` interface.
    The `Execute` method is the one called when you click the Ribbon button.

In turn, the code in `ScriptExecutor.cs` calls the appropriate script engine based on the type of (IronPython, CPython, .NET, and so on).

???+ info

    You can find the code of the engines in the files that end with `Engine.cs`, in `dev/pyRevitLabs.PyRevit.Runtime/`:

    - `IronPythonEngine.cs` — default Python engine.
    - `CPythonEngine.cs` — modern Python (3.12).
    - `CLREngine.cs` — C#/VB.NET execution.
    - `IronRubyEngine.cs` — Ruby.
    - `DynamoBIMEngine.cs` — Dynamo graphs.
    - `GrasshopperEngine.cs` — Grasshopper definitions.
    - `InvokableDLLEngine.cs`, `HyperlinkEngine.cs`, `ContentEngine.cs` — invoke buttons, URL buttons and content buttons (which load a family).

### Engine cache and Reload

Engines are cached per session in AppDomain data, keyed by engine type id, and a Reload clears that
cache through `ScriptEngineManager.ClearEngines`. `ScriptEngine.Shutdown()` is therefore a
*cache eviction*, not a process teardown: it runs on Reload and on Refresh Engine, and it must
leave anything process-wide alone.

`CPythonEngine` is the one engine whose host is a process-wide singleton. The CPython interpreter
and its pythonnet metatype are started on the first CPython command of the process and stay up
until Revit exits, so a Reload just drops the engine object and the next `#! python3` command
re-attaches to the live interpreter. pythonnet's own `PythonEngine.Shutdown` is deliberately never
called mid-session: it is a soft shutdown that stashes the CLR metatype state into the still-running
interpreter as a `BinaryFormatter` blob, and that blob cannot be read back once Revit's Reload has
duplicated assemblies into its assembly load context. A side effect is that `engine: clean` on a
`python3` bundle yields a fresh engine object but not a fresh interpreter, so `sys.modules` entries
imported before a Reload survive it. The contract is asserted by the tests in
`dev/pyRevitLabs/tests/pyRevitLabs.PyRevit.Runtime.CPython.Tests/`.

### Forms across Python engines

`pyrevit.forms` exports one engine-neutral API, listed once in
`forms/_common.py`. IronPython also exports the legacy names listed in
`forms/_legacy_exports.py`, from the facade in `forms/_ipy_legacy.py`.
`forms.warning` and `forms.set_data_context` are attributes only: they stay
out of `__all__`, so `from pyrevit.forms import *` cannot shadow a script's
own `warning`.
CPython imports any real `pyrevit.forms` submodule on first access and reports
any other public name as unsupported. Shared behavior lives in `forms/base.py`
(window resources, loading and ownership), `forms/_theme.py` (palette,
contrast and title-bar theming), input/list/command dialogs, selectors, prompt
bars, reactive models and `forms/dockable.py` (dockable panels, with the
deferred pane show in `forms/_pane_show.py`). `forms/native.py` contains Revit
task dialogs and native pickers. Engine-specific WPF operations live in
`forms/backends/`, behind the names in `forms/_backend.py`, plus the
CPython-only XAML preparation in `forms/_xaml.py`: for example the
dockable pane provider, which is a Python `IDockablePaneProvider` under
IronPython and a managed provider under CPython, so CPython never creates a
Python-derived Revit interface type. Feature modules never compare native and
Python objects; they read list items through `_backend.items_of` and related
helpers, and `_backend.list_source` returns a managed snapshot to reassign
rather than edit. The CPython controller keeps every callback in one
`_EventRegistry` (`backends/_events.py`), which also runs release hooks such
as the theme unsubscription. A form adapts its own `DataContext`; a child control
can take a model directly or through `forms.set_data_context(control, model)`,
and CPython bindings, including TwoWay ones, see a managed model. Direct routed events such as `Loaded` or
`MouseEnter` cannot be observed inside templates under CPython and fail at load,
except inside a `ContextMenu` or `ToolTip`; elsewhere in templates mouse-button
events are rebuilt from `MouseDown`/`MouseUp`. Reading a
form's `DataContext` returns the Python model, which the form keeps alive. The
controller keeps all backend state in one `_pyrevit_backend` attribute, so
subclasses may use names such as `_events`, `_window` or `_closed`. A native
root property assigned before the XAML loads, as `script.load_ui` windows may
do, is applied after loading unless the XAML root sets it, as with
`LoadComponent`. A controller is accepted wherever .NET expects a type its
native root satisfies (`child.Owner = parent`,
`WindowInteropHelper(window)`, `MessageBox.Show(window, ...)`); `object`
targets such as `Tag` keep the Python object.

IronPython continues to populate its CLR-derived windows with
`wpf.LoadComponent`. CPython owns a native WPF window through a Python controller;
it creates no Python-derived CLR window types, avoiding type registration
collisions on repeated commands. Its loader preserves XML namespace prefixes,
prepends theme/localization dictionaries before parsing, resolves named controls,
and attaches control events after loading. Because handlers attach after
parsing, `Checked` and `SelectionChanged` are replayed once for controls that
load checked or selected, but only where IronPython's attribute-ordered loader
would have delivered them: when the state takes effect after the event
attribute, or the element sets no state attribute. `IsChecked`, `SelectedIndex`,
`SelectedItem`, `SelectedValue` and `IsSelected` take effect at their attribute
position, but a selection also waits for its items: child items and property
elements count as after every attribute, and an `ItemsSource` attribute at its
own position. Other events raised during
parsing, such as `TextChanged`, are not replayed. Event attributes are found
by reflecting the element's type, including `clr-namespace` types from loaded
assemblies; the fixed list in `forms/_xaml.py` is only the fallback for types
that do not resolve. Names inside resource entries are
resolved through their resource dictionary. Template names remain in their own
namescopes; template event sources are tagged with a `Uid` and matched from
root-level routed handlers, or get a direct handler when the tunnelling preview
event first reaches them, so WPF's handled-event order is preserved. Direct
(non-routed) events such as `MouseEnter` are not supported inside templates.
Template elements inside a `ContextMenu` or `ToolTip`, whose events never reach
the window, are marked with the `PythonEvents.Hook` attached property instead;
WPF hands each instance to the backend as it creates it, and the handlers attach
to that instance directly, as IronPython attaches template handlers.
CPython reactive models expose
a managed `BindingModel` for two-way WPF binding while selector results retain
the original Python or Revit object identity.

Plain Python data reaches WPF under CPython the way it does under IronPython.
The CPython engine loads `pyRevitLabs.PyRevit.Forms.Binding` and registers its
pythonnet codecs (`PythonBinding.RegisterConversions`) before the first script
runs, so conversions never depend on whether an earlier command imported
`pyrevit.forms`; importing the CPython backend (`forms/backends/_proxies.py`)
only adds the Reactive model hooks and repeats the registration as an idempotent
fallback. A Python list, tuple
or other iterable assigned to a non-generic `IEnumerable`, `IList` or
`ICollection`, such as `ItemsSource`, becomes a `PythonListProxy`. That proxy
reads sized sequences live, so `Items.Refresh()` shows edits to the Python list,
and copies other iterables once. A plain class instance or namedtuple assigned to
`object`, such as `DataContext`, `Tag` or a list item, becomes a
`PythonObjectProxy`. Its property descriptors read and write attributes live and
convert values to CLR `bool`, `int`/`long`, `double`, `string`, null or nested
proxies, so triggers, sorting, filters, `DisplayMemberPath` and
`SelectedValuePath` behave as under IronPython. Both the proxy and the
`BindingModel` type each property by its current value, as IronPython 3 does,
so an `int` binds to a `double` target such as `ProgressBar.Maximum`. The proxy
reuses the value read for that type as the binding's first value, so a binding
runs a getter once and a generator binds whole; later reads such as
`UpdateTarget` call the getter again.
`set_data_context` turns a Python list into a live list proxy, so
`{Binding Count}` resolves and WPF can hash the context. A Reactive model assigned to
`object` gets its `BindingModel` adapter, and a Python `int` becomes a CLR
`Int32` (or `Int64` when larger) rather than a pythonnet `PyInt`, so values
stored in that adapter match `SelectedValuePath` and trigger values. Every proxy, and every tracked
adapter, goes back to Python as the original object: `ItemsSource`,
`SelectedItem`, `Items[i]`, event arguments, filter predicates and
`DataContext`. Object proxies of hashable values compare with Python `==` and
`hash()`, so an equal object assigned to `SelectedItem` selects its item in a
Python list; unhashable ones and list proxies compare by identity. Proxies take
the GIL on each access.
`set_data_context` also turns a plain `dict`, or a dict subclass such as
`OrderedDict`, into a `PythonObjectProxy` over its string keys
(`PythonBinding.DictSource`). A class deriving from both `dict` and `Reactive`
takes the `Reactive` route instead: it gets a `BindingModel` whose instance
attributes bind, and its dictionary keys are not copied into that model.
`{Binding key}` and `{Binding [key]}` read the key and, two-way, write it back;
`{Binding [key]}` also creates a missing key. Nested plain dicts bind through
`[outer][inner]` or `outer.inner`. A missing key is not inserted, even in a
`defaultdict`. `{Binding [key]}` reads a missing key as null, so
`TargetNullValue` applies; `{Binding key}` and `outer.inner` find no property, so
WPF uses `FallbackValue`, or the target property's default when none is set. A
read checks the dict's own storage for the key before `dict[key]`, so
`__missing__` defaults (a `Counter`'s 0) and a subclass's virtual keys, whether
from `__contains__` or `__getitem__`, are not seen. Only dict proxies have keys;
the indexer of any other proxy reads null. A dict subclass reached through a
path, such as an attribute or a list item, is an iterable like any other:
`{Binding od}` lists its keys and `{Binding od.Count}` counts them. A dict
reaching WPF any other way is not converted and stays a pythonnet object, where
`{Binding [key]}` is unsafe: a `Tag`, a dict assigned straight to a child
control's `DataContext` (use `set_data_context`), a dict held by a `Reactive`
model attribute, and a dict added to an `ObservableCollection`. CLR code that
receives a dict as `object`, such as `output.inject_script(..., attribs={...})`,
keeps working. Non-string keys are not bound, and a dict assigned to
`ItemsSource` lists its keys.
The codecs are process-wide and claim only those four CLR
targets, plus reference types a form's native root satisfies; Python lists
passed as `object`, dicts and other builtins stay pythonnet objects. The bundled
pythonnet also converts any Python value assigned to a `bool` or `bool?`
property, field or delegate return by truthiness, and does so for a method
argument when no overload accepts it otherwise, so `args.Handled = re.match(...)`
works as under IronPython. A Python class that only implements .NET interfaces,
such as an `IValueConverter`, gets a generated CLR type without `__namespace__`,
in a namespace named after its module, and a re-run command that redefines the
class reuses it. That type is keyed by the defining file's `__file__` too, so
same-named classes from different scripts never share a CLR type. A class with
an explicit `__namespace__` is keyed by namespace, name and members alone, and a
class that derives from a .NET class gets a generated type only with one; the
rule for script authors is in
[CPython scripts](build-extensions/scripting/cpython.md#implement-revit-apis-net-interfaces-with-cpython-and-pythonnet).
Generated classes run the full class-creation protocol (`__set_name__`,
`__init_subclass__`) and expose `__dict__`, so `functools.cached_property`
works. `pyrevit.framework.wpf` under CPython offers `LoadComponent` for plain CLR
targets such as a new `DataTemplate`, and raises `PyRevitCPythonNotSupported` for
Python-derived windows and controls. The bundled pythonnet asks codecs whether
they apply outside its registry lock, so a codec that runs Python cannot
deadlock another thread holding the GIL.

| API | IronPython | CPython |
| --- | --- | --- |
| `alert`, `alert_ifnot` | Supported | Supported |
| `pick_file`, `pick_folder`, `save_file`, Excel picker wrappers | Supported | Supported |
| `GetValueWindow` string/date/slider/dropdown modes and input wrappers | Supported | Supported |
| `WPFWindow`, `TemplateUserInputWindow` | Existing behavior | Modal custom XAML, deferred event handlers and direct CLR event subscriptions; individual tool workflows still require migration review |
| `SelectFromList`, `CommandSwitchWindow`, `SearchPrompt` | Supported | Supported, including filtering, groups, checks and keyboard acceptance |
| `Reactive`, `reactive`, `TemplateListItem` | Supported | Supported through managed binding adapters |
| View/sheet/revision/schedule/template/level/document/parameter selectors | Supported | Supported |
| `settings_window` | Supported | Supported, including dynamically created control callbacks |
| Progress/warning bars | Supported | Supported within a synchronous command scope |
| Persistent modeless windows, dockable panels, `activate_open_window` | Supported | Supported through composed WPF roots and a managed Revit pane provider; requires a live Revit session |
| Color picker, image/family-parameter selectors, notifications | Supported | Implemented; live coverage remains incomplete |
| Other legacy forms exports | Existing behavior | Unsupported unless listed in `_common.__all__` |

Unported CPython APIs continue to raise `PyRevitCPythonNotSupported` with the
feature name. For a name IronPython exported before the split (for example
`CPDialogs` or `Autodesk`), the error is a plain `PyRevitCPythonNotSupported`,
so `from pyrevit.forms import <name>` and code catching it around imports keep
the "not supported under CPython" message; `hasattr` on such a name raises it
too. Any other unknown name, or a submodule whose import fails, raises a
subclass that is also an `AttributeError`, so `hasattr` and `getattr` with a
default treat it as absent and `from pyrevit.forms import <name>` reports
`ImportError`. `GetValueWindow` rejects an unknown `value_type` with
`PyRevitException` on both engines before creating any control. Standard form
signatures and engine selection are unchanged.
WebView forms and changing the default Python engine are separate workstreams
under [the CPython migration RFC](https://github.com/pyrevitlabs/pyRevit/issues/3567).

CPython forms must be created on the Revit STA UI thread. Modal callbacks execute
within the dialog lifetime; they do not establish an independent Revit API
context. Accept publishes the response before closing; Escape or window close
returns `None`. Close and failed initialization release event callbacks and
theme subscriptions. A callback exception surfaces as under IronPython whenever
Python code is below the event: it leaves `RaiseEvent`, or `ShowDialog` (which
WPF leaves open), and the window stays open. Input that reaches a callback with
no Python code below it, such as a click on a modeless window or a dockable
page after its command finished, logs the exception instead of letting it reach
the WPF Dispatcher, where it could terminate Revit.

Run `dotnet test dev/pyRevitLabs/tests/pyRevitLabs.PyRevit.Forms.Tests/pyRevitLabs.PyRevit.Forms.Tests.csproj -c Release`
for real WPF/pythonnet tests on .NET Framework 4.8, .NET 8 and .NET 10 using the
shipped CPython interpreter. The fixture substitutes Revit dependencies; it does
not validate Revit ownership or host events. The proxies have their own real-WPF
tests in `dev/pyRevitLabs/tests/pyRevitLabs.PyRevit.Forms.Binding.Tests`. Portable tests
live in `dev/tests/python/library/test_forms_*.py` and run through the shared runner
with `pipenv run test --language python`; `pytest` on one of those files suits a focused run.
The sibling `pyRevitLabs.PyRevit.Forms.IronPython.Tests` project drives the same
interactive cases with the shipped IronPython 2.7 and 3 engines (select with
`-p:IronPythonVersion=IPY2712PR` or `IPY342`). The build pipeline's test gate
runs both projects, each IronPython engine, and the proxy tests; they open real
WPF windows, so they need a desktop session, but `OffscreenWindows` places those
windows off-screen and without activation so a local build stays usable. Inside
Revit, run `pyrevit.unittests.forms_acceptance.run(doc)`
through pyRevit MCP with each engine and `dry_run=true`. The runner creates real
selector fixtures and always rolls its transaction group back. It covers modal
control events, two-way binding, selection identity, settings and scoped
overlays, but not the native picker or persistent dockable-panel behavior. The DevTools **Debug → Forms Tests** pulldown runs this
suite under each engine (**Test IronPython Forms**, **Test CPython Forms**) and
opens the forms by hand (**Test IronPython Forms Manual**, **Test CPython Forms
Manual**) for picker, ownership and theme inspection.

Run `python dev/scripts/forms_usage.py` to inventory bundled-tool references,
excluding DevTools. It prints a JSON report with the number of references to
each forms API, the files it could not parse, and, for the APIs that CPython
does not support, supports only modally, or supports only with a Revit host, the
files that reference them. It also audits every bundled
custom XAML handler declaration against the CPython deferred-event registry. It
counts API references and does not run any tool workflow, so it is an
API-coverage guardrail, not evidence that all tool workflows are compatible: native CLR
subclass assumptions, persistent pane lifetimes and callbacks requiring a Revit
API context require live Revit validation.
