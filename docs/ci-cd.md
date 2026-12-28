# CI/CD and release flow

This guide explains how GitHub Actions and the C# ModularPipelines project in [`build/`](https://github.com/pyrevitlabs/pyRevit/tree/develop/build) work together: integrating work on **`develop`** (WIP builds), shipping from **`master`** via signed Git tags (releases), how versions are bumped, and the manual maintainer ritual that drives a release.

CI/CD and local product builds are driven by `dotnet run` in [`build/`](https://github.com/pyrevitlabs/pyRevit/blob/develop/build/README.md).

## Branches and roles

| Branch | Role |
|--------|------|
| **`develop`** | Day-to-day integration. Pushes produce signed **WIP** installers and tester notifications. |
| **`master`** | Release line. Holds the version-stamped commit that gets tagged `v*` to drive a release. |

Feature work branches from **`develop`**. Changes reach **`develop`** and **`master`** through pull requests; releases are cut by pushing a `v<version>` tag from a clean clone of `master`.

## Workflow architecture

pyRevit's build and release pipeline is split across workflows in [`.github/workflows/`](https://github.com/pyrevitlabs/pyRevit/tree/develop/.github/workflows), each invoking the ModularPipelines console project via `dotnet run`. The documentation and issue-housekeeping workflows are listed last:

| Workflow | File | What it does |
|----------|------|--------------|
| **`pyRevit CI`** | [`ci.yml`](https://github.com/pyrevitlabs/pyRevit/blob/develop/.github/workflows/ci.yml) | Runs the API-free Python tests, runs `dotnet run -- ci` to build unsigned DLLs, runs the API-free C# tests through `dev/tests/run_tests.py`, uploads `unsigned-bin-<sha>` (Actions artifact for WIP/release), and publishes the same zip to the public **`ci-binaries`** GitHub Release (for `pyrevit clone`). Runs on every push to `develop` / `master` / `release/**` / `v*` tag (with a path filter), on PRs targeting any branch, and on manual dispatch. Tag pushes also refresh `unsigned-bin-master-latest.zip`. |
| **`pyRevit WIP`** | [`wip.yml`](https://github.com/pyrevitlabs/pyRevit/blob/develop/.github/workflows/wip.yml) | **Reusable workflow** (`workflow_call`) — it has no trigger of its own. The **`wip` job** of `ci.yml` calls it on `develop` pushes to the main repo. It downloads the CI artifacts, runs `dotnet run -- pack sign` under the **`production`** environment, and uploads signed WIP installers. Because it runs as a job, WIP activity appears **inside the `pyRevit CI` run**, not as a separate workflow run. |
| **`pyRevit Release`** | [`release.yml`](https://github.com/pyrevitlabs/pyRevit/blob/develop/.github/workflows/release.yml) | On `v*` tag pushes, waits for CI, runs `dotnet run -- release pack sign publish` under **`production`**, attaches signed `bin-v{version}.zip` and the [standalone `pyrevit-doctor.exe`](#standalone-pyrevit-doctorexe) to the draft GitHub Release, then notifies linked issues. |
| **`Update Winget manifests`** | [`winget.yml`](https://github.com/pyrevitlabs/pyRevit/blob/develop/.github/workflows/winget.yml) | After a GitHub release is **published**, runs `dotnet run -- winget` to submit WinGet manifest PRs. Strips `ElevationRequirement: elevationProhibited` from generated user-scope installers before submit (see Troubleshooting). |
| **`Push Chocolatey packages`** | [`choco.yml`](https://github.com/pyrevitlabs/pyRevit/blob/develop/.github/workflows/choco.yml) | After a GitHub release is **published**, downloads the signed `pyrevit` and `pyrevit-cli` `.nupkg` files from that release and runs `dotnet run -- choco` under **`production`** to push them to the Chocolatey community feed. Can also be dispatched with a release tag to push again. |
| **`pyRevit Revit integration tests`** | [`revit-integration.yml`](https://github.com/pyrevitlabs/pyRevit/blob/develop/.github/workflows/revit-integration.yml) | Signs `bin/` with a throwaway certificate, launches Revit 2022-2027 by default, and fails if any of them shows the unsigned add-in dialog. Needs a self-hosted runner with Revit; see [Revit integration tests](#revit-integration-tests). |
| **`pyRevitDocsCI`** | [`docs.yml`](https://github.com/pyrevitlabs/pyRevit/blob/develop/.github/workflows/docs.yml) | Builds the mkdocs site and publishes one version of it to `gh-pages` with `.github/scripts/publish-gh-pages.sh`. Release tags publish `/X.Y/`, pushes to the `docs` branch republish the release it documents, pushes to `develop` publish `/dev/`, and a manual run publishes any ref. Branch pushes run only when they change a file in the workflow's `paths` filter. See [Versioned docs](#versioned-docs). It does not use the ModularPipelines project. |
| **`pyRevit Docs Check`** | [`docs-check.yml`](https://github.com/pyrevitlabs/pyRevit/blob/develop/.github/workflows/docs-check.yml) | Runs `mkdocs build --strict` on pull requests that touch `docs/`, `mkdocs.yml`, `pyrevitlib/pyrevit/`, root `*.md` files or `Pipfile.lock`, and fails on any build warning (a docstring griffe cannot parse, a broken link). Read-only; it publishes nothing. |
| **`pyRevit Docs Preview`**, **`pyRevit Docs Preview Deploy`** | [`docs-preview.yml`](https://github.com/pyrevitlabs/pyRevit/blob/develop/.github/workflows/docs-preview.yml), [`docs-preview-deploy.yml`](https://github.com/pyrevitlabs/pyRevit/blob/develop/.github/workflows/docs-preview-deploy.yml) | Publishes a preview of the docs for pull requests that touch `docs/` or `mkdocs.yml`. See [Docs previews](#docs-previews). |
| **`issues-manager`**, **`Close inactive issues`** | [`issues-manager.yml`](https://github.com/pyrevitlabs/pyRevit/blob/develop/.github/workflows/issues-manager.yml), [`stale-issues.yml`](https://github.com/pyrevitlabs/pyRevit/blob/develop/.github/workflows/stale-issues.yml) | Issue housekeeping: slash commands and the `needs-more-info` follow-up on comments, and a daily job that marks `needs-more-info` issues stale after 60 days without activity and closes them 14 days later. |

The CI **`notify`** job (develop pushes only) runs `dotnet run -- notify` inline in `ci.yml` with `issues: write` and does **not** use the `production` environment. It `needs` both `build` and `wip`, so a failed WIP pack also holds back the notification.

This split guarantees that:

- every DLL shipped inside an installer carries an Authenticode signature,
- the installer `.exe`/`.msi` themselves are Authenticode-signed,
- the `.nupkg`'s embedded checksum matches the signed installer users actually download, and
- the `.nupkg` itself carries a NuGet author signature so Chocolatey clients can verify it.

## Test execution

`ci.yml` installs the pinned testing dependencies from `Pipfile.lock`, runs the unified Python selection before the product build, and runs the unified C# selection afterward. `dev/tests/run_tests.py` discovers suites, validates tags, checks per-module coverage baselines, and produces unique reports under `.test-results/`. Artifacts are uploaded even when a test or coverage gate fails.

Tests using the Revit API or requiring installed/running Revit are excluded from the CI test runner and run locally; see [local Revit tests](testing.md#revit-integration-tests). The self-hosted Revit load check is a separate workflow, described in [Revit integration tests](#revit-integration-tests). Product building does not execute test fixtures; local and CI validation use the same shared test entry point.

## Docs previews

A pull request that changes `docs/` or `mkdocs.yml` gets a preview of the whole site at `https://docs.pyrevitlabs.io/pr-preview/pr-<number>/`. A bot comment on the pull request carries the link and is updated on every push. The preview is deleted when the pull request is closed or merged.

Two workflows do this, because building the docs runs the pull request's own code (`docs/gen_ref_pages.py`):

| Workflow | Token | What it does |
|---|---|---|
| [`docs-preview.yml`](https://github.com/pyrevitlabs/pyRevit/blob/develop/.github/workflows/docs-preview.yml) | Read-only, no secrets | Runs `mkdocs build` on the pull request and uploads the site as the `docs-preview-site-pr-<number>` artifact. |
| [`docs-preview-deploy.yml`](https://github.com/pyrevitlabs/pyRevit/blob/develop/.github/workflows/docs-preview-deploy.yml) | Write, runs from the default branch | Copies that artifact into `pr-preview/pr-<number>/` on `gh-pages` and comments. It never checks out or executes pull request code. The pull request number in the artifact name is only a claim: the job publishes when that pull request's head repository, branch and commit match the build that produced the artifact. A second job removes the folder when the pull request closes; both jobs share one concurrency group per head branch with `queue: max`, so a pending cleanup is never displaced, and a deploy that finds its pull request already closed removes the preview instead of publishing it. |

The preview is served from the official docs domain, so not every pull request is published automatically:

- Branches in this repository, and forks whose author is an owner, member, collaborator or previous contributor, are published on every push.
- Any other fork gets a comment with a link to the build artifact. Review the changes, then add the **`docs-preview`** label to publish. The label keeps later pushes published too.

Changes that only touch `pyrevitlib/` do not trigger a preview, even though the API reference is generated from it.

## Versioned docs

[`docs.yml`](https://github.com/pyrevitlabs/pyRevit/blob/develop/.github/workflows/docs.yml) publishes each minor release to its own folder, and Material's version selector (`extra.version.provider: mike` in `mkdocs.yml`) switches between them:

| Trigger | Publishes |
|---|---|
| Release tag `vX.Y.Z…` | `/X.Y/`, built from the tag. Later patches overwrite it. |
| Push to `docs` | `/X.Y/` of the release in `pyrevitlib/pyrevit/version`, so doc fixes reach the current release without a new tag. |
| Push to `develop` | `/dev/`. |
| Manual run | Any `ref`, with an optional `version` override. Use it to backfill older releases, for example `ref: v7.0.1.26312+1155`. Do not go further back than 6.5. |

Branch pushes run only when they change a file matched by the `paths` filter of `docs.yml`: `docs/`, `mkdocs.yml`, `pyrevitlib/`, root `*.md` files, `pyRevitfile`, the CLI and runtime sources some pages are generated from, and the docs workflow and scripts. A push that changes nothing else, such as a `Pipfile.lock` update, publishes nothing; run the workflow manually to publish it. GitHub does not apply path filters to tag pushes, so every release tag publishes.

Each `X.Y` folder records the release it was built from in `.release`. A deploy of an older patch than the one already published is skipped, so a slow build of `7.1.0` never replaces `7.1.1`. A skipped deploy fails a branch push or a manual run, so fixes on `docs` that a newer patch tag holds back show up as a failed run; on a tag push it is a warning. An equal release does publish, so build the minor that the `docs` branch documents from `ref: docs`, not from its tag, or the tag's older text replaces the doc fixes. A manual run whose `version` override does not match the release of its `ref` always publishes and keeps the recorded release, so later patch builds are still compared against it.

The build wraps `mkdocs.yml` in a generated config that sets `site_url` to `/latest/`, so every version's canonical link points at the latest docs, and adds the version selector to older tags whose `mkdocs.yml` predates it.

After copying the site, `publish-gh-pages.sh` runs `.github/scripts/docs_versions.py`, which keeps `versions.json` and rebuilds what derives from the highest `X.Y`:

- `latest/`, a copy of that version.
- A redirect page at the root for every page of `latest/`, so links to the old unversioned site (`/get-started/`) and `/` keep working.
- `404.html`, `robots.txt` (keeps search engines out of `/dev/` and `/pr-preview/`), and `llms.txt` with its links pointing at `/latest/`.

`docs/llms.txt` links to the unversioned site, so on every deploy the script also rewrites the `llms.txt` of each version folder to link into that folder: `/7.0/llms.txt` links to `/7.0/` pages, and the copies in `latest/` and at the root link to `/latest/`.

Anything else at the root of `gh-pages` is deleted on every deploy; version folders, `pr-preview/` and `CNAME` are kept. Do not go back to `mkdocs gh-deploy`: it rewrites the whole branch and deletes every version and open preview.

## Revit integration tests

GitHub-hosted runners cannot run Revit, so [`revit-integration.yml`](https://github.com/pyrevitlabs/pyRevit/blob/develop/.github/workflows/revit-integration.yml) targets a self-hosted runner labelled `self-hosted, windows, revit`. It answers one question the unit tests cannot: **does Revit load the build without the unsigned add-in dialog?**

The job builds `bin/`, signs it with a throwaway certificate via `dotnet run -- sign-test`, then launches each Revit year and reads the outcome out of that session's journal:

| Journal evidence | Meaning |
|---|---|
| `Registering <event> event by application PyRevitLoader` | The add-in loaded and initialised |
| `TaskDialog_Security_Unsigned_File_Loading` | The Unsigned Add-In dialog appeared — the failure this job exists to catch |
| `TaskDialog_External_Tools_External_Tool_Failure` naming `PyRevitLoader` | Revit refused the add-in outright |

Any dialog fails the job. An unattended prompt that nobody answers would otherwise hang Revit until the job timed out, and "it eventually loaded after a prompt" is exactly the regression being guarded against.

The engine directory per year is not a free choice. `pyrevitlib/pyrevit/compat.py` defines `NETCORE` as Revit 2025 onwards and `NETFRAMEWORK` as 2024 and earlier, so the job points 2025-2027 at `bin/netcore/engines/` and 2022-2024 at `bin/netfx/engines/`. Handing a year the wrong one makes Revit refuse the add-in, which reads like a trust failure but is not.

### Runner requirements

- The runner session must be **non-interactive** (service or session 0). Adding the certificate to `CurrentUser\Root` raises a modal Windows Security Warning; a session that can display it blocks the add forever with nobody to answer, so the job runs that add under a 90-second watchdog and fails with an actionable message instead of hanging. `CurrentUser\TrustedPublisher` never prompts, which is why the job adds the certificate there without a watchdog.
- Either let the job create the throwaway certificate, or pre-provision one and pass its SHA-256 fingerprint in `TestSigning__Fingerprint` — the sign tool rejects a SHA-1 thumbprint, so the job computes SHA-256 over `RawData`. The subject must start with `CN=pyRevit CI Test` so `RejectTestSignedBinariesModule` can detect the signatures and keep them out of installers.
- The certificate is removed from `My`, `Root` and `TrustedPublisher` in an `if: always()` step.

### Why not on pull requests

The job does not run for pull requests, and in particular never for fork PRs. It needs a runner that holds a trusted certificate and executes the code under test; running unreviewed code there would let a PR sign binaries with a certificate the runner trusts. It is also slow, because each Revit year needs its own launch. Start it by hand with `workflow_dispatch` for every release candidate, as the [release qualification](release-qualification.md#automated-gates) asks; `revit_years` selects the years for a targeted run. Pushes to `release/**` that touch the workflow's `paths` filter are set to start it too, but don't rely on that: the push of `release/v7.2.0` started no run.

### Verified support matrix

Result of running the job on a Windows 11 host with Revit 2021-2027 installed, using a self-signed code-signing certificate in `CurrentUser\Root` plus `CurrentUser\TrustedPublisher`:

| Revit | Engine | Result |
|---|---|---|
| 2021 | `netfx` | Not verified: this host's Revit 2021 install is missing `Autodesk Shared\Revit Schemas 2021` and aborts at startup before add-ins are considered |
| 2022-2024 | `netfx` | Loads silently |
| 2025-2027 | `netcore` | Loads silently |

### `ci.yml` triggers and path filter

`ci.yml` runs when changes touch build-related paths:

- `.github/workflows/`, `build/`, `dev/`, `extensions/`, `pyrevitlib/`, `release/`, `site-packages/`, and root `Pipfile`, `Pipfile.lock`, `pyproject.toml`, `conftest.py`

It is triggered by:

- **Push** to `develop`, `master`, a `release/**` branch, or any `v*` tag (with the path filter above).
- **Pull request** (`opened`, `reopened`, `synchronize`) targeting any branch, including a stacked PR's parent branch (with the path filter).
- **`workflow_dispatch`** for manual runs.

Doc-only or other out-of-scope changes skip CI entirely.

!!! note "New commits to an open PR do re-run CI"

    The pull-request trigger includes `synchronize`, so every push to an open PR's head branch starts a fresh run — no need to close and reopen to get one after fixes. Concurrency is keyed by `pyrevit-ci-<pr number>` with `cancel-in-progress`, so a push supersedes the PR's previous run instead of queueing behind it.

!!! warning "Anything the `build` job runs must be inside the filter"

    The filter decides whether a change is verified at all. Shared test infrastructure and Python suites live under `dev/tests`, covered by `dev/**`. Add every new CI entry point and configuration input to both `paths:` lists. Missing inputs can leave changes unverified or block `release.yml`, which waits for the CI run.

### Official repository vs forks

The version, year, and product-data stamping modules only run when `Build__Channel` is `wip` or `release` **and** `GITHUB_REPOSITORY` is the main repo (`pyrevitlabs/pyRevit`). The downstream `wip` job and the whole `release.yml` workflow are similarly gated on the main repo so secrets are never exposed to forks. Forks still get checkout and an **unsigned** product build via `ci.yml` (useful for PR validation). Unsigned builds (`Channel=none`) still seed `bin/pyrevit-products.json` from `release/` before the labs build so fork PR validation succeeds.

## Prebuilt binaries for clone

**User workflows** (full commands for run-only vs C# contributor): [Developer Guide — Clone workflows](dev-guide.md#clone-workflows).

End users and contributors who only need to **run** pyRevit (not build C#) get `bin/` via `pyrevit clone` or `pyrevit clones update` on **`develop`**, **`master`**, or a **published `v*` release tag** — **no GitHub token** on the public repo when Release assets are available. C# contributors use `git clone`, local `dotnet run -- ci`, and `pyrevit clones update --skip-bin` instead — see Profile 2 in the dev guide.

| Consumer | Source | Auth |
|----------|--------|------|
| `pyrevit clone` / `clones update` (`develop` / `master`) | GitHub Release **`ci-binaries`** assets (fork → upstream SHA fallback) | None (anonymous HTTPS) |
| `pyrevit clone --branch=v*` | GitHub Release **`bin-v{version}.zip`** on the published version tag (signed `bin/`) | None (anonymous HTTPS) |
| `pyrevit clone` / `clones update` (token fallback) | GitHub Packages **`PyRevit.UnsignedBin`** NuGet mirror | `GITHUBTOKEN` (`read:packages`) |
| `pyrevit clone` / `clones update` (token fallback) | Actions artifact `unsigned-bin-<sha>` | `GITHUBTOKEN` (`actions:read`) |
| WIP / release pack pipelines | Actions artifact `unsigned-bin-<sha>` | `GITHUB_TOKEN` in CI |

After each successful CI push to **`develop`** or **`master`** on the main repo (and after each **`v*`** tag CI run):

1. CI zips `bin/` → `unsigned-bin-{fullSha}.zip`
2. Uploads to Release tag **`ci-binaries`** (pre-release), plus rolling **`unsigned-bin-{branch}-latest.zip`**. Tag runs publish as **`unsigned-bin-master-latest.zip`** so clone-of-master does not depend on the master push event.
3. Pushes **`PyRevit.UnsignedBin`** NuGet package to GitHub Packages (token-authenticated CLI mirror)
4. Prunes per-SHA release assets older than the **last 3 successful CI builds** per branch (`develop`, `master`), **including the in-progress run's SHA** (the Actions API `status=completed` filter would otherwise omit it and the just-uploaded zip would be deleted) **and the SHAs of the last 3 `v*` tags** (tag CI reports `head_branch` as the tag name, so those runs never appear in the `branch=develop` / `branch=master` queries). Branch-latest zips are always kept.
5. Prunes **`PyRevit.UnsignedBin`** NuGet versions older than the **last 2 successful CI builds** per branch (`develop`, `master`), also keeping the in-progress run's SHA and the last 2 `v*` tag SHAs.

`release.yml` then re-uploads the same unsigned payload as `unsigned-bin-{sha}.zip` and `unsigned-bin-master-latest.zip` after it downloads the CI artifact — a second, **best-effort** path so a dropped master push cannot leave clone-of-master on a previous release's binaries. A failure there does not block pack/sign/publish.

Anonymous download URL pattern:

```text
https://github.com/pyrevitlabs/pyRevit/releases/download/ci-binaries/unsigned-bin-{sha}.zip
https://github.com/pyrevitlabs/pyRevit/releases/download/ci-binaries/unsigned-bin-develop-latest.zip
https://github.com/pyrevitlabs/pyRevit/releases/download/v{version}/bin-v{version}.zip
```

`+` in a version tag is URL-encoded as `%2B` (for example `v6.5.3.26176%2B2017`). Tag clones work after the GitHub Release is **published**; draft assets are not anonymous.

CLI download order:

1. Signed `bin-v{version}.zip` on the clone remote's own version GitHub Release when `--branch` is a `v*` tag, so a tag clone gets the same signed binaries as the installer rather than the unsigned CI zip of the same commit
2. Release asset for clone remote + commit SHA (`ci-binaries`)
3. Release asset for upstream (`pyrevitlabs/pyRevit`) + same SHA (synced forks)
4. Signed `bin-v{version}.zip` on the upstream version GitHub Release when the clone remote is a fork and `--branch` is a `v*` tag
5. Release branch-latest on clone remote, then upstream (`develop` / `master` only)
6. NuGet `PyRevit.UnsignedBin` (when `GITHUBTOKEN` is set)
7. Actions artifacts (when `GITHUBTOKEN` is set)

See also [`build/README.md`](https://github.com/pyrevitlabs/pyRevit/blob/develop/build/README.md) and the [developer guide](dev-guide.md).

## Feature or fix → `develop` (WIP)

1. Create a branch from **`develop`**, implement the change, open a **PR into `develop`** (touch paths under the filter if you need CI).
2. After the PR is **merged** into **`develop`**, `ci.yml` runs `dotnet run -- ci` on the push event:

    - Stamps copyright/year, applies WIP versioning, refreshes product metadata, builds products, verifies LibGit2, and stages release metadata.
    - Uploads the unsigned `bin/` tree as `unsigned-bin-<sha>`.

3. The same CI run's **`wip` job** (`needs: build`, gated on the main repo) calls the reusable `wip.yml` workflow — there is no separate WIP trigger to wait for. It:

    - Downloads CI artifacts and runs `dotnet run -- pack sign` to sign DLLs, build/sign installers and the Chocolatey `.nupkg`, and upload `pyrevit-wip-installers-<install-version>`.
    - Exports its run id, which the **`notify`** job in `ci.yml` (`needs: [build, wip]`) passes to `dotnet run -- notify` as the link to the **WIP job** of the same run (where signed installers are published).

**Push to `develop` ⇒ signed WIP installers and notification, not a public GitHub Release.**

## Cutting a release (tag-driven)

Merging into `master` does not trigger a release. A maintainer runs through the ritual below, and pushing the `v<version>` tag triggers `ci.yml` (rebuild on the tagged SHA) and `release.yml` (waits for CI, then signs and publishes) in parallel.

### Pre-flight

- Confirm the [release qualification](release-qualification.md) issue of this version is signed off, and that the candidate commit it names is the one you release from. The release commit of step 1 adds only the version stamp on top of it. Step 3 checks that nothing else reached `master`.
- Confirm **`develop`** is green: the latest `pyRevit CI` run on `develop` succeeded and its **`wip` job** produced the signed artifact (`pyrevit-wip-installers-<install-version>`). The WIP job is part of that run, not a workflow of its own — check it in the run's job list.
- Confirm `pyrevitlib/pyrevit/version` and `release/version` reflect the version you intend to publish. `release.yml` hard-fails if the tag name does not match `pyrevitlib/pyrevit/version`.
- On **tag** pushes, CI preserves the committed build version (including the `+HHMM` suffix) from git. **`develop`** and **`master`** branch pushes re-stamp the build number.
- Make sure the required secrets are configured in the **`production`** GitHub environment:

    - `AZURE_TENANT_ID`, `AZURE_CLIENT_ID`, `AZURE_CLIENT_SECRET`, `AZURE_ENDPOINT`, `AZURE_CODE_SIGNING_NAME`, `AZURE_CERT_PROFILE_NAME`
    - `CHOCO_TOKEN`

### Cut a release

1. From a clean local clone on **`develop`**, run the supported release-channel build to stamp the version, copyright, and product metadata:

    ```powershell
    cd build
    $env:Build__Channel = 'release'
    $env:DOTNET_ENVIRONMENT = 'Production'
    dotnet run -c Release -- ci
    cd ..
    ```

    This updates `pyrevitlib/pyrevit/version` and the related tracked release metadata. Review those changes before committing them.

2. Commit the version changes and merge them into **`master`** via your normal PR flow (or push directly if your branch protection allows it):

    ```bash
    git add -A
    git commit -m "release: vX.Y.Z"
    git push
    ```

3. Tag the release commit on **`master`**. The tag name must exactly match `pyrevitlib/pyrevit/version` prefixed with `v`. Pull first, then check the commit you are about to tag against the qualified candidate commit:

    ```bash
    git checkout master
    git pull
    git diff <candidate-sha> HEAD
    ```

    The diff must contain exactly the changes you reviewed in step 1 (version, copyright and product metadata) and nothing else. Any other change on `master` was not qualified: requalify it or leave it out of the release before tagging.

    ```bash
    git tag "v$(cat pyrevitlib/pyrevit/version)"
    git push origin "v$(cat pyrevitlib/pyrevit/version)"
    ```

4. Pushing the tag triggers two workflows in parallel:

    - **`ci.yml`** rebuilds DLLs on the tagged commit and uploads `unsigned-bin-<sha>` (DLLs only; the `release` job builds the installers).
    - **`release.yml`** starts immediately and polls for the matching CI run (via `gh run watch`). The **`release`** job downloads CI artifacts, runs `dotnet run -- release pack sign publish` under **`production`** (sign via `sign code trusted-signing`, draft GitHub Release including signed `bin-v{version}.zip` for `pyrevit clone --branch=v*`, the standalone `pyrevit-doctor.exe` and the signed Chocolatey `.nupkg` files). **`notify`** then posts to linked issues. After you publish the draft release, **`winget.yml`** submits WinGet manifest PRs and **`choco.yml`** pushes the Chocolatey packages.

5. Open the draft release on GitHub, run the [draft release checks](release-qualification.md#draft-release-and-after-publishing), review the auto-generated notes, then publish it.

!!! tip "Manual re-run"

    Running **`workflow_dispatch`** on `release.yml` is supported but the `if` guard still requires `github.ref_type == 'tag'`, so the dispatch must be invoked against an existing `v*` tag — not a branch. Use it to retry a failed release without re-pushing the tag.

    The dispatch takes three inputs: `notify_only` (run only the `notify` job, for example to re-post the release URL to linked issues), `release_url` (the published release URL passed to `notify` — required when `notify_only` is set), and `tag_ref` (the `v*` tag the run checks out).

### Post-release

Bump **`develop`** to the next development version so subsequent WIP builds carry the right number. Increment the patch component in both version files and commit them together:

```text
pyrevitlib/pyrevit/version
release/version
```

```bash
git checkout develop
git pull --rebase origin develop
git add pyrevitlib/pyrevit/version release/version
git commit -m "chore: bump next version"
git push origin develop
```

### Hotfix flow

Same as above, but cut the release commit from **`master`** (or a `hotfix/*` branch off `master`) instead of `develop`. After tagging and publishing, cherry-pick the version bump back into `develop`.

## Standalone `pyrevit-doctor.exe`

`pyrevit-doctor.exe` repairs broken installs. `pyrevit doctor` runs the copy next to `pyrevit.exe`, and every published release also carries the executable as an asset of its own, for machines where pyRevit is broken or not installed:

```text
https://github.com/pyrevitlabs/pyRevit/releases/latest/download/pyrevit-doctor.exe
```

The README and the doctor help link to the [releases page](https://github.com/pyrevitlabs/pyRevit/releases) until the first release that carries the asset (7.2.0) is published, because `releases/latest/download/` redirects to the newest release and 404s while that release has no such asset. Switch them to the URL above after that release. These rules keep the URL working:

- **Single file.** `pyRevitDoctor.csproj` publishes with `PublishSingleFile`, so the executable runs without the rest of `bin/`. It is framework-dependent with `RollForward` set to `LatestMajor`, so it needs the .NET 8 runtime or newer, which the pyRevit installers add. `BuildLabsModule` fails the `ci` build when the publish output is not a single file.
- **Same binary as the installers.** `StageStandaloneDoctorModule` (`pack`) copies `bin/pyrevit-doctor.exe` to `dist/` after `bin/` is signed, and `publish` uploads every `dist/*.exe`. The WIP artifact `pyrevit-wip-installers-<install-version>` contains it too.
- **Unversioned asset name.** `releases/latest/download/` resolves by file name against the newest published release that is not a pre-release, so renaming the asset breaks the link. A draft release does not serve it yet.

## Refreshing vendored dependencies (maintainer-only)

The DLLs under `dev/libs/netfx/` and `dev/libs/netcore/` (`pyRevitLabs.MahAppsMetro.dll`, `pyRevitLabs.NLog.dll`, `pyRevitLabs.Json.dll`, `pyRevitLabs.PythonNet.dll`, `ControlzEx.dll`, ...) are vendored: projects that consume these DLLs reference them via `HintPath="$(PyRevitDevLibsDir)\..."`, and the files are committed to git. CI does **not** rebuild them; the ModularPipelines build invokes labs, engines, runtime, and autocomplete builds.

When you bump a submodule under `dev/modules/` (MahApps.Metro, NLog, Newtonsoft.Json, Python.Net, IronPython2/3), you need to refresh the vendored output **locally** and commit the result:

```bash
# one-time setup: install the .NET Core 3.1 SDK (MahApps.Metro netcore TFM
# targets netcoreapp3.1; it's EOL but still publicly available)
winget install Microsoft.DotNet.SDK.3_1

# publish the changed dependency project directly into the appropriate vendored folder
dotnet publish <dependency.csproj> -c Release -f <target-framework> -o dev/libs/<netfx-or-netcore>

# review and commit the diff
git add dev/libs
git commit -m "chore(libs): refresh vendored deps for <submodule> bump"
```

Use the target framework already referenced by the consuming pyRevit project, and inspect the output before committing because `dotnet publish` can include transitive assemblies. This keeps the CI hot path on the SDKs preinstalled on `windows-2025` (.NET 4.8 + .NET 8 + .NET 10) and avoids depending on the EOL 3.1 archives in a hosted runner. If a submodule ships only via NuGet, switch the consuming `.csproj` to a `PackageReference` instead of a vendored `HintPath`.

## Version files and commands

| File | Purpose |
|------|---------|
| `pyrevitlib/pyrevit/version` | Full **build** version string used across the product (drives the `v*` tag name). |
| `release/version` | **Install** / marketing version used for installers and the release title. |

CI and local product builds invoke the ModularPipelines project from [`build/`](https://github.com/pyrevitlabs/pyRevit/tree/develop/build) via `dotnet run`:

| Command | When / purpose |
|---------|----------------|
| `dotnet run -- ci` (in `build/`) | Validate the environment, stamp configured metadata, build products, and stage CI outputs. |
| `dotnet test tests/Build.Tests.csproj` | Build-project unit tests (also run in CI) |
| `python dev/tests/run_tests.py` | Shared API-free C#/Python discovery, reports, and per-module coverage gates; CI uses the same language selections. |
| `python dev/checks/check_revit_api_compat.py --baseline` | Revit API version-compatibility lint of `pyRevitTools.extension` and `pyrevitlib`. Run by `dotnet run -- ci` (`CheckRevitApiCompatModule`), and as `pipenv run check-revit-api`. Fails only on findings missing from the committed baseline. The module uses the first `python`, `python3` or `py` on `PATH` that is 3.10 or newer; in CI, that is the Python 3.14 set up by `ci.yml`. See [Revit API compatibility lint](revit-api-compat.md). |
| `dotnet run -- pack sign` | WIP/release pack path after artifact restore |
| `dotnet run -- publish` | Draft GitHub release |
| `dotnet run -- choco` | Push the `.nupkg` files in `dist/` to Chocolatey (needs `Publish__ChocoToken`) |
| `dotnet run -- notify` | Post WIP/release URL to linked issues |

## Quick reference

| Goal | Action |
|------|--------|
| Validate a change in CI | PR to **`develop`**; ensure changed paths match the workflow filter. |
| WIP installers + issue ping | Merge PR → **`develop`** (the push runs `ci.yml`; its `wip` job calls `wip.yml`, then `notify`). |
| Ship a release | Stamp release on `develop`, merge to `master`, tag `v<version>` on `master`, push the tag. |
| Publish the release | Open the **draft** release on GitHub and publish when ready. |
| Next dev version after release | Increment both version files on `develop`, commit, and push. |

## Troubleshooting

- **Release fails on `Validate tag matches version`**: the tag (e.g. `v4.8.16`) doesn't match `pyrevitlib/pyrevit/version`. Delete and recreate the tag with the right name, or update the version file and re-tag. If the tag and checkout match but the error shows different `+HHMM` suffixes (e.g. tag `+1406` vs file `+1212`), CI re-stamped the build number on a tag push — tag CI must preserve the committed version; move the tag to a commit that includes that fix and re-run.
- **Release fails on `Wait for CI to complete on tagged commit`**: CI either failed or didn't start within 10 minutes of the tag push. Investigate the CI run for the tagged SHA; once it is green, re-run `release.yml`.
- **Release fails on `Download unsigned bin artifact`**: the CI run exists but the expected `unsigned-bin-<sha>` artifact is missing (most often because CI failed before the upload step). Fix CI and re-run `release.yml`.
- **`unsigned-bin-master-latest.zip` is older than the current `master` HEAD / tagged release**: the master push event may have been dropped, or prune previously deleted the per-SHA zip. Run **`workflow_dispatch`** of `ci.yml` on **`master`** to rebuild and refresh `ci-binaries`. Tag CI and `release.yml` also refresh `unsigned-bin-master-latest.zip` so clone-of-master does not depend on that push.
- **Release fails on `Build Installers`**: Inno Setup (`ISCC.exe`), MSBuild, or the legacy WiX v3.x CLI MSI project failed. `windows-2025` preinstalls Inno Setup 6 and WiX Toolset v3.x; MSBuild is resolved from `PATH` or Visual Studio's `vswhere.exe`. Local installer builds need the same tools installed.
- **Release fails on `Build Choco Package`**: `choco pack` failed, or the upstream signed installer was missing when the SHA was computed. Confirm `Sign installers` produced the expected `dist/*.exe`/`.msi` outputs before this step ran.
- **Release fails on `Sign Choco Package`**: this step uses the `dotnet sign` CLI (installed via `dotnet tool install --global sign --prerelease`) and authenticates to Azure Trusted Signing via the `AZURE_TENANT_ID` / `AZURE_CLIENT_ID` / `AZURE_CLIENT_SECRET` env vars (DefaultAzureCredential chain). Common causes: (a) the certificate profile lacks the `1.3.6.1.5.5.7.3.3` Code Signing EKU required for NuGet author signing; (b) the App Registration is missing the `Trusted Signing Certificate Profile Signer` role on the Signing Account; (c) the `--prerelease` flag was removed and `sign` is no longer marked prerelease (drop `--prerelease` once the tool has a stable GA release). `Azure/artifact-signing-action` is not an option for the `.nupkg`: its v2.0.0 PowerShell module routes `.nupkg` to `signtool.exe`, which doesn't recognize the format. Verify upstream NuGet support before changing this.
- **Signing step fails (DLLs or installers)**: verify the `production` environment secrets above are present and not expired.
- **Choco push fails**: it runs in **`choco.yml`** after the release is published, not in `release.yml`. Check `CHOCO_TOKEN` in the **`production`** environment and that the published release carries `pyrevit.<version>.nupkg` and `pyrevit-cli.<version>.nupkg` (both are built by `Build Choco Package` in the **`release`** job). Run **`choco.yml`** again with the release tag; a package version the feed already has is skipped.
- **Draft release exists but issues were not notified**: check the **`notify`** job log. If `notify` succeeded but no comments appeared, commits since the previous tag must include `#<issue>` in the message. If `notify` failed with 403, confirm the job has `issues: write` and is **not** assigned to the `production` environment (environment deployment tokens can block issue comments).
- **Notify hit GitHub secondary rate limit**: large merges can reference many issues; GitHub may throttle rapid comment creation (`SecondaryRateLimitExceededException`). The notify step uses `continue-on-error: true` so **`build`** / **`wip`** / **`release`** are unaffected. `NotifyIssuesModule` throttles comments and stops gracefully when rate-limited — check logs for `Posted X of Y` and re-run **`notify`** later if needed.
- **Notify failed on empty `release_url`**: in a tag-triggered run, the **`release`** job did not write `dist/github-release-url.txt` during publish (check **`Run release pipeline`** logs for `Deployment GitHub`). Re-run **`release`**, then re-run **`notify`**. In a manual `notify_only` dispatch, the URL comes from the `release_url` input instead, so check that input before re-running. The notify job does not look up releases by tag, because tags containing `+` break `gh release view`.
- **Draft release exists but `notify` did not run**: the **`release`** job must finish successfully before **`notify`** starts. Fix or re-run **`release`**, then re-run **`notify`** if the draft release URL is already available.
- **WinGet validation fails with `0x8A150056` / `elevationProhibited`**: WinGet's validation VM uses an administrator-capable account. Inno user installers built with `PrivilegesRequired=lowest` still block installation there even after removing `ElevationRequirement: elevationProhibited` from the manifest (WinGet reads the restriction from the installer). The `winget` pipeline publishes **machine-scope admin installers only** and strips `elevationProhibited` if `wingetcreate` adds it. Per-user installers remain on GitHub Releases. Pushing a manifest update to the winget-pkgs PR re-triggers validation automatically (`@wingetbot run` requires Moderator).
- **`pyrevit clone --branch=v*` fails to find binaries**: the GitHub Release for that tag must be **published** (draft assets are not anonymous). Confirm `bin-v{version}.zip` is listed on the release, then retry. Use `--skip-bin` only when you will sideload `bin/` yourself.

## Related reading

- [Developer Guide](dev-guide.md) — local setup and building.
- [Architecture](architecture.md) — how pyRevit is structured at runtime.
