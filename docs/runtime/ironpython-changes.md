# Changes to IronPython

!!! note ""

    This page lists how the third-party Python modules and .NET libraries that pyRevit ships differ from their upstream versions. The Python modules are in `site-packages/`. The .NET libraries are built from the forks under `dev/modules/` and kept as DLLs in `dev/libs/`, which the build copies into `bin/`. [Refreshing vendored dependencies](../ci-cd.md#refreshing-vendored-dependencies-maintainer-only) describes how they are rebuilt.

## Python Modules

### natsort

`natsort/natsort.py` wraps the assignment of `natsort_key.__doc__` in a `try` block that ignores any exception, for IronPython compatibility.

## .NET Dependencies

pyRevit ships recompiled copies of these libraries under its own assembly names and namespaces, so they do not conflict with the versions that other Revit add-ins load.

### Newtonsoft.Json

[See related issues here](https://github.com/pyrevitlabs/pyRevit/issues?utf8=%E2%9C%93&q=is%3Aissue+is%3Aclosed+Newtonsoft)

Recompiled as `pyRevitLabs.Json`: the assembly name and the root namespace.

### MahApps.Metro

[See related issues here](https://github.com/pyrevitlabs/pyRevit/issues?utf8=%E2%9C%93&q=is%3Aissue+is%3Aclosed+MahApps)

Recompiled as `pyRevitLabs.MahAppsMetro`: the assembly name, the root namespace, and the XAML namespaces and resource URIs (`clr-namespace:pyRevitLabs.MahAppsMetro.Controls`, `pack://application:,,,/pyRevitLabs.MahAppsMetro;component/...`).

### NLog

[See related issues here](https://github.com/pyrevitlabs/pyRevit/issues/579)

Recompiled as `pyRevitLabs.NLog`: the assembly name and the root namespace.

### Python.NET

Recompiled as the `pyRevitLabs.PythonNet` assembly, which the CPython engine uses. Its namespace stays `Python.Runtime`.
