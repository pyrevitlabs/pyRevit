# Translate pyRevit

pyRevit is being translated into multiple languages. We started first with the languages already supported by Revit.

!!! tip ""

    Please reach out to the [Community](../help/community.md) if you would like to help translate pyRevit to your language

## Languages with translations

The pyRevit and pyRevitTools buttons, windows and messages are translated into these languages. Coverage varies by tool: some windows and messages are still missing in some languages and show in English.

| Language | Locale code |
| --- | --- |
| English (source) | `en_us` |
| German | `de_de` |
| Spanish | `es_es` |
| French | `fr_fr` |
| Chinese (Simplified) | `chinese_s` |
| Korean | `ko` |
| Russian | `ru` |
| Brazilian Portuguese | `pt_br` |

Most of these translations were machine-generated from the English text. Reviewing them as a native speaker and fixing wrong or awkward wording is the most useful contribution right now. To add one of the other languages listed in **Region Settings**, add a file or entry for its locale code wherever there is an `en_us` one. Use the code that Region Settings shows in parentheses next to the language, such as `it_it`. [Bundle metadata](../build-extensions/bundles/metadata.md) also lists aliases such as `italian`, which work too, but stick to the Region Settings code so the files are easy to find.

## Where translations are stored

Translations are not limited to `bundle.yaml`. Each kind of text has its own place:

| Text | Stored in | Loaded by |
| --- | --- | --- |
| Button title, tooltip and help URL | `bundle.yaml`, one entry per locale code | the pyRevit loader |
| Text in a WPF window | `<name>.ResourceDictionary.<code>.xaml` next to `<name>.xaml` | `forms.WPFWindow`, automatically |
| Messages from a script (alerts, prompts, output) | a dictionary in the script, or `<name>.ResourceDictionary.<code>.xaml` files | `pyrevit.coreutils.applocales` |

Resource dictionaries are not tied to a bundle. Shared windows and messages use the same kind of files: the forms in `pyrevitlib/pyrevit/forms`, the panes in `extensions/pyRevitTools.extension/lib`, and the preflight checks, which share `extensions/pyRevitTools.extension/checks/locale/Checks.ResourceDictionary.<code>.xaml`.

All three follow the language chosen in pyRevit **Settings > UI / UX > Region Settings**. When no language is set there, they follow the Revit language, and English when pyRevit has no translation for that language. Reload pyRevit after changing it to see your translation.

## Button names and tooltips

Add one entry per locale code under `title` and `tooltip` in the bundle's `bundle.yaml`:

```yaml
title:
  en_us: Find Range of Roof Slopes
  de_de: Liste alle Dachneigungen auf
tooltip:
  en_us: List all roof slopes in the model, with the roofs that use each slope.
  de_de: Listet alle Dachneigungen im Modell auf.
```

See [Bundle metadata](../build-extensions/bundles/metadata.md) for the format.

## WPF windows

A window loaded with `forms.WPFWindow` merges a resource dictionary automatically. For `ui.xaml`, pyRevit looks for these files, in this order, and uses the first one it finds:

1. `ui.<code>.xaml`: a complete translated copy of the window.
2. `ui.en_us.xaml`: a complete English copy.
3. `ui.xaml` with `ui.ResourceDictionary.<code>.xaml` merged.
4. `ui.xaml` with `ui.ResourceDictionary.en_us.xaml` merged.
5. `ui.xaml` alone.

`<code>` is any code of the current language, so `ui.ResourceDictionary.pt_br.xaml` and `ui.ResourceDictionary.portuguese.xaml` both match Brazilian Portuguese. Option 3 is the usual one. The dictionary holds one `String` per key:

```xml
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:system="clr-namespace:System;assembly=mscorlib">
    <system:String x:Key="Title">Params2Param - Copy Parameter Values</system:String>
    <system:String x:Key="SelectCategory">Select Category:</system:String>
</ResourceDictionary>
```

The window refers to the keys with `DynamicResource`, and the script reads them with `get_locale_string`:

```xml
<Window Title="{DynamicResource Title}">
    <Label Content="{DynamicResource SelectCategory}"/>
</Window>
```

```python
from pyrevit import forms, script


class MainWindow(forms.WPFWindow):
    def __init__(self):
        forms.WPFWindow.__init__(self, script.get_bundle_file("ui.xaml"))

    def warn_no_category(self):
        forms.alert(self.get_locale_string("SelectCategory"))
```

!!! warning

    Only one dictionary is merged: the one for the current language, or the English one if that file does not exist. A key missing from a translated file is not filled in from English, so that text stays empty in the window, and `self.get_locale_string` returns the key itself unless you pass a `default`. Keep the same keys in every language file.

To merge a dictionary into something other than the window, such as an item template, get its path with `applocales.find_locale_file(script.get_bundle_file("template.xaml"))`. It follows the same language order and returns `None` when no file exists.

The `*.Keywords` strings of the Settings window are not shown. Its search box finds a section by them, so keep the English words and add the ones a user of your language would type.

## Messages in scripts

Text that a script shows outside a WPF window, such as `forms.alert` messages, `output` tables and prompts, is translated with `pyrevit.coreutils.applocales`. pyRevitTools scripts usually wrap the lookup in a small helper at the top of the script.

### A few strings: a dictionary in the script

Keep the translations next to the code and look them up with `applocales.get_locale_string`. pyRevitTools names this helper `_ls`. Save the script as UTF-8 and keep the `coding` line at the top, which IronPython 2.7 needs for non-English text:

```python
# -*- coding: utf-8 -*-
from pyrevit import forms
from pyrevit.coreutils import applocales

STRINGS = {
    "select_viewport": {
        "en_us": "Select a Viewport first.",
        "de_de": "Bitte zuerst ein Ansichtsfenster auswählen.",
    },
}


def _ls(key):
    return applocales.get_locale_string(STRINGS[key])


forms.alert(_ls("select_viewport"), exitscript=True)
```

`get_locale_string` tries the codes of the current language (the one chosen in Region Settings, or the Revit language when none is chosen), then `en_us`. It returns `None` when neither is in the dictionary, so always include `en_us`.

### More strings: a resource dictionary per language

Put the strings in `resources.ResourceDictionary.<code>.xaml` files in the bundle, in the same format as for WPF windows, and look them up with `applocales.get_locale_string_from_xaml`. pyRevitTools names this helper `_t`:

```python
from pyrevit import forms, script
from pyrevit.coreutils import applocales

RESOURCES = script.get_bundle_file("resources.xaml")


def _t(key):
    return applocales.get_locale_string_from_xaml(RESOURCES, key)


forms.alert(_t("no_sloped_roofs"), exitscript=True)
```

The helper reads each dictionary file once and reuses it until the file changes, so looking up every string through it is cheap.

`resources.xaml` itself does not have to exist: its path only tells pyRevit where to find the `resources.ResourceDictionary.<code>.xaml` files. See the **Find Range Of Roof Slopes** bundle for a complete example.

The lookup is per key and uses the language chosen in Region Settings, or the Revit language when none is chosen. When the translated file lacks a key, the English file is used for that key, and when the English file lacks it too, the key itself is returned. Only `String` entries are read.

## Send your translations

Send translations as a pull request. See [Contributing](../CONTRIBUTING.md).
