# Agent Instructions

Agent rules for the pyRevit repository.

---

## Repository organization

See [`docs/repo-organization.md`](docs/repo-organization.md).

## Project overview

pyRevit is a Rapid Application Development (RAD) environment for Autodesk Revit. It lets users write automation tools in Python (IronPython 2.7.12 default, CPython 3.12.3, or IronPython 3.4.2), C#, or VB.NET. The project also ships a CLI utility for deployment and a telemetry server for usage tracking.

## Architecture overview

See [`docs/architecture.md`](docs/architecture.md) (also links to [`docs/extensions.md`](docs/extensions.md)).

## Supported Revit versions

- Revit 2021–2024: .NET Framework 4.8.
- Revit 2025–2026: .NET 8.0 /.NET 10
- Revit 2027+: .NET 10.0

## Languages and technologies

- **Python**: IronPython 2.7.12 (default), CPython 3.12.3, IronPython 3.4.2.
- **C#**: .NET Framework 4.8, .NET 8.0, or .NET 10.0, depending on Revit version — see [Supported Revit versions](#supported-revit-versions).
- **Go**: pyRevit autocomplete application (`dev/pyRevitLabs/pyRevitCLIAutoComplete`).
- **Build tools**: .NET 10, ModularPipelines, Visual Studio 2022, MSBuild, Inno Setup.

## Build commands

The build is driven by the C# ModularPipelines project under `build/`. To verify a change builds, run from `build/`:

```powershell
# Default unsigned local build (Channel=none)
dotnet run -c Release -- ci

# Debug build (attach the Visual Studio debugger to revit.exe)
dotnet run -c Debug -- ci
```

The `wip`/`release` channel stamping (`Build__Channel` env var) and the other pipeline modes (`pack`, `sign`, `publish`, `winget`, `notify`) are CI-owned — don't invoke them locally. See `build/README.md` for details.

## Documentation

- User and extension-author docs: [`docs/`](docs), published at [docs.pyrevitlabs.io](https://docs.pyrevitlabs.io). Start at [`docs/build-extensions/index.md`](docs/build-extensions/index.md) for bundles, extensions and scripting.
- Technical docs source: [`docs/`](docs) (mkdocs). Reference API is generated from source docstrings.

Pages under `docs/` follow the [documentation rules](docs/contribute/documentation.md#documentation-rules).

Screenshots and clips for tool guides follow [Tutorial clips](docs/contribute/documentation.md#tutorial-clips); the [`record-tutorial-media`](.github/skills/record-tutorial-media/SKILL.md) skill produces them.

Build and validate before finishing doc changes:

```bash
mkdocs build --strict                 # Build docs, fail on warnings
pipenv run check-docstrings           # Lint docstrings with ruff (report only)
```

## Testing

Follow the repository testing policy in `docs/testing.md`. Every test that uses the Revit API or requires installed/running Revit runs locally outside CI; all other first-party automated tests must be discovered and run in CI. Require effective `Level` and `Environment` tags, allowing class/module defaults. Keep C# test projects beside their owning modules where practical, with shared discovery rather than class-name allowlists. Measure and ratchet coverage per module. Run `python dev/tests/run_tests.py` from the repository root for shared discovery, reports, and coverage gates; use `--list` to inspect classification without executing fixtures.

To test in Revit:

```bash
pyrevit clones add dev <path-to-repo>
pyrevit attach dev default --installed
```

To check agent skills or pyrevitlib helpers against a live Revit through MCP, follow [Testing agent skills and library changes through MCP](docs/testing.md#testing-agent-skills-and-library-changes-through-mcp).

## Development workflow

- `develop` branch: active development — branch from here, PR back into it.
- `master` branch: release material only.
- `docs` branch: documentation website, published by CI — don't push to it directly.

1. Branch from `develop`.
2. Initialize submodules: `git submodule update --init --recursive` (also after switching branches).
3. Install dependencies: `pipenv install --dev`.
4. Install the pre-commit hooks: `pipenv run pre-commit install` (or `pipenv run install-hooks`).
5. Build: `cd build && dotnet run -c Debug -- ci && cd ..`.
6. Test in Revit by attaching the clone — see [Testing](#testing).

## Key configuration files

- `Pipfile` — Python dependencies (requires Python 3.14).
- `pyRevitfile` — Engine definitions and deployment profiles.
- `.pre-commit-config.yaml` — commit-time `ruff format` (Python) and `dotnet format` (C#) hooks; see [Code style](#code-style).
- `.editorconfig` — the C# formatting conventions `dotnet format` enforces.

## Code style

- Python: Google docstring convention. `ruff format` runs automatically on commit via a pre-commit hook for any staged Python file in the repo, except paths excluded by the hook (notably `site-packages/`, `pyrevitlib/rpw/`, and `dev/modules/`); it will reformat and fail the commit for review if it changes anything — install it once with `pipenv run pre-commit install`. Also run `pipenv run ruff check --fix <path>` to lint before finishing; that part isn't hook-enforced.
- C#: matches each area's existing brace convention (see `.editorconfig`: same-line/K&R everywhere except `pyRevitAssemblyBuilder`, `pyRevitExtensionParser`, and `tests` under `dev/pyRevitLoader/`, which use Allman). `dotnet format` runs automatically on commit via the same pre-commit hook for any staged `.cs` file (vendored `dev/modules/` excluded) and will reformat and fail the commit for review if it changes anything.

## Agent skills

Shipped skills under `pyrevitlib/pyrevit/agent/skills` follow [`docs/contribute/agent-skills.md`](docs/contribute/agent-skills.md).
A line states only what an agent would get wrong without it, and a review comment that only asks for an edge-case qualifier is answered with those rules and resolved without a change.

## Commenting guidelines

Don't write inline comments. Ever. Code must be self-explanatory — if it isn't, improve names or extract a well-named function instead of explaining it in a comment. Keep pre-existing comments unless they're clearly outdated.

Exceptions:

- Pragmas required by tooling or the language: `# noqa`, `# type: ignore`, `# pylint: disable=…`, `# coding: utf-8`, shebang lines, encoding markers, license headers.
- `TODO` / `FIXME` / `XXX` with an owner and ticket reference.

## Documentation requirements

**Principle:** document information that is expensive to rediscover from code. Do not document information that is obvious from the name, types, or one line of code. Sparse, high-value docstrings beat padded ones — duplicated information goes stale and misleads the next refactor.

Code tells the agent **how**. Docstrings tell it **what, why, and what must remain true**.

### Scope hierarchy

Information lives in the narrowest scope that carries it:

| Scope | Carries |
|---|---|
| `AGENTS.md` | Conventions, commands every agent needs |
| Module docstring | Why this subsystem exists; its boundaries |
| Class docstring | Responsibilities, lifecycle, invariants |
| Function / method docstring | Contract, side effects, exceptions, non-obvious constraints |
| Inline comment | Pragmas and `TODO`/`FIXME`/`XXX` only — see [Commenting guidelines](#commenting-guidelines) |

### What belongs in docstrings

When applicable, capture:

- **Purpose** — what abstraction or business operation this represents.
- **Contract** — inputs, outputs, important guarantees.
- **Side effects** — DB writes, network calls, filesystem changes, emitted events.
- **Exceptions** — especially domain-specific ones and what they mean here.
- **Invariants** — conditions that must remain true after refactoring.
- **Non-obvious constraints** — ordering, idempotency, thread safety, transaction boundaries, compatibility requirements.
- **Architectural role** — how this symbol relates to the rest of the system (e.g. "Payment providers must not modify subscriptions directly").

Mark dangerous-to-break constraints explicitly with Google-style sections: `Important:`, `Note:`, `Warning:`, `Invariant:`. Treat them as red lines for the next editor.

### What does not belong

- Restating the signature, name, or types.
- Narrating the implementation (`"""Loop through items and add item.price to total."""`).
- Padding trivial functions — if behaviour is obvious from the code, omit the docstring entirely.

### Language rules

- **Python**: Google-style docstrings on **public** symbols (non-underscored) of importable library code: `pyrevitlib/` (except the vendored `pyrevitlib/rpw/`) and any `lib/` folder outside a button bundle (extension, tab, panel, pulldown or stack level). Only `pyrevitlib/pyrevit` is linted (`pipenv run check-docstrings`); the rest is checked in review.
  - Bundle entry points (`*_script.py`, `*_config.py`) and helper modules inside a button bundle folder, including its own `lib/`, are not an API. Their functions and classes are exempt unless a docstring adds a non-obvious contract.
- **C#**: XML `///` doc comments on **public** classes and methods. `<summary>` carries purpose; `<param>` / `<returns>` / `<exception>` cover non-obvious details only.
- Private (underscored Python, `private` / `internal` C#) members are exempt.

When behaviour changes, update the docstring / XML doc in the same change.
