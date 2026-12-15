# Theming and dark mode

Revit 2024 introduced a light/dark UI theme. pyRevit follows it: ribbon icons, panel backgrounds,
and WPF forms all switch with the host, and a theme change applies without reloading the session.

On Revit 2021–2023 the theme API *is* present and reports `Dark`, but the ribbon button bar and the
window chrome stay light, so pyRevit keeps the light assets on those hosts - dark icons drawn on a
light ribbon are invisible. Everything below degrades to the light theme, and no bundle key or form
attribute needs removing to build for those versions.

## How the theme is detected

`RevitThemeDetector` reads Revit's active `UITheme` through reflection rather than a compile-time
reference, so the same detector logic supports every supported Revit version. The loader uses
the `net48` assembly for Revit 2021–2024 and the `net8.0` assembly for Revit 2025 and later.
When the API is missing the detector reports light.

The detector also takes the running host's Revit year, read from the `UIApplication` the loader
already holds, and reports light for anything before 2024 so the reported theme is reconciled
against what the ribbon actually paints. Every consumer goes through that gate: `IconManager`,
`PanelBuilder` and `SmartButtonScriptInitializer` share one detector, and the loader's live refresh
calls `RevitThemeDetector.IsDarkRibbonTheme`. The Python Shell keeps its own copy of the rule in
`PyRevitLabs.PyRevit.Shell.RevitThemeDetector`, and `pyrevit.forms.is_dark_theme()` applies the
same bound.

Two consumers sit on top of it:

- `RevitThemeChangeMonitor` subscribes to Revit's `ThemeChanged` event and drives live refreshes.
- `RibbonThemeRegistry` holds the refresh actions for ribbon icons and panel backgrounds, so a theme
  switch repaints them in place.

From Python, `pyrevit.forms.is_dark_theme()` returns the current state, and always returns `False`
on Revit versions without the theme API.

## Ribbon icons

A bundle ships a dark variant by placing `icon.dark.png` next to `icon.png`. The pattern is exact
and case-insensitive — no other suffix is recognised:

```text
MyButton.pushbutton/
  bundle.yaml
  script.py
  icon.png            # used in light theme, and on Revit 2021-2023
  icon.dark.png       # used in dark theme
```

A bundle with no `icon.dark.png` keeps using `icon.png` in both themes. That is usually fine for
full-colour icons and usually wrong for monochrome line-art, which disappears against a dark ribbon.

## Panel backgrounds

`*.panel` bundles declare `background_dark` alongside `background`. Both accept a single colour or a
map of `panel` / `title` / `slideout`, and each area falls back to its light colour when the dark
form leaves it unset.

See [Panel background colors](extensions.md#panel-background-colors) for the full key reference.

## WPF forms

### The palette

`pyrevitlib/pyrevit/forms/Theme.xaml` is a central resource dictionary that re-templates the
standard WPF controls — `Button`, `TextBox`, `ComboBox`, `ListBox`/`ListView`, `CheckBox`,
`RadioButton`, `Expander`, `GroupBox`, `TabItem`, `ScrollBar`, `ContextMenu`, `MenuItem`, `ToolTip`,
`Separator`, `Label`, `DataGrid` — against named brushes instead of literal colours.

Every pyRevit WPF control gets a semantic palette injected into its resources at construction. Each
entry exists as both `pyRevit<Name>Color` and `pyRevit<Name>Brush`:

| Group | Names |
|---|---|
| Surfaces | `WindowBackground`, `ChromeBackground`, `ControlBackground`, `ButtonBackground`, `ContrastBackground` |
| Text | `WindowForeground`, `ContrastForeground`, `SubtleForeground`, `DisabledForeground` |
| Interaction | `ControlBorder`, `ControlHover`, `ControlPressed`, `ControlOverlayHover`, `ControlOverlayPressed` |
| Selection | `SelectionBackground`, `SelectionForeground` |
| Status | `DangerForeground`, `DangerBackground`, `WarningForeground`, `WarningBackground`, `SuccessBackground` |
| Other | `Icon`, `ScrollBarThumb`, `ScrollBarThumbHover` |

`pyRevitIsDarkTheme` is also set as a resource, for XAML that needs to branch on the theme directly.

Reference them with `DynamicResource` so they track live theme changes:

```xml
<TextBlock Text="Ready"
           Background="{DynamicResource pyRevitWindowBackgroundBrush}"
           Foreground="{DynamicResource pyRevitSubtleForegroundBrush}" />
```

A separate brand palette (`pyRevitDark`, `pyRevitDarkerDark`, `pyRevitAccent`) is constant across
themes and is what the HUD-style overlays use.

### Opting a window in

Theme resolution is **opt-in**. A `WPFWindow` defaults to the light palette, so existing third-party
forms keep rendering exactly as before. Set the class attribute to follow Revit:

```python
from pyrevit import forms


class MyWindow(forms.WPFWindow):
    resolve_theme = True

    def __init__(self, xaml_file):
        forms.WPFWindow.__init__(self, xaml_file)
```

`resolve_theme` is read at class level, so it can be set on a subclass without touching
`__init__` — which keeps a form working on older pyRevit versions that do not know the attribute.

pyRevit's own dialogs (`SelectFromList`, `GetValueWindow`, the settings window, ...) already opt in.

### Title bar

`WPFWindow` recolours the native OS title bar to match, via a `DwmApi` wrapper that toggles
`DWMWA_USE_IMMERSIVE_DARK_MODE` on Windows 10 20H1 and later. On Windows 11 build 22000+ it
additionally sets the exact caption and caption-text colours. The exact-colour operation is a
no-op on older Windows. Before Windows 10 20H1, the title bar stays in the system colour.

## Pages in the output window

Interactive pages in the WebView2 output window cannot use `Theme.xaml`, so they restate the brand palette as CSS custom properties scoped to the page root. The [Attribute Editor](tools/attribute-editor.md) page is the reference; copy its `attribute_grid.css` tokens for a new page.

| Role | Value | Brand name | Use |
|---|---|---|---|
| Chrome | `#2c3e50` | `pyRevitDark` | Toolbars and header bars, in both themes |
| Ink and dark surfaces | `#23303d` | `pyRevitDarkerDark` | Text on light surfaces, text on amber, dark-theme panels |
| Accent | `#f39c12` | `pyRevitAccent` | Primary action, active cell, focus ring, fill handle |
| Success | `#618401` | | Success marks (`#a6d34a` on dark) |
| Error | `#c7254e` | | Rejected values (`#ff7b9c` on dark) |
| Warning | `#e17700` | | Conflicts (`#ffa24d` on dark) |

The status colors are the ones in `pyrevitlib/pyrevit/output/outputstyles.css`. Amber is never used for text on a light surface, where it does not reach contrast, and text on an amber fill is the dark ink. Selection is a navy tint, so it does not compete with the amber active cell. A page follows the host theme with a `data-theme` attribute on its root (set from `pyrevit.forms.is_dark_theme()`), or with `prefers-color-scheme` when it has no Python side.

Older pages (Diagnose Invisibility, Section Box Navigator) predate this and use the output window's own ink `#233749` with a blue accent.

## Writing theme-aware forms

- Never hardcode `White`, `Black`, `DimGray` or similar in XAML. Bind to a palette brush instead.
- Use `DynamicResource`, not `StaticResource`, or the control will not follow a live theme switch.
- Check contrast in both themes. `ContrastBackground`/`ContrastForeground` exist for the cases where
  a surface must stay readable regardless of theme.
- A window that declares its own literal `Background` — a transparent overlay, for instance — keeps
  it. Root colours are only forced before the window's own XAML is parsed.

## Agent document tab overlay

Agent runs use the pyRevit amber accent with black foreground for contrast in both UI themes.
Revit versions before 2024 retain the light UI classification described above; the overlay does not depend on their reported dark theme.
The overlay is a temporary style based on the tab's current style.
Tab Coloring detaches the overlay before rebuilding its styles and reapplies it afterward.
Restoration preserves bindings and resource expressions, and skips any property whose current value another add-in replaced.
The [agent runtime reference](agents/approval.md#run-document-tab) describes its duration and configuration.

## Version support

| Revit | Theme API | Behaviour |
|---|---|---|
| 2024+ | `UITheme` available | Full: icons, panel backgrounds, forms, title bar, live switching |
| 2021–2023 | present, reports `Dark`, but the UI stays light | Light theme everywhere; `is_dark_theme()` returns `False`, `icon.dark.png` and `background_dark` are ignored |
