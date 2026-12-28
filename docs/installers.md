# Installers

Each release publishes two products, each as a per-user and an all-users (admin) installer:

| Installer | Installs | Scope |
|---|---|---|
| `pyRevit_<version>_signed.exe` | pyRevit and its CLI | Current user, no elevation. Installs to `%APPDATA%\pyRevit-Master` and puts the CLI on the user `PATH`. |
| `pyRevit_<version>_admin_signed.exe` | pyRevit and its CLI | All users. Installs to `Program Files\pyRevit-Master`, puts the CLI on the system `PATH` and attaches pyRevit to Revit for all users. |
| `pyRevit_CLI_<version>_signed.exe` | The CLI only | Current user, no elevation. |
| `pyRevit_CLI_<version>_admin_signed.exe` (also as `.msi`) | The CLI only | All users, system `PATH`. |

## Which installer to use

Install pyRevit with one of the **pyRevit** installers. It already contains the CLI (`pyrevit.exe`), so there is no need to install the CLI installer as well.

The **pyRevit CLI** installers are for administrators who deploy and configure pyRevit themselves with `pyrevit clones` and `pyrevit attach`, for example in a deployment script. They install `pyrevit.exe` and nothing else: no pyRevit clone and no extensions.

## Update pyRevit

Close Revit and quit every AI client that uses pyRevit's [MCP server](agents/get-started.md), such as Claude Code or Cursor. Such a client keeps `pyrevit.exe` running, and the installer may then be unable to replace its files. If Setup says that it was unable to close all applications, or stops with **DeleteFile failed; code 5**, quit the client and choose **Try again**. If the error comes back, check whether `pyrevit.exe` is still running, as described in [Troubleshooting](agents/troubleshooting.md). It can take a few minutes to finish a tool call.

Then run the installer of the new release over the existing install. Use the same kind of installer as before: per user or for all users. The installer uses the existing install folder and starts with the components chosen there.

Before it copies the new release, and only when the install folder holds an install made by the same installer, it deletes the folders it ships: `bin`, `pyrevitlib`, `site-packages` and the bundled `pyRevit*.extension` folders under `extensions`. A tool that the new release removed or renamed is gone after the update. Everything else in the install folder stays, such as your own extensions next to the bundled ones in `extensions`. Changes you made inside the folders the installer ships are lost. The [configuration file](teams/configuration-file.md) and the extensions installed with the **Extensions** tool or `pyrevit extend` are outside the install folder by default and stay too.

The pyRevit CLI `.exe` installers update their own install folder the same way: they delete its `bin` folder before they copy the new release. The `.msi` replaces only the files it installed; other files in its `bin` folder stay.

The all-users CLI `.exe` and the `.msi` both install to `Program Files\pyRevit CLI`. Keep using the package type you installed: uninstalling one of them removes files the other still needs. To switch between the `.exe` and the `.msi`, uninstall the existing pyRevit CLI first.

### Switch between per user and all users

The per-user installer stops when pyRevit is installed for all users, and the all-users installer stops when pyRevit is installed for your user account. Its message names the existing install folder. A silent install (`/VERYSILENT`) stops without a message: with exit code 1, or with exit code 3 when a last check, just before it copies files, finds the other install. To switch, uninstall the existing install in **Settings > Apps > Installed apps**, then run the other installer. An entry in **Installed apps** whose install folder no longer exists does not stop the installer. The pyRevit CLI `.exe` installers do the same for an installed pyRevit CLI. They do not detect a CLI installed with the `.msi`, and the `.msi` does not check for a per-user CLI.

The all-users installer only sees the per-user install of the account that approves its elevation prompt. A deployment tool that runs it under another account does not stop at a user's per-user install.

!!! warning "Installs of pyRevit 5.3 and older"

    Their installers registered every release as a separate program, which this installer does not detect. Uninstall such a release before installing this one. Otherwise Windows lists both, and uninstalling the old one later can remove files of this one.

## What the CLI installers do to an existing setup

This is by design when the CLI is the only pyRevit on the machine. Installing, and uninstalling, a CLI `.exe` installer (per-user or all-users) starts from a clean slate by running:

```shell
pyrevit caches clear --all --force
pyrevit detach --all
```

`--force` ends running Revit processes without saving (see [Caches](cli/caches.md)), so save your work and close Revit before you install or uninstall.

`pyrevit detach --all` removes the pyRevit `.addin` manifests from every Revit version, both the current user's and the all-users ones. Both CLI `.exe` installers skip these two commands, on install and on uninstall, when the full pyRevit installer is registered, so an existing full install stays attached. On a machine without a registered full install they still detach. The full install is looked up in the current user's registry and in the machine registry, so the all-users installer misses a per-user full install under another admin account, as described in [Switch between per user and all users](#switch-between-per-user-and-all-users). The `.msi` CLI package does not check for a full install and still runs both commands.

To attach a clone again:

```shell
pyrevit attach <clone-name> default --installed
```

To attach it for all users, run this from an elevated command prompt:

```shell
pyrevit attach <clone-name> default --installed --allusers
```

The pyRevit installers run the same two commands, then register the installed clone and attach it to Revit again, so Revit has pyRevit when they finish. This only covers Revit versions that the installed pyRevit release supports. A Revit version below that minimum loses its attachment and is not attached again; use a pyRevit release that supports that Revit version to run pyRevit there.

If pyRevit disappeared from Revit after you installed the CLI, either run the pyRevit installer again or attach the existing clone with `pyrevit attach`.
