# Who is pyRevit for

pyRevit is a toolbar of ready-made tools for Revit and an environment for building your own. Which part you need depends on what you do with Revit. Find your role below, install pyRevit, and follow the links for that role.

| Role | You | Start with |
| --- | --- | --- |
| [Architect](#architect) | Produce drawings, sheets and schedules | Drawing set tools |
| [MEP and structural](#mep-and-structural) | Model building systems or structure | General tools and extensions |
| [BIM manager](#bim-manager) | Keep models clean and standardised | Project tools |
| [Power user](#power-user) | Automate your own clicks | Your first command |
| [Extension developer](#extension-developer) | Maintain tools for a whole office | Build Extensions |
| [IT admin](#it-admin) | Roll pyRevit out to many machines | Deploy for Teams |
| [Agent user](#agent-user) | Let a coding agent work on the open model | Agent runtime |

You can belong to more than one role. Every role starts with [Install pyRevit](install.md).

## Architect

You produce plans, sheets, schedules and revisions, and want less repetitive clicking. The **Drawing set** and **Modify** panels of the pyRevit tab are built for this.

Tools to know:

- [Batch Sheet Maker](../tools/batch-sheet-maker.md): create many sheets or placeholders from a typed list.
- [Print Sheets](../tools/print-sheets.md): print or export a set of sheets.
- [Keynotes](../tools/keynotes.md): manage the keynote file and place keynotes.
- [Patterns](../tools/patterns.md): create and rescale fill patterns with Make Pattern.
- [Renumber](../tools/renumber.md): number elements in the order you pick them.
- [Overkill](../tools/overkill.md): delete lines that other lines cover.
- [SectionBox Navigator](../tools/section-box-navigator.md): adjust the section box of a 3D view.
- **Revision** pulldown in the **Drawing set** panel: create revised sheet sets, generate a revision report, and find revision clouds and sheets by revision.

First steps:

1. [Install pyRevit](install.md) and open a project.
2. In the **Drawing set** panel, open **Sheets**, then **Batch Sheet Maker**, and create a few placeholder sheets.
3. Open **Print Sheets** in the **Drawing set** panel to see how a set of sheets is printed.

Next: [BIM manager](#bim-manager) for tools that check the model before issue.

## MEP and structural

pyRevit does not ship tools for a single discipline. The general tools work in any model, and extensions add discipline tools.

Tools to know:

- **Selection** panel: pick and filter elements, and keep selections with [Selection Memory](../tools/selection-memory.md).
- **Export Schedules To CSV** in the **Schedules** pulldown of the **Drawing set** panel.
- [Wipe](../tools/wipe.md): remove unused or unwanted content from a model.
- [Install extensions](install-extensions.md): add tools published by others, including extensions for MEP work.
- [Build Extensions](../build-extensions/index.md): write the buttons your workflow needs.

First steps:

1. [Install pyRevit](install.md).
2. Open the **Extensions** tool in the **pyRevit** panel and look for an extension that matches your discipline ([Install extensions](install-extensions.md)).
3. If nothing fits, follow [Your first command](../build-extensions/tutorials/first-command.md).

Next: [Power user](#power-user).

## BIM manager

You keep models consistent and want to check them before they leave the office. The **Project** panel collects the tools for this.

Tools to know:

- [Preflight Checks](../tools/preflight-checks.md): run checks on the model, built-in or your own.
- [Wipe](../tools/wipe.md), including Deep Purge: delete unused content.
- [Get RVT Info](../tools/get-rvt-info.md): read the Revit version and project information from a file.
- **Export Parameters to Excel** and **Import Parameters from Excel** in the **Edit** pulldown of the **Modify** panel: edit parameter values in bulk.
- **Diagnose Invisibility** in the **Inspect** pulldown of the **Analysis** panel: find out why an element does not show in a view.
- [Deploy for Teams](../teams/index.md): give the whole team the same pyRevit.

First steps:

1. [Install pyRevit](install.md) and open a project.
2. In the **Project** panel, click **Preflight Checks**, pick a check and read the result.
3. Read [Deploy for Teams](../teams/index.md) to roll the same setup out to your team.

Next: [IT admin](#it-admin).

## Power user

You repeat the same steps in Revit and want a button for them. A folder with a script becomes a button, with no build step.

Tools to know:

- [Your first command](../build-extensions/tutorials/first-command.md): script to ribbon button.
- [Command bundles](../build-extensions/bundles/command-bundles.md): the folder layout of a button.
- [Output](../build-extensions/scripting/output.md): show results in the output window.
- [Input and forms](../build-extensions/scripting/input-and-forms.md): ask the user for input.
- [Interactive Python shell](../python-shell.md): try code against the open model.

First steps:

1. [Install pyRevit](install.md).
2. Follow [Your first command](../build-extensions/tutorials/first-command.md) to get a button in your own tab.
3. Change the script and reload pyRevit to see the effect.

Next: [Extension developer](#extension-developer) when the buttons are shared with colleagues.

## Extension developer

You maintain tools for an office or the community, with a repository, versions and several users.

Tools to know:

- [Extension structure](../build-extensions/extensions/structure.md) and [metadata](../build-extensions/extensions/metadata.md).
- [lib and bin](../build-extensions/bundles/lib-and-bin.md): share code between buttons.
- [Hooks](../build-extensions/extensions/hooks.md) and [checks](../build-extensions/extensions/checks.md).
- [Share your extension](../custom_extension.md) and [Distribute extensions](../teams/extensions.md).
- [pyRevit CLI](../cli/index.md) and the [Python API reference](../reference/pyrevit/index.md).

First steps:

1. Read [How pyRevit works](../build-extensions/how-pyrevit-works.md).
2. Create an extension folder following [Extension structure](../build-extensions/extensions/structure.md).
3. Publish it with [Share your extension](../custom_extension.md).

Next: [IT admin](#it-admin) for deploying it to a team.

## IT admin

You install and update software for many users and decide what is allowed. You usually do not use Revit yourself.

Tools to know:

- [Distribution model](../teams/distribution-model.md) and [Installers](../installers.md).
- [Team deployment guide](../teams/deployment-guide.md).
- [Configuration file](../teams/configuration-file.md): settings every user receives.
- [Update and maintain](../teams/updating.md).
- [Telemetry](../teams/telemetry.md): record how pyRevit is used in your office.
- [Troubleshooting](../teams/troubleshooting.md).

First steps:

1. Read the [Distribution model](../teams/distribution-model.md).
2. Pick an installer in [Installers](../installers.md).
3. Follow the [Team deployment guide](../teams/deployment-guide.md).

Next: [Agent user](#agent-user), since the agent runtime has settings an admin may want to control.

## Agent user

You want a coding agent such as Claude Code, Codex, Cursor, VS Code, OpenCode or GitHub Copilot to read or change the open Revit model. The [agent runtime](../agents/index.md) connects the agent to Revit and by default asks you to approve each change.

Typical uses:

- Ask questions about the model, or have the agent change it, with each change confirmed in Revit.
- Have the agent write and test an extension. See [Build Extensions](../build-extensions/index.md).
- Allow or restrict the agent runtime for a team. See the [configuration](../agents/configuration.md), the [admin lock](../teams/agent-admin-lock.md) and the [Configuration file](../teams/configuration-file.md).

First steps:

1. Read the privacy warning on the [Agents (MCP)](../agents/index.md) page: what the agent reads is sent to its model provider.
2. Follow [Get started](../agents/get-started.md) to enable the agent runtime and register your client.
3. Ask the agent a question about the open model, and approve or discard any change it proposes.

Next: [Extension developer](#extension-developer).
