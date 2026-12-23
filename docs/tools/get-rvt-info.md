# Get RVT Info

You can use this tool in pyRevit’s Project panel to read information about a Revit file (`rvt`, `rte`, `rfa`) without opening it. pyRevit looks up the build number stored in the file in its database, and names the version of Revit that saved the file. Releases that share a build number in the database cannot be told apart, and the first of them is named. A build that is not in the database is shown with the Revit year and a note that it is not listed. The build number is shown only when the recorded build has the `yyyymmdd_hhmm` form.

Here are the results for a project saved by Revit 2026.1:

```text
Created in: 2026.1 Update | Version: 26.1.0.35 | Build: 20250519_1515(x64) | Path: "C:\Program Files\Autodesk\Revit 2026" (20250519_1515(x64))
Workshared: No
Last Saved Path: C:\Projects\Sample Project.rvt
Document Id: 8a5fb8d4-d599-4e49-8607-3b7f30506c57
Open Workset Settings: LastViewed
Document Increment: 1
Project Information (Properties):
	Client Name = Owner
	Project Address = Enter address here
	Project Issue Date = Issue Date
	Project Name = Project Name
	Project Number = 0001
	Project Status = Project Status
```

A workshared model adds a `Central Model Path:` line, and a family adds its category and host category. The [`pyrevit revits fileinfo`](../cli/revits.md#file-info) command reads the same information from the command line, and from the `.rvt` files of a folder, or the types you name with `--rvt`, `--rte`, `--rfa` and `--rft`.
