# Get RVT Info

Get RVT Info reads what a Revit file stores about itself without opening it in Revit: the Revit release that saved it, worksharing, paths and the project information. Use it to find out which Revit version a file needs before you open or upgrade it.

The button is on the **pyRevit** tab, in the **Project** panel. It works with no model open.

## Read a file

1. Click **Get RVT Info**.
2. Pick a Revit model (`.rvt`), template (`.rte`), family (`.rfa`) or family template (`.rft`) file.

The output window shows the file name and a **File information** table:

| Property | Content |
|---|---|
| Created in | Revit release and build that saved the file. pyRevit looks the build up in its list of Revit builds (`pyrevit-hosts.json`). Releases that share a build number in the list cannot be told apart, and the first of them is named. A build missing from the list is shown with the release year and a note that it is not listed. The build number is shown only when the recorded build has the `yyyymmdd_hhmm` form. |
| Workshared | Whether the file uses worksharing. |
| Central model path | Path of the central model. Only for workshared files. |
| Last saved path | Where the file was last saved. |
| Document ID | Unique ID of the document. |
| Open workset settings | Which worksets Revit opens by default. |
| Document increment | Save counter of the document. |
| Family category, Host category | Category of the family and of its host. Only for families. |

A **Project information** table follows with the project information parameters stored in the file, such as project name, number and client. Families have none.

![Get RVT Info output for a project file](../assets/tools/get-rvt-info/get-rvt-info-output.png)

A file that is not a Revit file, or that cannot be read, gives a message instead of a report.

The [`pyrevit revits fileinfo`](../cli/revits.md#file-info) command reads the same information from the command line, and from the `.rvt` files of a folder, or the types you name with `--rvt`, `--rte`, `--rfa` and `--rft`.
