# UI bundles

!!! tip ""

    Start with the short introduction to bundles at [Your first command](../tutorials/first-command.md).  
    See [Bundle metadata](metadata.md) for the `bundle.yaml` file and [Bundle lib and bin](lib-and-bin.md) for the `lib/` and `bin/` folders.  
    The other bundle types are on [Command bundles](command-bundles.md) and [Advanced bundles](advanced-bundles.md).

UI bundles are designed to create easily sharable UI layouts for the **Command Bundles**

A UI bundle is a bundle that can contain command bundles and other UI bundles. 

## All UI Bundles

The requirements and conventions below are shared among all UI bundles

```text
optional:
    - bundle.yaml         # includes bundle metadata e.g. layout, title, tooltip
    - icon.png            # for Revit UI icons
    - icon.dark.png       # for Revit UI icons in Dark mode
    - lib/                # can include a lib/ directory that hosts modules required by the commands inside this bundle
    - bin/                # can include a bin/ directory that hosts binaries required by the commands inside this bundle
```

### Bundle Layout Directives

UI bundles can provide directives on how the child bundles should be ordered in Revit UI. These directives are defined in the bundle file and are limited to UI bundles only.

!!! tip ""

    See [Bundle Layout](layout.md) for  more information about layout directives

**Example**

```yaml
# layout directives are listed in order under `layout` key
layout:
  - Logs
  - -----
  - Unit Tests
  - Bundle Tests
  - Misc Tests[title:Third-Party\nUnit Tests]
  - Debug Dialog Config
```

## Tab UI Bundle

This bundle creates a Tab in the Ribbon with the bundle name. The rest of the required and optional components are identical to **All UI Bundles**

```text
extension: .tab
can_contain: Only .panel bundles; all other bundles will be ignored
```

A tab named `Modify.tab` with `native: true` in its `bundle.yaml` extends the native Revit Modify tab instead of creating a new tab. Without `native: true` it stays a regular pyRevit tab. See [Modify Tab](layout.md#modify-tab).

## Panel UI Bundle

This bundle creates a Panel in a Ribbon Tab with the bundle name.

```text
extension: .panel
can_contain: All other command and UI bundle types
```

### Panel Background

You can set the background color for main, title, and slideout parts of a panel in the bundle metadata file. The colors are in CSS style and can be in ARGB or RGB format. Note that colors need to be wrapped in quotes since # is a comment character in YAML

```yaml
# set background for all parts
background: '#ff0000'                   # or ARGB e.g. #ff0000ff

# or for individual parts
background:
  panel: '#ff0000'
  title: '#00ff00'
  slideout: '#0000ff'
```

### Collapsing Panels By Default

If you have a lot of panels on your tab, you might want to set some of those tabs to be collapsed by default so they don't take space on the tab bar. Users can hover over the panels to see the tools. Set the option below in the Panel bundle file.

```yaml
collapsed: true
```

This is how the panels would show up (collaped) and expand when user hovers over the panel.

![](../../assets/build-extensions/bundles/command-bundles/66415326-338e7200-e9b0-11e9-8c18-2c4b1c6ba2bd.gif)

### Filtering Panels By Category

Panels on `Modify.tab` accept a `categories` list in the panel bundle file to limit them to selections of those Revit categories. See [Category Filter](layout.md#category-filter).

```yaml
categories:
  - Walls
```

## Stack UI Bundle

This bundle creates a stack of 2 or 3 buttons in a panel.

```text
extension: .stack
can_contain:
    - Pull-down UI bundle
    - Split-button UI bundle
    - Split-push-button UI bundle
    - All command bundles

max_children: 3 bundles total (of any kind)
```

### Icon-Only Stacks

Set `show_text: false` in the stack's `bundle.yaml` to show the buttons as icons only, like the stacks of the native Revit ribbon. Without it, a stack shows each button's icon and title.

```yaml
show_text: false
```

- A stack of 2 buttons becomes two large icon-only buttons that fill the height of the stack. They use each button's 24x24 icon, or its 32x32 icon when the button's own `bundle.yaml` sets `large_icon: true`. Give every button a `tooltip`, since the title is no longer shown.
- Removing the key and reloading pyRevit brings the text back.
- A stack of 3 buttons keeps its small rows and only loses the text.
- Revit's API has no setting for this; pyRevit applies it through `Autodesk.Windows`, which is not a supported API, so it can behave differently across Revit versions.

## Pull-Down UI Bundle

This bundle creates a Pulldown Button in a Ribbon Panel or a Stack, with the bundle name and icon.

```text
extension: .pulldown
can_contain: Other Command bundles
```

## Split-Button UI Bundle

This bundle creates a Split Button button in a Ribbon Panel or a Stack, with the bundle name and icon.

```text
extension: .splitbutton
can_contain: Other Command bundles
```

## Split-Push-Button UI Bundle

This bundle creates a Split Push Button button (The sticky split button) in a panel or a stack, with the bundle name and icon.

```text
extension: .splitpushbutton
can_contain: Other Command bundles
```

## Context-Menu UI Bundle

!!! note "Revit 2025 or newer"

    Older Revit versions do not let add-ins extend the right-click menu. pyRevit skips the bundle there.

This bundle adds commands to the menu that opens on a right-click in the drawing area or the Project Browser. It is not part of the ribbon, so it goes directly in the extension folder, next to the `.tab` bundles.

```text
extension: .contextmenu
can_contain:
    - .pushbutton, .urlbutton and .invokebutton bundles
    - .pulldown bundles, which become submenus and can contain the same bundles
```

```text
MyExtension.extension/
  MyTab.tab/
  My Tools.contextmenu/
    bundle.yaml
    Match Type.pushbutton/
      bundle.yaml
      script.py
    Walls.pulldown/
      Join All.pushbutton/
        script.py
```

Revit shows the bundle's items in a flyout named after its `title`, or after the folder when there is no title. Bundles with the same title share one flyout, also across extensions. `layout` orders the items and `---` adds a separator. `min_revit_version`, `max_revit_version` and `is_beta` work as they do on the ribbon. If the extension itself has a `layout`, it has to list the `.contextmenu` bundle too, or the menu is hidden.

Other bundle types are skipped with a warning.

To add a button that is already on the ribbon, without a copy of its folder, set the [`context_menu`](metadata.md#right-click-menu) key in its bundle file.

### Showing Items In Context

A button's [`context`](context.md) decides whether its item is in the menu: an item whose context does not match is left out, not greyed out, and a submenu left without items is left out too. A button without `context` is always shown. For example, `context: active-project-browser` shows an item only for a right-click in the Project Browser.

pyRevit checks each context on every right-click and runs no script to do it, so a script can't change the menu while it opens.

### Running Commands

A click runs the button's script, and `Shift`-click runs its `config.py`. As on the ribbon, a title ends with a dot when the button has one.

A command in the menu has no ribbon button, so functions that read or change the button, such as `script.toggle_icon()`, have nothing to act on. `icon.png` and `shortcuts` have no effect.

### Revit Limitations

- Menu items have no icons, and Revit does not show their tooltips in the status bar.
- Revit enables only about 200 context menu commands, counted across add-ins, and greys out the rest. Keep these menus for the tools people reach for most.
- Commands run from the menu are not added to *Repeat Last Command* or *Recent Commands*.
- In the Project Browser, Revit shows an empty flyout when none of its items match.
- Revit can't remove a flyout. After you rename or delete a `.contextmenu` bundle, or change the flyout name in a `context_menu` key, and reload pyRevit, restart Revit to get rid of the empty flyout it can leave in the Project Browser.
