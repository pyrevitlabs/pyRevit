# Repository hooks

`format_staged_csharp.py` groups staged C# paths by their owning solution and invokes `dotnet format` once per solution. `.pre-commit-config.yaml` calls it serially; it fails for review when formatting changes a file.

`format_staged_python.py` runs `ruff format` on staged Python files and then removes the trailing comma that ruff adds after `*args` or `**kwargs` and IronPython 2.7 cannot parse (`pyrevitlib/` only). It is one hook because `ruff format` and `check_ipy2_compat.py --fix` undo each other when run as two: each reports a modified file and the commit never passes. Ruff is pinned in `.pre-commit-config.yaml` to the version in `Pipfile.lock`; the hook fails for review when it changes a file.

Install with `pipenv run install-hooks`. Compatibility/config validators used by other hooks live in `dev/checks/`.
