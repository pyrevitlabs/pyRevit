# Release qualification

Release qualification is the set of checks a build passes before its `v*` tag is pushed. It puts in one place what CI already proves, what has to be run in Revit, and what was not covered. [`testing.md`](testing.md) describes the test surfaces these checks use, and [`ci-cd.md`](ci-cd.md) describes the release ritual that follows a passed qualification.

Each release gets one qualification issue made from [`.github/RELEASE_QUALIFICATION_TEMPLATE.md`](https://github.com/pyrevitlabs/pyRevit/blob/develop/.github/RELEASE_QUALIFICATION_TEMPLATE.md). The template is the checklist. This page says how to run each part and when it counts as passed.

## Parts of a qualification

| Part | Content | Changes between releases |
|---|---|---|
| Automated gates | CI results for the candidate commit | No |
| Core checks | Install, Revit years, engines, hosted tests, agent runtime, languages, performance, stability, documentation | Only through a pull request against the template |
| Release-specific checks | The new features, fixes and risky changes of this release | Written when the issue is opened |
| Not covered | Every check that could not be run, with the reason | Filled in during the run |
| Sign-off | Open findings and the release decision | Filled in at the end |

The core checks are the same for every release so that results can be compared between releases. What is particular to one release goes into the release-specific part and never into the core list.

How much is run depends on the kind of release:

| Release | Run |
|---|---|
| Major or minor | Everything |
| Patch | Automated gates, install and upgrade, load and **Run All Tests** on one Revit year per runtime group, a release-specific check for every fix it contains, and [Documentation and links](#documentation-and-links): the `docs` branch check in full, the other checks for the areas its fixes change |

A runtime group is the set of Revit years that share a pyRevit runtime project: 2021-2024, 2025-2026, and 2027 and later (see [Revit versions and .NET](adding-revit-version.md#revit-versions-and-net)). Where a check asks for one Revit year per runtime group, a pass on one year of a group stands for the group.

## Candidate commit

A qualification is valid for one commit. Record its full SHA and build version in the issue before running anything.

- The automated gates are read from the CI runs of that commit.
- The install checks use the signed WIP installers that the `wip` job of that commit's `pyRevit CI` run uploaded (`pyrevit-wip-installers-<install-version>`). A hotfix branch has no WIP job, so its install checks cannot run before the tag. List them under *Not covered* at sign-off and run them on the draft release, before it is published.
- The in-Revit checks use a build of that commit: a git worktree at the commit, built with `dotnet run -c Release -- ci` in `build/`, with every session started by `pyrevit launch <worktree> <engine> <year> --isolated` (see [Running several clones at the same time](dev-guide.md#running-several-clones-at-the-same-time)).

When commits land after the run started, the newest commit becomes the candidate. Change the SHA in the issue, and add a comment that names the old and the new SHA and the checks that were re-run. Re-run the automated gates and the checks whose area the new commits touch, and add a release-specific check for every fix or feature the new commits bring; a check in an untouched area keeps its result from the earlier candidate. Re-run everything when the loader, the engines, the installer or the build pipeline changed.

The release pipeline builds and signs again on the tag, so the published installers are not the WIP installers that were qualified. The [draft release checks](#draft-release-and-after-publishing) cover that gap.

## Opening the issue

```shell
gh issue create --repo pyrevitlabs/pyRevit --title "Release qualification for <version>" --milestone <version> --body-file .github/RELEASE_QUALIFICATION_TEMPLATE.md
```

The template is not an issue template in `.github/ISSUE_TEMPLATE/`, so it does not appear in the issue chooser that users see.

Then fill in the candidate commit and write the release-specific part from the milestone's closed issues and `git log v<previous>..<candidate>`:

| Change in this release | Check to add |
|---|---|
| New feature | Its main workflow and one failure path, on IronPython 2.7.12 and 3.4.2 when it is Python, and on one Revit year per runtime group |
| Fix for a reported bug | The reporter's reproduction on the candidate build |
| Change to the loader, an engine, the installer, the config or `pyrevit attach` / `clone` | A targeted regression check of that area, plus the upgrade check |
| New Revit year or .NET runtime | All core checks on that year |
| Updated dependency or submodule | One tool that uses it |
| Removed or deprecated API, changed default | An entry in the release notes |

## Core checks

### Automated gates

| Check | Passed when |
|---|---|
| `pyRevit CI` run of the candidate commit | Green, including its `wip` job when the candidate is on `develop`. A hotfix branch has no `wip` job, and the gate is the rest of the run. Covers the build, the C# suites, the build pipeline tests, the standalone Python tests and the Revit API compatibility lint |
| `pyRevit Revit integration tests` run of the candidate commit | Green for 2022-2027: the add-in loads and no Unsigned Add-In dialog appears. Start the run with `workflow_dispatch` on the branch whose head is that commit (`develop`, `master`, `release/**` or `hotfix/*`; create a temporary branch at the commit when the head has moved on), and check that the run's SHA is the candidate's |
| `mkdocs build --strict` | No warning. A hotfix of a release that already built with warnings adds none. No workflow runs it on the candidate commit (`pyRevit Docs Check` runs on pull requests, and `pyRevitDocsCI` builds without `--strict`), so run it by hand |
| Published vulnerabilities in shipped dependencies (Dependabot alerts, advisories of the vendored and native libraries) | None with a fixed version available |

### Install and upgrade

Run these on a machine or virtual machine that has no development clone attached. They are the only checks that see what a user sees. Take a virtual machine snapshot (or another restore point) after each full install whose Revit load you verified. Start these checks from the snapshot of the same scope: the CLI installer next to a full install, Revit starting after the CLI `.exe` next to a full install or after the CLI `.msi`, and uninstall. The other checks, including the `.exe` run alone, start from a clean machine, or from the state their row describes.

| Check | Passed when |
|---|---|
| Fresh install with the pyRevit installer, per user and for all users | Revit starts without the Unsigned Add-In dialog, the pyRevit tab loads, and **About** and `pyrevit env` show the candidate version |
| Upgrade over the previous release, with a changed config and one third-party extension installed | The config values and the extension are kept and load, and a bundle that the candidate removed or renamed is gone from the install folder |
| Installer, for pyRevit and for the CLI, run with `/DIR=` into an existing folder that is not a pyRevit install and holds `bin\keep-me.txt` | The file is still there after the install |
| Per-user installer over an all-users install, and the reverse, for pyRevit and for the CLI | The installer stops with a message that names the existing install folder |
| CLI installer, alone and next to a full install | `where pyrevit` lists the new CLI first and `pyrevit --version` shows the candidate version |
| Start Revit after the CLI `.exe` installer ran next to a full install, and after it ran alone | Next to a full install, Revit starts and loads pyRevit. Alone, the installer adds no add-in manifest, so Revit starts without pyRevit and nothing is expected to load |
| Start Revit after the CLI `.msi` ran next to a verified full install | The `.msi` runs `detach --all` without checking for a full install, so Revit starts without pyRevit and nothing is expected to load. This does not fail qualification; the outcome is recorded |
| Uninstall, from an install whose add-in manifests are still present (not one the CLI `.msi` already detached) | The `pyRevit.addin` manifests are gone and Revit starts without pyRevit |

A silent pyRevit installer run on a machine that had the development extensions must pass `/TYPE=custom /COMPONENTS="core,ext,dev"` (add `learn` for the tutorials extension), so that the installed components do not depend on a stored selection. `dev` and `learn` belong to the `custom` setup type only, so a silent pyRevit installer run that selects them neither way does not reliably keep them.

### Revit years

pyRevit loads on every supported Revit year (see [Supported Revit versions](https://github.com/pyrevitlabs/pyRevit/blob/develop/AGENTS.md#supported-revit-versions)). The integration workflow proves the load for 2022-2027. Revit 2021 is outside it and always needs a manual start.

On each year that is installed: start a session, check that the startup log has no error, run **Reload**, and run one IronPython, one CPython and one C# button, for example from DevTools **Bundle Tests**. Passed when all of them complete. List the years that are not installed under *Not covered*.

### Engines

The IronPython version is fixed per session, so the engine checks need two sessions per Revit year: `pyrevit launch <clone> default <year> --isolated` for 2.7.12 and `pyrevit launch <clone> 342 <year> --isolated` for 3.4.2. Run them on one year per runtime group.

| Check | Passed when |
|---|---|
| DevTools **Engine Tests** pulldown, every button that needs no input | No failure. Expected reports that are not failures: `Test IronPython Compile` skips on .NET, `Test CPython Events` reports the pythonnet unsubscribe limitation, `Test CPython Command` lists optional packages that are not installed |
| **Py3 Compat Tests** and **Py3 Compat Tests (CPython)** | No failure |
| Buttons that need a person: `Test IronPython Threading`, `Test Persistent Engine`, `Rocket Mode Scope Test`, the debugger buttons, and `Test CPython Namespace` (waits for a pick) | Run by a person, or listed under *Not covered* |

### Hosted unit tests

| Check | Passed when |
|---|---|
| **Debug > Unit Tests > Run All Tests** on 2.7.12 and 3.4.2, one year per runtime group, with a sample model open | No failure and no error. Record the passed count per session |
| **Revit API Catalog Tests** (not part of Run All Tests) | No failure |
| **Dynamo Module Tests** on each installed year, in a model that is never saved | Cold and repeat run pass. Record the Dynamo version |

### Agent runtime and CLI

| Check | Passed when |
|---|---|
| The four **Agent Tests** buttons on 2.7.12 and 3.4.2 | No failure, and afterwards the agent policy is what it was before and no scratch project is open |
| `pyrevit agent status`, `context`, `run` and `runs` from the candidate's CLI | Each answers for a running session |
| `pyrevit mcp` | Answers `initialize` and `tools/list` |
| Two or more sessions side by side, different years or engines | Each answers `get_context` with its own clone, engine and config root |
| A long run in one session and a second request to the same session | The second request fails with `revit_busy`, and the other sessions answer at once |

### Languages and encodings

A pass in an English session on an ASCII path says nothing about these four cases. Each has produced a bug of its own. The [test matrix](testing.md#test-matrix-and-pitfalls) lists these and the other axes (engines, units, Revit years, document state, environment and failure paths) that an author or reviewer goes through for a single change.

| Case | How | Passed when |
|---|---|---|
| Revit UI language | `pyrevit launch ... --language=<code>` with one Latin language other than English and one non-Latin language | pyRevit loads, the ribbon is complete, and **Run All Tests** has no language-dependent failure |
| Windows regional format with a decimal comma | A Windows user whose regional format is, for example, German | Numbers in output windows, messages and written files have the expected format |
| Characters outside ASCII in paths and names | Cyrillic, umlauts or accented Latin, and CJK in the Windows user name, the clone or extension path, an extension and bundle name, and the model path | pyRevit loads, the buttons run and read and write their files, and names are displayed correctly |
| pyRevit language (`user_locale`) | A locale other than English that the bundles are translated to | Titles and tooltips are translated and every button still runs |

The Windows user name case needs a second Windows account or a virtual machine. `pyrevit launch` refuses a model path with characters outside ASCII, so open that model from the running session.

### Performance

Measure on one machine, one session at a time, with the same Revit year, engine, set of loaded extensions and config for the candidate and for the previous release. Record the numbers of both versions in the issue with the [results template](#results-template). A like-for-like measurement that is more than 10 % slower than the previous release needs an explanation there before the release is signed off.

#### Making the comparison fair

- **Load the same extensions.** DevTools has `default_enabled` set to false in its `extension.json`, and the installer runs `pyrevit configs seedshippeddefaults`, which writes `[pyRevitDevTools.extension] disabled = true`. A shipped session does not load it, and a development clone often does. A session that also loads DevTools is not comparable with one that does not, because the startup script and ribbon of DevTools can outweigh the difference between two releases. Set DevTools the same way for both versions in the config that each launch loads. A `pyrevit launch --isolated` session is seeded with a copy of the config file in the clone's root when the clone has one, and otherwise with a copy of the active config (see [Running several clones at the same time](dev-guide.md#running-several-clones-at-the-same-time) and [Which file pyRevit uses](teams/configuration-file.md#which-file-pyrevit-uses)). `pyrevit extensions enable` and `disable` edit the config of the CLI's own install scope and find only an extension that is installed or shipped by a clone, named as in `pyrevit extensions disable <clone_name> pyRevitDevTools`, so they do not reliably reach the file a worktree launch seeds from. Edit that file before each launch instead, and when you create a config file in a clone root, start from a copy of the active config so that no existing setting is lost. Set `disabled = true` or `disabled = false` in the `[pyRevitDevTools.extension]` section, and check that both logs list the same extensions in their `- BuildUI` lines. DevTools adds startup cost that differs between builds, for example its CPython dockable pane and the shared engines its bundles start. A fair comparison keeps DevTools disabled on both sides, which is the shipped default. When DevTools has to stay on, compare the per-extension lines and report the DevTools rows separately from the rest, because its own `StartupScript` and `BuildUI` lines differ between versions. The same holds for every extension in `userextensions`: disable it with `[<name>.extension] disabled = true`, with the `.extension` suffix in the section name.
- **Use the same config.** Both sessions need `[core] filelogging = true` and `[core] autoupdate = false`, so that no update reload replaces the startup load (a startup load replaced by a nested reload logs the total of the nested load, which is not a startup measurement), and the same values for `[agent] enabled` (the agent host adds `ConfigureAgentHost`), `rocketmode` and `loadbeta`.
- **Use the same start state.** No model is open, no other Revit runs, and nothing else loads the machine. A large difference in `Revit running before pyRevit startup` between two runs says Revit itself started more slowly, not pyRevit.
- **Compare cold with cold, or cached with cached.** A cold start has to compile the extension assemblies, and a cached start finds them. The difference shows in the `<ext> - Build` times. The assemblies are `%APPDATA%\pyRevit\<year>\pyRevit_<year>_<hash>_<extension>.dll`. The hash covers the loader version, the generator schema, the runtime assembly version, the build strategy, rocket mode, the declared Python engine, the library search paths, the extension content, the Revit year and the extension directory, so an extension in an install's own `extensions` folder never shares a file with another install or path. Two installs share a file only for an extension in the same external directory, such as one in `userextensions`, when the loader and runtime versions and the extension content also match. After each load, a background task (`CleanupStaleAssemblyFiles`) deletes the `pyRevit_<year>_*.dll` files, and their `.log` siblings, in that year folder that the session did not load. It does so only when the Revit process is the only one of its name on the machine. With one Revit running, starting the other install between two runs therefore removes the first install's files, except those the second install loaded from a shared file, and leaves the next run cold for the rest, once the task has finished. With a second Revit running, the files stay. For cold measurements, clear the cache before every run (see below), whatever order the installs run in. For cached runs, start the same install twice in a row and measure the second start. This follows from the loader source and has not been confirmed in a live session.
- **Repeat.** Run each side at least four times, alternating the sides. For cached runs, run each side twice in a row, in the order A, A, B, B, A, A, B, B, and discard the first run of each pair: it is cold, because starting the other install removes this one's cache (see the next bullet). Alternating single runs would make every run cold. For cold runs, clear the cache before every run and verify that the clear of the target year succeeded before recording the run. The tool below takes the median of the logs it is given.

`pyrevit caches clear <year>` and `pyrevit caches clear --all` force a cold start. Close Revit before running them (see [Caches](cli/caches.md)). They delete the whole `%APPDATA%\pyRevit\<year>` folder, which holds the runtime logs as well as the assembly cache, and `--all` does so for every folder under the pyRevit appdata folder whose name is four digits. Copy the logs you need first.

#### Reading the runtime log

With `[core] filelogging = true`, each Revit process writes `%APPDATA%\pyRevit\<year>\pyRevit_<year>_<pid>_runtime.log`. Reloads append to the same file. The `[PERF]` lines are DEBUG entries that reach the file whatever the `debug` setting is. A session ends at its `Session loaded in <N>ms` line, so its lines are the ones after the previous `Session loaded` line. A reload also logs `Loading session using C# LoadSession method...` before its load, and the first load of a process does not. When an auto-update reload runs inside the Postload of a load, the nested load finishes and logs its own `Session loaded` line first, and only then does the replaced load log `Postload triggered a nested reload; skipping this load's timing summary.` and no `Session loaded` line of its own.

| Phase | Line, after the timestamp, level and logger |
|---|---|
| Session total, without the time Revit ran before pyRevit started and without `ConfigureAgentHost` | `Session loaded in <N>ms` |
| Preload | `[PERF] Preload: <N>ms (<engine> <N>ms, execute <N>ms)` |
| Parsing all extensions | `[PERF] ParseAllExtensions: <N>ms (<n> ui, <n> lib)`, then `[PERF]   parse '<ext>': <N>ms` |
| Compiling and loading the extension assemblies | `[PERF] BuildAndLoadAllAssemblies: <N>ms` and `[PERF] <ext> - Build: <N>ms, Load: <N>ms` |
| Startup script, for extensions that have one | `[PERF] <ext> - StartupScript: <N>ms (...)` |
| Ribbon of one extension | `[PERF] <ext> - BuildUI: <N>ms (...)`, then `[PERF]   <ext>/SmartButton '<name>': <N>ms` |
| Time Revit ran before pyRevit started | `[PERF] Revit running before pyRevit startup: <N>ms (not in total)` |
| Agent host start, with the wait for its confirmation prompts | `[PERF] ConfigureAgentHost: <N>ms (not in total)` |
| Agent engine warm-up | `[PERF] agent engine warm-up: exit code <n> in <N> ms` |

Child lines of a step are written when they take at least 10 ms; cheaper ones are summed in a `[PERF]   <n> under 10ms: <N>ms` line. The leading steps that run before runtime logging is configured, `LoadAssembliesInFolder` among them, are written at the end of the session, just before `Unaccounted`.

A build that logs `ConfigureAgentHost` without `(not in total)` counts that step in its `Session loaded` total. Subtract it there before comparing with a build that leaves it out.

The warm-up line is not written by loading Revit or by enabling the agent host. The host queues the warm-up after the first agent request of a session load that is not a `run`, such as `pyrevit agent status` or `get_context`, and only when the agent is enabled, IronPython is the configured agent engine and that engine is not cached yet. Send the same request to both versions, wait for a warm-up line with `exit code 0`, and only then copy the log. The tool reports a warm-up with another exit code as its own `Agent warm-up failed (exit code <n>)` phase, not as a timing.

`dev/scripts/compare_perf_logs.py` reads the last session of each log, reduces several logs of one side to the median per phase, and prints the phases that differ most, with the percent delta. It needs only Python 3:

```shell
python dev/scripts/compare_perf_logs.py --a previous-1.log previous-2.log --b candidate-1.log candidate-2.log --min-ms 50
```

`--json` prints the rows for scripts. The `n A/B` column, and `a_samples` and `b_samples` in the JSON, give the number of logs each median uses; a count below the number of logs means the phase is missing from some of them. A phase that only one side has shows `-` for the other side. The phase names it prints, such as `BuildUI/pyRevitCore`, `StartupScript/pyRevitTools`, `Build+Load/pyRevitCore` and `SmartButton/pyRevitCore/Update`, are the ones to use in the results template.

#### Limits of `pyrevit launch --isolated`

[`pyrevit launch --isolated`](dev-guide.md#running-several-clones-at-the-same-time) is the way to start a candidate, with these limits for repeated measurements:

- It stays in the foreground until Revit exits, so start it as a background process, and close Revit through its window.
- It removes the launch directory when Revit exits. That directory holds the session's config folder, so settings changed in the session are lost.
- It sets `PYREVIT_PATH_OVERRIDE` for the session. The loader builds the assembly cache path and the runtime log path from the Windows `ApplicationData` folder and not from that variable, while `pyrevit caches clear` follows the variable when it is set. By the source, the assembly cache and the runtime log of an isolated session are therefore in `%APPDATA%\pyRevit\<year>`, and `pyrevit caches clear` run with the variable set clears the override folder instead. This has not been confirmed in a live isolated session. To be safe, take the log from `%APPDATA%\pyRevit\<year>` by the process id that `pyrevit launch` prints, and run `pyrevit caches clear` in a shell where `PYREVIT_PATH_OVERRIDE` is not set.
- On the first load of a Revit process, a background task (`CleanupAppDataFolder`) deletes the files named `pyRevit_<year>_<pid>_*` in `%APPDATA%\pyRevit\<year>` whose process id is not a running process of that Revit executable name. The runtime log has that name form. The task has no condition on other Revit processes and keeps the files of running ones. This has not been confirmed in a live session. Copy the log after `Session loaded` appears and before the next Revit starts.
- The launched session starts from the seeded config, so both versions need the same extension settings there. `--filelogging` turns the runtime log on in the session's own config. For a build whose CLI lacks the option, or a session that loads the machine config, set `[core] filelogging = true` in the config the launch uses and leave the option out: the launch refuses it for a session that loads the machine config.

#### Results template

Paste this table into the qualification issue, one row per phase of the tool's output that is at least 50 ms in either version, and add a row for every extension whose `BuildUI` or `StartupScript` line differs by more than 10 %. The delta is candidate against previous release in percent.

```markdown
Machine, Revit year and build, engine, DevTools loaded (yes/no), start state (cold/cached), runs per side:

| Phase | Previous release (ms) | Candidate (ms) | Delta | Explanation |
|---|---|---|---|---|
| Session loaded | | | | |
| Preload | | | | |
| ParseAllExtensions | | | | |
| BuildUI/pyRevitCore | | | | |
| BuildUI/pyRevitTools | | | | |
| StartupScript/pyRevitTools | | | | |
| Reload: Session loaded | | | | |
| Agent warm-up | | | | |
```

The explanation names the cause of every delta over 10 % and of the `Session loaded` row, for example the extension and the line that changed, or the measurement difference. The `Session loaded` row never stays empty.

The tool reads only the last session of a log, so a reload replaces what a log shows. Copy each log before triggering the reload, run the tool on those copies for the load rows, and run it again on the final logs for the `Reload: Session loaded` row. The tool warns on stderr when a reload started after the last `Session loaded` line and did not finish, because the phases it then reports belong to the previous load. Use the final logs for the reload row only when it prints no such warning.

### Stability

| Check | Passed when |
|---|---|
| **Reload** five times in one session | Every reload completes and the log has no new error |
| A session without an open document | pyRevit loads and **Settings**, **Extensions** and **Reload** work |
| Closing Revit after a test session | The process exits |

### Core tools

In the installed session from [Install and upgrade](#install-and-upgrade): **Settings** opens and saves, **Extensions** lists the available extensions and installs and removes one, **Update** reports the state, **About** shows the version, one tool with an output window shows working element links, and both the light and the dark theme render. One public third-party extension loads without errors, as a check of the API that extension authors rely on.

### Documentation and links

These checks compare the pages with the [documentation rules](contribute/documentation.md#documentation-rules). Run them once per release, on the final candidate after the blocker fixes, so that they see the final behaviour. A later commit re-runs them only for the pages whose area it touches (see [Candidate commit](#candidate-commit)). They have to pass before the tag is pushed: the tag publishes the docs of the release at once, also as `/latest/` for the highest release, while the GitHub release is still a draft (see [Versioned docs](ci-cd.md#versioned-docs)). A documentation pull request between releases needs only the rules and the strict build.

| Check | Passed when |
|---|---|
| Link check over the tracked text files: internal links with anchors, and external URLs | No dead first-party link, and no page links another page of the site by its `docs.pyrevitlabs.io` URL (`README.md` excepted). List URLs that block automated requests as unverified. The repository has no link checker of its own; any one will do |
| Rules scan: the history word [search](#documentation-searches) | Every match is read, and none states history, a plan or a proposal outside the admonition of a removed feature |
| Version scan: the Revit year and engine [searches](#documentation-searches), and the supported versions stated in `README.md`, `AGENTS.md` and `docs/` | The stated versions match the build, and unsupported Revit years and engines appear only where the documented [file format exception](contribute/documentation.md#documentation-rules) allows them |
| CLI | The pages under `docs/cli/` and the `pyrevit --help` pages agree with `UsagePatterns.txt`, and every sample command in `docs/cli/` runs on the candidate. Run them against [scratch folders](dev-guide.md#trying-cli-commands-without-touching-your-own-setup), and run what those do not cover on the [install](#install-and-upgrade) test machine. The autocomplete source needs no check here: `pyRevit CI` fails when it differs from what is generated from `UsagePatterns.txt` |
| Tools of the areas this release changed | The label, tooltip, window and screenshot of each tool match its page and the candidate. List the tools checked; one Revit year is enough |
| Screenshots | Every screenshot of a window this release changed is retaken, and the notes about older screenshots are still true |
| Release-specific checks | Each one names the page that describes its feature or fix, or says why none is needed, and that page matches what the check showed |
| Fixes on the `docs` branch: the [comparisons](#docs-branch-comparisons) | The tag loses none of them: each change the first diff shows is in the candidate or applies only to an earlier release. For a patch, the second diff also shows only changes the patch intends |

The `docs` branch check matters most for a patch. Its tag publishes `/X.Y/` from the tagged commit and replaces the fixes that were published from `docs`. From then on, a push to `docs` publishes nothing and fails its run, until the version on `docs` reaches the patch.

#### Documentation searches

Run the searches in a checkout of the candidate; they work in PowerShell and in a POSIX shell. They list, in this order, the history words, unsupported Revit years, also within a name (a year that is part of a date does not count), and the engine versions. A match is a line to read, not a finding.

```shell
git grep -n -I -i -w -E "no longer|used to|now|new|currently" -- "docs/*.md" README.md CONTRIBUTING.md CREDITS.md SECURITY.md CODE_OF_CONDUCT.md
git grep -n -I -E "(^|[^0-9/-]|(^|[^0-9])[-/]|20[0-9]{2}[-/])20(1[0-9]|20)($|[^0-9/-]|[-/]($|[^0-9])|[-/]20[0-9]{2})" -- "docs/*.md" README.md CONTRIBUTING.md CREDITS.md SECURITY.md CODE_OF_CONDUCT.md ":(exclude)docs/revit-files"
git grep -n -I -E "(IronPython|CPython) ?[0-9]+\.[0-9]+" -- "docs/*.md" README.md CONTRIBUTING.md CREDITS.md SECURITY.md CODE_OF_CONDUCT.md
```

#### `docs` branch comparisons

They compare content, and cover everything the site is built from, including the sources of the generated reference pages. The first diff shows what `docs` changed since the previous release. The second, which a patch also needs, shows what the tag changes against `docs`:

```shell
git fetch origin docs
git diff v<previous> origin/docs -- docs mkdocs.yml ":(glob)*.md" pyrevitlib pyRevitfile dev/pyRevitLabs/pyRevitCLI/Resources/UsagePatterns.txt dev/pyRevitLabs.PyRevit.Runtime/ScriptExecutor.cs
git diff origin/docs <candidate> -- docs mkdocs.yml ":(glob)*.md" pyrevitlib pyRevitfile dev/pyRevitLabs/pyRevitCLI/Resources/UsagePatterns.txt dev/pyRevitLabs.PyRevit.Runtime/ScriptExecutor.cs
```

`git log v<previous>..origin/docs`, with the same paths, lists the commits behind the first diff.

### Release content

| Check | Passed when |
|---|---|
| Milestone | No open issue other than the qualification issue itself, which stays open until the release is published. Every other open issue is moved to a later milestone |
| `pyrevitlib/pyrevit/version` and `release/version` | They carry the version to publish |
| Release notes | Breaking changes, deprecations and the known issues of this qualification are listed |

## Setting up the test sessions

- **Check `agent.reckless` first.** `--isolated` seeds the session's config from yours, including `[agent] reckless`. With it on, runs have no timeout and **Run Agent Tests** refuses to start. Turn it off with `pyrevit configs agent reckless disable` before launching, and confirm with `get_context` that the session reports `agent.reckless` as `false`.
- **Open a model before running hosted buttons.** A sample model that ships with Revit gives the tests the elements they expect. Never save it.
- **An unsigned build raises the Unsigned Add-In dialog.** Answer **Load Once**. **Always Load** stores the decision and hides the dialog from later checks.
- **`pyrevit run` uses the attached clone**, not a launched one, unless you pass `--clone`. For `dev/tests/revit/run_dynamo.py`, run `pyrevit run <script> --revit=<year> --clone=<candidate> --purge`, which loads that clone's loader instead of the attached one (see [`pyrevit run`](cli/run.md)), or use the DevTools buttons in a launched session.
- **Copy the runtime log before the next Revit starts** when you need its `[PERF]` lines (see [Limits of `pyrevit launch --isolated`](#limits-of-pyrevit-launch-isolated)).
- **When Revit hangs**, the last line of `%TEMP%\pyrevit-agent-tests.log` names the running agent test. Take a stack dump before ending the process; a hang without one can rarely be fixed.

The in-Revit checks can be driven by a coding agent through the MCP server, as described in [Testing agent skills and library changes through MCP](testing.md#testing-agent-skills-and-library-changes-through-mcp). The install checks, the buttons that need a person and the visual checks stay manual.

## Recording results

Tick a box only when the check passed on the candidate commit, or on an earlier candidate whose later commits do not touch the check's area (see [Candidate commit](#candidate-commit)). For everything else add a comment with the evidence: the commit, Revit year and build, engine, model, the button or command, and the result. A check that was not run goes under *Not covered* with the reason and stays unticked.

Every finding becomes an issue, linked from the qualification issue.

## Exit criteria

The release can be tagged when:

- every automated gate is green on the candidate commit,
- every core and release-specific check is ticked or listed under *Not covered* with a reason the signing maintainer accepts, and
- no blocker is open.

A blocker is any of:

- pyRevit does not install or load on a supported Revit year,
- Revit crashes, hangs or loses model data in a workflow of a shipped tool,
- a shipped tool that worked in the previous release fails without a workaround,
- the Unsigned Add-In dialog appears for a signed build, or
- a shipped dependency has a published vulnerability with a fixed version available.

Every other finding is either fixed, or listed as a known issue in the release notes and assigned to a milestone.

## Draft release and after publishing

Pushing the tag builds the artifacts that users download. Check them before publishing the draft release. Publishing the release is what triggers the Chocolatey push, the Winget submission and the comments on the linked issues, so a failed check is the last chance to hold them back.

| Check | Passed when |
|---|---|
| Installers of the draft release | `Get-AuthenticodeSignature` reports `Valid`, and a fresh install loads in Revit without the Unsigned Add-In dialog and shows the tagged version |
| Release notes of the draft | Reviewed, with the known issues of the qualification |

After publishing:

| Check | Passed when |
|---|---|
| `pyrevit clone <name> --branch=v<version>` | The clone gets its binaries |
| `Update Winget manifests` and `Push Chocolatey packages` workflows | Both ran, and the `pyrevit` and `pyrevit-cli` versions are listed on Chocolatey (pending moderation counts) |
| `Notify issues of a release` workflow | It ran without an error, and an issue that a merged pull request of this release closes has the comment |
| Documentation site, published by the tag push | The version selector lists the `X.Y` of the release, and its pages, and `/latest/` for the highest release, show the released state. A green `pyRevitDocsCI` run does not prove it: the run also ends green when it skips the deploy |
| `docs` branch, for the highest release | Brought up to the tag through a pull request into `docs`, so that later documentation fixes are published for this release. `docs` builds from its own sources into the folder its `pyrevitlib/pyrevit/version` names. Apart from documentation changes made after the tag, `git diff v<version> origin/docs -- docs mkdocs.yml ":(glob)*.md" pyrevitlib pyRevitfile dev/pyRevitLabs/pyRevitCLI/Resources/UsagePatterns.txt dev/pyRevitLabs.PyRevit.Runtime/ScriptExecutor.cs` is empty |
| `develop` | Carries the next version (see [Post-release](ci-cd.md#post-release)) |

Then close the milestone and the qualification issue.

## Keeping the checklist current

- A finding of a qualification, or a regression users report after a release, adds an automated test where one is possible (see [Test levels and regression coverage](testing.md#test-levels-and-regression-coverage)) and otherwise a line in the core checks.
- A core check that CI starts to run moves to the automated gates.
- The core checks change only through a pull request against the template and this page, in the same change.
