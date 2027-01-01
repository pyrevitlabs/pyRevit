# Update pyRevit

!!! warning ""

    If pyRevit has been deployed in your environment by an admin, consult with them on how to keep pyRevit updated. Most probably they have an update procedure.

- To keep pyRevit updated, download the new installers and install the new pyRevit version. Close Revit and AI clients that use pyRevit first, see [Update pyRevit](../installers.md#update-pyrevit).
- To update the installed extensions, use the **Update** tool in the **pyRevit** panel

pyRevit will pull the new updates from the remote Git repositories of the installed extensions and will reload automatically. A list of updated packages (📩) is reported if you have the reporting active. If an extension can't be updated until you do something about it, such as a [shallow clone](../cli/extensions.md#updating-extensions), a message says what to do.

!!! note ""

    An administrator can remove the **Update** tool from the interface. See [Configuration file](../teams/configuration-file.md).

#### For Developers

If you are a pyRevit developer, see [pyRevit CLI](../cli/index.md) for the command-line utility that helps you manage the pyRevit environment and clones.
