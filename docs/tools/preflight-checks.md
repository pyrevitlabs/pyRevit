# Preflight Checks

Preflight Checks runs quality checks on the active model before you publish, hand over or archive it. Each check writes a report to the pyRevit output window. pyRevit ships a set of checks, and any installed extension can add its own (see [Checks](../build-extensions/extensions/checks.md)).

The button is on the **pyRevit** tab, in the **Project** panel. It is available in project documents only.

## Run a check

1. Click **Preflight Checks**.
2. In **Select Preflight Check**, pick one check from the list. Each entry shows the check name and a one-line summary on the left, and the author and the extension that provides it on the right. The panel to the right of the list shows the full description of the selected check. Type in the box above the list to filter it.
3. Click **Run Check**.

![Select Preflight Check window](../assets/tools/preflight-checks/select-preflight-check.png)

The check runs on the active model and prints its report in the output window. Close the window without clicking **Run Check** to run nothing.

![Report of a check in the output window](../assets/tools/preflight-checks/check-report.png)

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
