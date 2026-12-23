# Repository organization

The pyRevit repository is organized in the following folders:

- `bin` is **not tracked in git**. It holds runtime binaries (DLLs, engines, CLI, CPython under `cengines/`, etc.) produced locally by `dotnet run -- ci` in [`build/`](https://github.com/pyrevitlabs/pyRevit/tree/develop/build) or downloaded by `pyrevit clone` / `pyrevit clones update` from public CI Release assets. See [Clone workflows](dev-guide.md#clone-workflows) for the two supported setups. Static sources live under [`release/bin-assets/`](https://github.com/pyrevitlabs/pyRevit/blob/develop/release/bin-assets/), [`release/cengines/`](https://github.com/pyrevitlabs/pyRevit/blob/develop/release/cengines/), and [`release/pyrevit-hosts.json`](https://github.com/pyrevitlabs/pyRevit/blob/develop/release/pyrevit-hosts.json).
- `build` is the C# ModularPipelines project that builds, stamps, signs and publishes the product, plus its own unit tests in `build/tests/`. See [`build/README.md`](https://github.com/pyrevitlabs/pyRevit/blob/develop/build/README.md) and [CI/CD](ci-cd.md).
- `dev` holds C# source and developer tooling. C# suites live under their owning area's `tests/` directory; see the [test ownership map](testing.md#ownership-and-placement). `dev/tests` owns shared discovery, coverage baselines, and API-free Python suites under `python/tooling/` and `python/library/`. `dev/checks` holds compatibility and config validators; `dev/hooks` holds the C# formatting hook. CI and local validation use `python dev/tests/run_tests.py`.
- `docs` holds the sources of the [documentation website](README.md), built with mkdocs. `docs/gen_ref_pages.py` generates the reference API from the `pyrevitlib/pyrevit` docstrings and copies the `*.md` files of the repository root into the site. `docs/static` and `docs/images` hold the website assets.
- `extensions` holds the pyRevit extensions and the `extensions.json` catalog. `pyRevitCore.extension` builds the `pyRevit` ribbon tab. `pyRevitTools`, `pyRevitTags`, `pyRevitTutor`, `pyRevitTemplates` and `pyRevitBundlesCreatorExtension` ship tools that can be enabled from the Extensions button inside pyRevit. `pyRevitDevTools` and `pyRevitDevHooks` are for contributors: DevTools runs tests and checks that pyRevit, and your modifications, work in a live Revit; DevHooks logs hook events.
- `extras` holds auxiliary scripts: the dark mode icon generator (`dark_mode`) and the bundle translation scripts (`bundle_translations`).
- `licenses` contains the licenses of the included third party projects.
- `pyrevitlib` contains pyRevit's Python libraries and related projects'. It is the library user scripts import to ease Revit API development.
- `release` contains the static assets and installer scripts needed to build the final products (the pyRevit and pyRevit CLI installers), including `LICENSE.rtf`, the copy of the license that the CLI MSI installer shows.
- `site-packages` is the collection of third-party Python packages that pyRevit makes available to scripts. The default engine is IronPython 2.7.12, so the packages must be compatible with it.
- `.github` holds the GitHub Actions workflows, issue and pull request templates, and the agent skills under `.github/skills`.
- `.claude` holds only `rules/`, the path-scoped agent rules, such as the one for the shipped agent skills; git ignores the rest of the folder.
- `.cursor` configures Cursor cloud agents: the docs server, the toolchain bootstrap and the worktree setup commands.
- `.vscode` holds VS Code snippets for pyRevit scripts and `bundle.yaml` files under `snippets/`. Its `settings.json` is personal: git ignores it.

The root of the repository also holds these files:

- `.pyrevitargs` records the deployment arguments of a clone: the image URL, the branch and the deployment name. The clone reader loads it from the clone root, git clones included, so it stays tracked. The installers ship the copy in `release/`.
- `conftest.py` classifies every pytest and unittest case by level and environment, as described in [Testing](testing.md).
- `pyproject.toml` holds the settings of ruff docstring linting, pytest and coverage.
- `Pipfile` and `Pipfile.lock` pin the Python tooling and the documentation build dependencies.
- `pyRevitfile` defines the engines and deployment profiles.

