# Preflight Checks

**Preflight Checks** runs a model check and shows its result in the output window. It is in the **Project** panel of the pyRevit tab and is available in project documents only.

![Select Preflight Check window listing checks with their description, author and extension](../assets/tools/preflight-checks/select-check.png)

1. Click **Preflight Checks**. The window lists the available checks, each with its description, author and extension.
2. Select a check. The panel on the right shows its description. Type in the box above the list to filter it.
3. Click **Run Check**. The result opens in the output window.

<video controls muted playsinline preload="metadata" width="100%">
  <source src="../../assets/tools/preflight-checks/preflight-checks.mp4" type="video/mp4">
  <a href="../../assets/tools/preflight-checks/preflight-checks.mp4">Recording of the steps above</a>
</video>

The result of **Levels Data Lister** is a table of the levels in the model with their type, pinned status, scope box and elevation.

![Result of Levels Data Lister in the output window](../assets/tools/preflight-checks/result.png)

## Your own checks

The list is built from the `checks` folder of every loaded extension, so an extension can add its own checks. See [Checks](../build-extensions/extensions/checks.md) for how to write one.

## Set up the Audit All check

The **Audit All (Including Links)** check counts the critical warnings of the model and can add one row per audited model to a CSV file. Both come from a setup that you make once with a Shift-click on the button:

1. Shift-click **Preflight Checks**.
2. Pick the CSV file that lists the critical warnings. Its first column holds the GUID of each warning type to count. The button folder ships `critical_warnings.csv` with a starting list, and the file picker opens in that folder.
3. Answer **Export Data**:
    - **Yes**, then choose a folder: the check writes its results to `projects_data.csv` in that folder. A new file starts with a header row; later runs add a row per model and date, and skip a model that already has a row for that date.
    - **No**: the check exports nothing.

Cancelling the CSV file picker or the folder picker keeps the previous setup.

!!! note

    Run the setup before the first Audit All run. Without it the check has no list of critical warnings to compare with, and it stops with an error in the output window as soon as the model has a warning.
