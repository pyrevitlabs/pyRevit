# Preflight Checks

**Preflight Checks** runs a model check and shows its result in the output window. It is in the **Project** panel of the pyRevit tab.

![Select Preflight Check window listing checks with their description, author and extension](../assets/tools/preflight-checks/select-check.png)

1. Click **Preflight Checks**. The window lists the available checks, each with its description, author and extension.
2. Select a check. The panel on the right shows its description.
3. Click **Run Check**. The result opens in the output window.

<video controls muted playsinline preload="metadata" width="100%">
  <source src="../../assets/tools/preflight-checks/preflight-checks.mp4" type="video/mp4">
  <a href="../../assets/tools/preflight-checks/preflight-checks.mp4">Recording of the steps above</a>
</video>

The result of **Levels Data Lister** is a table of the levels in the model with their type, pinned status, scope box and elevation.

![Result of Levels Data Lister in the output window](../assets/tools/preflight-checks/result.png)

## Your own checks

The list is built from the `checks` folder of every loaded extension, so an extension can add its own checks. See [Checks](../build-extensions/extensions/checks.md) for how to write one.
