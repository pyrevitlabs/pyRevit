# pyRevit Developer's Guide

This guide is designed to help new contributors set up their development environment, get familiar with the codebase, and start contributing to the project.

!!! note

    This guide is for people that wants to get their hands dirty in the core pyRevit code, the part written in C#.

    It is not for the development of the python side.

## Requirements

Before you begin, you'll need to set up your development environment with the following tools:

### Visual Studio

Install Visual Studio 2022 and select:

- under **workloads**, enable **.NET desktop development**
- under **Individual components** make sure the following are selected:
    - .NET 8.0 Runtime (Long Term Support)
    - .NET 10.0 Runtime
    - .NET Framework 4.8 SDK
    - .NET Framework 4.8 Targeting Pack
    - .NET 3.1 Runtime (MahApps.Metro)
    - NuGet package manager
    - MSBuild

### Python 3

Make sure Python 3.14 is installed on your system (the `Pipfile` requires it).

Download it from the [Python official website](https://www.python.org/downloads/).

### Pipenv

This tool manages Python environments and dependencies.

You can install Pipenv by running:

```shell
pip install pipenv
```

## Git Setup

To contribute to pyRevit, you'll need to set up your Git environment as follows:

### Fork the Repository

Go to the [pyrevitlabs/pyrevit](https://github.com/pyrevitlabs/pyrevit) GitHub page and click on the "Fork" button to create your own copy of the repository.

Make sure to uncheck the "Copy the master branch only" option, since we mostly use the develop branch to make changes.

### Clone workflows

`bin/` is **not in git**. Choose one workflow below. **`develop`**, **`master`**, and published **`v*`** release tags support binary download. Details on CI assets and fallbacks: [CI/CD — Prebuilt binaries for clone](ci-cd.md#prebuilt-binaries-for-clone).

| Profile | You want to… | Get source via | Get `bin/` via |
|---------|----------------|----------------|----------------|
| **1 — Run in Revit** | Use pyRevit without building C# | `pyrevit clone` | Public Release `ci-binaries` (`develop`/`master`) or signed `bin-v{version}.zip` on a published `v*` tag |
| **2 — C# contributor** | Change DLLs and debug in Visual Studio | `git clone` | `dotnet run -- ci` in [`build/`](https://github.com/pyrevitlabs/pyRevit/tree/develop/build) |

#### Profile 1: Run in Revit (CI binaries)

Uses the pyRevit CLI to clone git source **and** download pre-built `bin/` from the [`ci-binaries`](https://github.com/pyrevitlabs/pyRevit/releases/tag/ci-binaries) release (or the matching GitHub Release when `--branch` is a `v*` tag). Normal path on `pyrevitlabs/pyRevit` needs no `GITHUBTOKEN`. Synced forks use upstream Release assets for the same commit SHA.

```shell
pyrevit clone dev --source <repo-url> --dest <parent-directory> --branch develop
pyrevit attach dev default --installed
```

Pin a published release (after the GitHub Release is published, not while it is still a draft):

```shell
pyrevit clone fleet base --branch=v6.5.3.26176+2017 --dest <parent-directory>
```

Refresh source and binaries later:

```shell
pyrevit clones update dev
```

If public Release download fails (diverged fork, private repo), set `GITHUBTOKEN` (`read:packages` and/or `actions:read`) and retry — the CLI falls back to the `PyRevit.UnsignedBin` NuGet mirror and Actions artifacts. See [download order](ci-cd.md#prebuilt-binaries-for-clone).

#### Profile 2: C# contributor (local build)

Use **git**, not `pyrevit clone` — `clone` would pull CI binaries and overwrite the local-build workflow.

```shell
git clone <your-fork-url>
cd pyRevit
git checkout develop
git submodule update --init --recursive
git remote add upstream https://github.com/pyrevitlabs/pyrevit.git

cd build
dotnet run -c Release -- ci
cd ..

pyrevit clones add dev .
pyrevit attach dev default --installed
```

The `ci` pipeline seeds `bin/pyrevit-products.json` from tracked `release/` templates before building labs. No manual `bin/` setup or `Build__Channel` override is required for a first local build.

After pulling source changes, refresh **without** downloading CI binaries:

```shell
git pull
pyrevit clones update dev --skip-bin
cd build && dotnet run -c Release -- ci && cd ..
```

Rebuild in Debug when attaching the debugger (see [Debugging Code](#debugging-code)).

#### Build channel (maintainers)

Most contributors can use the default build channel (`none`) shown in Profile 2 above. **Repo admins and maintainers** who need to reproduce what CI does on the main repository — version stamping, copyright year, and product metadata in `bin/` — set `Build__Channel` before running `dotnet run -- ci`.

| Channel | When to use | Matches CI on |
|---------|-------------|---------------|
| `none` (default) | Local dev, fork PRs, unsigned builds | Fork PR validation; any build without stamping |
| `wip` | Testing a **develop**-style stamped build locally | Push to `develop` on `pyrevitlabs/pyRevit` |
| `release` | Testing a **master** / tag-style stamped build locally | Push to `master` or `v*` tag on `pyrevitlabs/pyRevit` |

Set the channel with the `Build__Channel` environment variable (maps to [`build/appsettings.json`](https://github.com/pyrevitlabs/pyRevit/blob/develop/build/appsettings.json) → `Build:Channel`). Run commands from `build/`.

**PowerShell:**

```powershell
cd build

# develop-style stamping (WIP version suffix, product metadata refresh)
$env:Build__Channel = 'wip'
dotnet run -c Release -- ci

# master / release-tag stamping
$env:Build__Channel = 'release'
$env:DOTNET_ENVIRONMENT = 'Production'
dotnet run -c Release -- ci

# back to unsigned (default)
Remove-Item Env:Build__Channel -ErrorAction SilentlyContinue
Remove-Item Env:DOTNET_ENVIRONMENT -ErrorAction SilentlyContinue
dotnet run -c Release -- ci
```

**cmd:**

```bat
cd build
set Build__Channel=wip
dotnet run -c Release -- ci
```

**bash:**

```bash
cd build
export Build__Channel=wip
dotnet run -c Release -- ci
```

!!! warning "Stamping modifies source files"

    `wip` and `release` update tracked files under `pyrevitlib/`, `release/`, and installer metadata — the same steps CI runs before building products. Review `git status` before committing; do not push accidental version bumps from a local stamped build.

On GitHub Actions, full stamping runs only when `Build__Channel` is `wip` or `release` **and** `GITHUB_REPOSITORY` is `pyrevitlabs/pyRevit`. Fork workflows always use `none` for stamping even if you set the variable in a custom workflow. Locally, `GITHUB_REPOSITORY` is usually unset, so setting `Build__Channel` is enough to mirror main-repo CI. See [CI/CD — Official repository vs forks](ci-cd.md#official-repository-vs-forks) and [`build/README.md`](https://github.com/pyrevitlabs/pyRevit/blob/develop/build/README.md).

### Set Upstream Remote

If you did not add upstream in Profile 2, add the original pyrevitlabs repository to keep your fork in sync:

```shell
git remote add upstream https://github.com/pyrevitlabs/pyrevit.git
```

You can choose any name for the remote, but "upstream" is a common convention.

### Retrieve the submodules

If you did not run `git submodule update --init --recursive` in Profile 2, or you switch branches that change dependencies:

```shell
git submodule update --init --recursive
```

!!! note

    Repeat `git submodule update` when you switch branches or when `develop` updates submodule pointers.

## Initialize the pipenv environment

This will create a python environment for the repository's Python tooling: the documentation build, linting (`ruff`), the compatibility checkers in `dev/checks`, and the pre-commit hooks.

```shell
pipenv install --dev
pipenv run install-hooks
```

The hooks run `ruff format` on staged Python files and `dotnet format` on staged C# files, and fail the commit when they change anything.

## IDE Setup

You have a couple of options for setting up your development environment:

1. **Visual Studio Code**: You can open the entire pyRevit directory in Visual Studio Code. This setup works well for Python development, but may lack some C#/.NET language support.

   - Recommended extensions: C#, Python, and GitLens.

2. **Visual Studio**: For full C#/.NET support, it's better to open a specific solution file (`.sln`) in Visual Studio. This gives you access to language checks, autocompletion, and suggestions.

   - Open the solution that corresponds to the area of the project you're working on.

But you can of course use your IDE of choice, such as Rider for .NET and pyCharm for python.

## Revit Setup

Follow [Profile 1](#profile-1-run-in-revit-ci-binaries) or [Profile 2](#profile-2-c-contributor-local-build) under [Clone workflows](#clone-workflows) — each includes `pyrevit attach`.

Quick checks:

```shell
pyrevit clones info dev
pyrevit attached
```

!!! note

    A released `pyrevit` CLI can predate commands added in `develop`. Use the CLI built from your clone:

    ```shell
    cd build
    dotnet run -c Release -- ci
    cd ..
    .\bin\pyrevit.exe attach dev default --installed
    ```

## Running several clones at the same time

`pyrevit attach` records one clone and engine per Revit year in `%APPDATA%\Autodesk\Revit\Addins\<year>\pyRevit.addin`, so parallel work (PR reviews, bisecting, a feature branch next to `develop`) fights over the attachment. `pyrevit launch` starts Revit on a clone and engine without touching that file:

```shell
pyrevit launch C:\work\pyrevit-review-1234 default 2026 --language=ENU
pyrevit launch dev 342 2026 --isolated
```

The command prints the process id, clone, engine and launch directory, stays in the foreground while Revit runs, and removes its temporary manifest and journal (`%TEMP%\pyrevit\launch\<id>`) when Revit exits, after copying the session journal Revit wrote there into Revit's `Journals` folder as `journal.launch-<id>.0001.txt`. Start it as a background process when you drive the session from a script or an agent. Leftovers of killed launchers are pruned by the next launch.

- The clone is a registered name or the path of a built clone (a git worktree works); the engine is `default`, a version such as `342`, or an engine id.
- `--language` takes a three-letter Revit language code such as `ENU`.
- A model path after the year, such as `pyrevit launch dev default 2026 C:\Models\Tower.rvt`, is opened when Revit starts; a path that doesn't exist, or that has characters outside ASCII, is refused before anything is prepared.
- `--isolated` gives the session its own pyRevit config folder, seeded with a copy of the config the clone would load anyway (the clone's own config, else yours); a config stored in the clone is ignored by that session. The extension assemblies that pyRevit generates are in that folder too, so sessions don't share them and every isolated start compiles them again. `%APPDATA%\pyRevit\Extensions`, where extensions are installed by default, is only searched when it is one of the extension search paths in the config. The runtime log stays in `%APPDATA%\pyRevit\<year>`. Instance records, run records and captures stay in `%APPDATA%\pyRevit\agent`, where `pyrevit agent` and `pyrevit mcp` look for sessions. [Routes servers](teams/routes.md) still register in `%APPDATA%\pyRevit`, so each session takes its own port.
- Sessions of the same Revit year are told apart by clone: `pyrevit agent context --revit=<clone name>`, or `revit: "<clone name>"` in the MCP tools. See [Selecting a Revit session](agents/cli.md#selecting-a-revit-session).
- A launched session reads add-in manifests from the folder of the journal it starts with, not from the standard `Addins` folders. A manifest in the working directory is ignored, so the launcher always starts Revit with a journal. The shared `Addins\<year>\pyRevit.addin` is neither read nor written, and the session reports the clone it loaded, not the one attached.
- Closing one session leaves the others, and the attachment, as they were.
- `pyrevit run --clone=<clone>` loads that clone instead of the attached one for that run, and the session reports the clone it loaded. It does not isolate the config. See [`pyrevit run`](cli/run.md).
- The config the session loads decides whether the agent host starts. With `--isolated` that is the seeded copy, unless the machine config takes precedence: it is read-only, the launch is elevated on an all-users install, or nothing was seeded. Without `[agent] enabled = true` the session stays unregistered for MCP. An `--isolated` launch checks this and prints an `Agent Host:` line in its summary that says so and names the machine config when that is the file to edit; other launches print no such line.
- A plain Revit start, and `pyrevit attach` or `detach`, keep working as before and ignore launched sessions.

## Trying CLI commands without touching your own setup

Commands such as `pyrevit clones add`, `configs` or `extensions` read and write your pyRevit user folder and read the all-users config. To test them against scratch folders, set these environment variables for the call, each pointing at its own empty folder:

```powershell
$env:PYREVIT_PATH_OVERRIDE = 'C:\scratch\appdata'
$env:PYREVIT_PROGRAMDATA_PATH_OVERRIDE = 'C:\scratch\programdata'
$env:PYREVIT_AGENT_DIR = 'C:\scratch\agent'
$env:PYREVIT_IGNORE_LOCAL_CONFIG = '1'
pyrevit clones
Remove-Item Env:PYREVIT_PATH_OVERRIDE, Env:PYREVIT_PROGRAMDATA_PATH_OVERRIDE, Env:PYREVIT_AGENT_DIR, Env:PYREVIT_IGNORE_LOCAL_CONFIG
```

The variables stay set in the shell until removed, as in the last line, so use a throwaway shell if some of them were already set.

| Variable | Replaces |
|---|---|
| `PYREVIT_PATH_OVERRIDE` | `%APPDATA%\pyRevit`: user config, installed extensions, caches and logs. The runtime log of a Revit session stays in `%APPDATA%\pyRevit\<year>`. |
| `PYREVIT_PROGRAMDATA_PATH_OVERRIDE` | `%PROGRAMDATA%\pyRevit`: the all-users config and the all-users install marker. It follows `PYREVIT_PATH_OVERRIDE` unless set, as its `ProgramData` subfolder. |
| `PYREVIT_AGENT_DIR` | The folder for agent instance records, run records and captures. It follows `PYREVIT_PATH_OVERRIDE` unless set. |
| `PYREVIT_ROUTES_DIR` | The folder under which [Routes servers](teams/routes.md) register, by Revit year. It follows `PYREVIT_PATH_OVERRIDE` unless set. |
| `PYREVIT_IGNORE_LOCAL_CONFIG` | Set to `1` to ignore a config stored inside the clone. |

`PYREVIT_PATH_OVERRIDE` therefore keeps a command away from your user and all-users configs: a fresh user folder starts empty instead of as a copy of your all-users config and the clones registered there. A config stored in the clone the command runs from still takes precedence over both folders, so set `PYREVIT_IGNORE_LOCAL_CONFIG=1` as well, as in the example above. Set `PYREVIT_PROGRAMDATA_PATH_OVERRIDE` to test against a prepared all-users config. `pyrevit launch --isolated` sets it to the launcher's all-users folder, because the launched Revit still loads the all-users config.

These variables do not cover places the OS decides: the Revit add-in manifests that `attach` and `detach` write under `%APPDATA%\Autodesk\Revit\Addins` (and, with `--allusers`, under `%PROGRAMDATA%\Autodesk\Revit\Addins` through Revit 2026 or `%PROGRAMFILES%\Autodesk\Revit\Addins` from Revit 2027), and the `PATH` entries of `pyrevit env path`. Run those only against a Revit year you have no real attachment for, or not at all.

## Debugging Code

Visual Studio's "Run" button does not debug pyRevit, because no project starts Revit. Build with the pipeline and attach the debugger to Revit instead:

1. **Build the Project**: Open a command prompt or PowerShell, navigate to your git directory, and build in Debug mode:

   ```shell
   cd build
   dotnet run -c Debug -- ci
   cd ..
   ```

2. **Open the Solution in Visual Studio**: Once the DLLs are built, open the `pyRevitLabs.PyRevit.Runtime` solution in Visual Studio.

3. **Attach the Debugger**: Attach the Visual Studio debugger to the `revit.exe` process to start debugging:
   - Go to `Debug` > `Attach to Process...` and select `revit.exe` from the list.

## Building the documentation

The website is built with mkdocs. The reference API pages are generated from the docstrings under `pyrevitlib/pyrevit` by `docs/gen_ref_pages.py`, which also copies the `*.md` files of the repository root into the site.

```shell
pipenv run docs
pipenv run ruff check pyrevitlib/pyrevit
```

`pipenv run docs` is `mkdocs build`. Run `pipenv run mkdocs build --strict` before opening a pull request: the `pyRevit Docs Check` workflow runs it on pull requests into `develop` that touch the docs or `pyrevitlib/pyrevit/` and fails on any warning, such as a broken link or a docstring griffe cannot parse. `pipenv run check-docstrings` runs the same `ruff check` and only reports findings. `pipenv run fix-docstrings` adds `--fix` and can rewrite files under `pyrevitlib/pyrevit`, so run it deliberately and review the diff.

The `pyRevitDocsCI` workflow (`docs.yml`) publishes each minor release to its own folder of the site: release tags publish `/X.Y/`, pushes to the `docs` branch republish the release it documents, and pushes to `develop` publish `/dev/`. Branch pushes publish only when they change a file in the `paths` filter of `docs.yml`. Pull requests that change `docs/` get a preview at `/pr-preview/pr-<number>/`. See [Versioned docs](ci-cd.md#versioned-docs) and [Docs previews](ci-cd.md#docs-previews). Do not push to the `docs` branch directly, and do not run `mkdocs gh-deploy`: it replaces the whole `gh-pages` branch, deleting every version and preview.

## Conclusion

You're now ready to start contributing to pyRevit! Whether you're fixing bugs, adding new features, or improving documentation, your contributions are valuable. If you have any questions, feel free to reach out to the community through GitHub or other communication channels.

Happy coding!
