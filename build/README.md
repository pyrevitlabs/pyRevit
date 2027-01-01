# pyRevit ModularPipelines build

C# ModularPipelines project for local product builds and GitHub Actions CI/CD.

## Prerequisites

- .NET 10 SDK (preinstalled on `windows-2025` runners)
- `dotnet`, `msbuild`, `go` on PATH
- Inno Setup 6 (`ISCC.exe`) for installer builds — preinstalled on `windows-2025`
- WiX Toolset v3.x build tools for the legacy CLI MSI project — preinstalled on `windows-2025`
- `choco` for Chocolatey packaging/publish
- `wingetcreate` for WinGet manifest updates (release publish workflow)
- Azure Trusted Signing credentials for `sign` steps (production only)

### Local development

If a dev clone is attached to this repository, **close Revit** before running `dotnet run -c Release -- ci`. Revit loads engine DLLs from `bin/netfx/engines/` and blocks in-place updates (same constraint as core DLL updates in pyRevit).

If the build fails with MSB3021 on paths under `bin/netfx/engines/...`, close Revit and retry.

Open [`pyRevit.Build.slnx`](pyRevit.Build.slnx) in Visual Studio to inspect or debug the build project.

## Run locally

From the repository root:

```powershell
cd build
dotnet run -c Release -- ci
```

### Build DLLs from the command line

The `ci` pipeline mode builds all product DLLs, tools, and engines into `bin/`:

```powershell
cd build

# Unsigned product build (Channel=none by default: committed version files stay untouched, assemblies still carry the printed build version)
dotnet run -c Release -- ci

# WIP-style stamping + product build (matches a develop or release/* push on the main repo)
$env:Build__Channel = 'wip'
dotnet run -c Release -- ci

# Release-style stamping + product build (matches master / tag CI on the main repo)
$env:Build__Channel = 'release'
$env:DOTNET_ENVIRONMENT = 'Production'
dotnet run -c Release -- ci
```

Debug configuration:

```powershell
dotnet run -c Debug -- ci
```

Outputs land under `bin/` (`netfx/`, `netcore/`, engines, CLI, doctor, autocomplete, etc.). LibGit2 native DLL verification runs at the end of `ci`. Native binaries for non-Windows platforms are removed from the `runtimes\` folders under `bin/`. The autocomplete app builds with the Go module versions pinned in its `go.mod`; update them in their own commits.

`Channel=none` (the default) is valid for unsigned local builds and fork PR validation. The pipeline seeds `bin/pyrevit-products.json` from [`release/pyrevit-products.json`](../release/pyrevit-products.json) before building labs.

On a **clean checkout** (no tracked `bin/`), `ci` builds in this order:

0. Seed `bin/pyrevit-products.json` from `release/` (stamping may update it when `Build__Channel` is `wip` or `release` on the main repo)
1. Labs (`pyRevitLabs.sln` + CLI/doctor)
2. IronPython deps → seeds `bin/*/engines/IPY2712PR/` from `dev/modules/`
3. Loaders (`pyRevitLoader.*`, not runners)
4. Runtime (`pyRevitLabs.PyRevit.Runtime.sln`)
5. Runners (`pyRevitRunner.*`)
6. Static assets from `release/`

The pipeline owns this complete dependency, engine, and runtime build sequence.

The `bin/` directory is **not tracked in git**. It is produced locally by `dotnet run -- ci` or downloaded by `pyrevit clone` / `pyrevit clones update` from **public GitHub Release assets**: `ci-binaries` (`unsigned-bin-{sha}.zip`) for **`develop`** / **`master`**, and `bin-v{version}.zip` on published **`v*`** tags. Static assets are staged from [`release/bin-assets/`](../release/bin-assets/) and [`release/cengines/`](../release/cengines/); host/product JSON templates live under [`release/`](../release/). **Contributors edit** [`release/pyrevit-hosts.json`](../release/pyrevit-hosts.json), not files under `bin/`.

### Clone workflows (getting `bin/`)

Full copy-paste commands for **run in Revit** (CI binaries) vs **C# contributor** (local build): [Developer Guide — Clone workflows](../docs/dev-guide.md#clone-workflows).

**Profile 1 — CI binaries** (no local build):

```powershell
pyrevit clone myclone --source <repo-url> --dest <parent-dir> --branch develop
pyrevit attach myclone default --installed
pyrevit clones update myclone
```

**Profile 2 — local build** (do not use `pyrevit clone`):

```powershell
git clone <your-fork-url>
cd pyRevit
git checkout develop
git submodule update --init --recursive
cd build && dotnet run -c Release -- ci && cd ..
pyrevit clones add dev .
pyrevit attach dev default --installed
# after git pull:
pyrevit clones update dev --skip-bin
```

CI publishes `unsigned-bin-<sha>.zip` to the **`ci-binaries`** release and mirrors **`PyRevit.UnsignedBin`** on GitHub Packages (CLI fallback when `GITHUBTOKEN` is set). Release assets are pruned to the last **3 SHAs per branch** (`develop`, `master`); NuGet package versions are pruned to the last **2 SHAs per branch**. Published `v*` GitHub Releases also attach signed `bin-v{version}.zip` for tag clones. See [CI/CD](../docs/ci-cd.md#prebuilt-binaries-for-clone).

Run unit tests:

```powershell
python dev/tests/run_tests.py --language dotnet
```

Product builds do not execute tests. The runner, run from the repository root, provides shared C#/Python discovery, reports, and per-module coverage gates; CI runs the same language selections. Revit API tests remain local; see `docs/testing.md`.

### Pipeline modes

| Args | Purpose |
|------|---------|
| `ci` (default) | Stamp versions, build products, verify LibGit2, stage release metadata (tag builds preserve the committed version; branch builds re-stamp) |
| `pack` | Restore CI-stamped metadata (if present), build Inno/MSI installers and the `pyrevit` and `pyrevit-cli` Chocolatey packages, and stage `dist/pyrevit-doctor.exe` as the standalone doctor download (requires `bin/`) |
| `sign` | Sign binaries, installers, and `.nupkg` via `sign code trusted-signing` |
| `local` | Run `ci`, then sign `bin/` with a per-machine developer certificate so Revit loads it without the unsigned add-in dialog. Local only; refuses when `CI` is set or the channel is `wip`/`release` |
| `sign-test` | Sign `bin/` with the certificate whose SHA-256 fingerprint is in `TestSigning__Fingerprint` (CI test runners). The certificate must be in `CurrentUser\My` and its subject must start with `CN=pyRevit CI Test` so packaging can detect it. Refuses `wip`/`release` and cannot be combined with `pack`, `sign` or `publish` |
| `--trust-cert` | Create and trust the developer certificate for the current user. Separate from `local` because trusting a new self-signed root raises a modal Windows prompt, which belongs in its own step rather than in the middle of a build. Refuses when `CI` is set |
| `--remove-cert` | Delete the developer certificate created by `local` from `CurrentUser\My`, `Root` and `TrustedPublisher` |
| `publish` | Generate release notes, create draft GitHub release with the signed installers and `.nupkg` files |
| `winget` | Generate WinGet manifests (machine-scope installers only), strip `elevationProhibited` if present, submit PRs to winget-pkgs |
| `choco` | Push the signed `.nupkg` files found in `dist/` to Chocolatey. Run after the GitHub release is published, with the `.nupkg` files downloaded from it (see `choco.yml`) |
| `notify` | Comment on linked GitHub issues |

`local` signs with `CN=pyRevit Local Dev (<machine>)` — one year, non-exportable key, renewed when near expiry. Trust it once first; Windows asks you to confirm the new root, and `local` refuses to start until you have:

```powershell
dotnet run -c Debug -- --trust-cert
dotnet run -c Debug -- ci local
```

`--trust-cert` on its own only touches the certificate — it never builds, and it cannot be combined with `local`.

To undo it — note this removes the certificate only, so `bin/` keeps the test signatures it already has:

```powershell
dotnet run -c Debug -- --remove-cert
```

Rebuild with `ci` afterwards, or `pack` will refuse to package the test-signed binaries it finds.

Combine modes as needed, e.g. WIP pack+sign:

```powershell
dotnet run -c Release -- pack sign
```

After downloading CI artifacts locally (`bin/` + `ci-stamped/` at the repo root), `pack` restores stamped installer/version files from `ci-stamped/` before building installers.

Release (tag builds, after CI artifacts are restored):

```powershell
dotnet run -c Release -- release pack sign publish
```

## Configuration

Non-secret defaults live in [`appsettings.json`](appsettings.json). Override via environment variables:

| Variable | Purpose |
|----------|---------|
| `Build__Channel` | `none`, `wip`, or `release` |
| `Build__NotifyFromSha` | Which commits `notify` leaves out, because they were notified before: up to the last notified commit for WIP builds, everything in the earlier releases (tags, separated by spaces) for a release |
| `Build__NotifyUrl` | URL posted to linked issues; `notify` fails without it, unless `publish` drafted a release in the same checkout |
| `Signing__TenantId`, `Signing__ClientId`, `Signing__ClientSecret`, `Signing__Endpoint`, `Signing__SigningAccountName`, `Signing__CertificateProfileName` | Azure Trusted Signing |
| `Publish__ChocoToken` | Chocolatey push token |
| `Publish__WingetToken` | WinGet manifest submit token |
| `Publish__WingetReplaceVersion` | Optional previous catalog version for `wingetcreate submit -r` when replacing an older entry (must differ from the version being submitted) |
| `GITHUB_TOKEN` | GitHub API access for releases/notify |
| `GITHUBTOKEN` | Optional: pyRevit CLI fallback to Actions artifacts for private forks (`actions:read`) |

Set `DOTNET_ENVIRONMENT=Production` to load [`appsettings.Production.json`](appsettings.Production.json).

On GitHub Actions, version stamping on the main repo is gated by `Build__Channel` **and** `GITHUB_REPOSITORY == pyrevitlabs/pyRevit`.

## GitHub workflows

- [`ci.yml`](../.github/workflows/ci.yml) — `dotnet run -- ci` + unit tests
- [`wip.yml`](../.github/workflows/wip.yml) — `dotnet run -- pack sign`, called by `ci.yml` on pushes to `develop` and `release/*`, so a release candidate branch gets signed WIP installers
- [`release.yml`](../.github/workflows/release.yml) — `dotnet run -- release pack sign publish`
- [`winget.yml`](../.github/workflows/winget.yml) — `dotnet run -- winget` (on release published)
- [`notify-release.yml`](../.github/workflows/notify-release.yml) — `dotnet run -- notify` (on release published)
