# Revit installs and file info

The syntax of the commands on this page is in the command reference, under [`revits`](reference.md#revits).

List installed or running Revits:

```powershell
$ pyrevit revits --installed        # list installed revits
==> Installed Revits
2026.1 Update | Version: 26.1.0.35 | Build: 20250519_1515(x64) | Language: 1033 | Path: "C:\Program Files\Autodesk\Revit 2026\"
2024.1.1 Update | Version: 24.1.10.25 | Build: 20230830_0315(x64) | Language: 1033 | Path: "C:\Program Files\Autodesk\Revit 2024\"

$ pyrevit revits                    # list running revits
==> Running Revit Instances
PID: 8924 | 2026.1 Update | Version: 26.1.0.35 | Build: 20250519_1515(x64) | Language: 1033 | Path: "C:\Program Files\Autodesk\Revit 2026"
```

`pyrevit revits --supported` lists the Revit builds pyRevit knows, from its `pyrevit-hosts.json` database.

Close all or specific running Revit:

```powershell
$ pyrevit revits killall 2026   # close all Revit 2026s
```

!!! warning ""

    `killall` ends the Revit processes without giving users a chance to save.

#### File info

`fileinfo` prints information about a Revit file without opening it in Revit. pyRevit looks up the build number stored in the file in its `pyrevit-hosts.json` database to name the Revit version that saved it. Releases that share a build number in the database cannot be told apart, and the first of them is named:

```powershell
$ pyrevit revits fileinfo "C:\Projects\Sample Project.rvt"
Created in: 2026.1 Update 20250519_1515(x64)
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

A build that is not in the database is printed as recorded in the file, such as `Created in: Autodesk Revit 2026 (build 20250103_1515(x64), not listed in pyrevit-hosts.json)`. The sample files and templates that come with Revit are often saved by such builds. A workshared model adds a `Central Model Path:` line, and a family adds its category:

```text
Model is a Revit Family!
Category Name: Generic Models
Host Category Name:
```

The project information comes from the `ProjectInformation` stream of the file, a zip archive with an XML file that pyRevit parses. Line breaks in a value are printed as `\r\n`:

```powershell
$ pyrevit revits fileinfo "C:\Program Files\Autodesk\Revit 2026\Samples\Snowdon Towers Sample Electrical.rvt"
Created in: Autodesk Revit 2026 (build 20250103_1515(x64), not listed in pyrevit-hosts.json)
Workshared: No
Last Saved Path: C:\Program Files\Autodesk\Revit Preview Release\Samples\Snowdon Towers Sample Electrical.rvt
Document Id: 6ec923be-fece-4309-ace9-8a14c4e05e4a
Open Workset Settings: LastViewed
Document Increment: 42
Project Information (Properties):
	Building Name = Snowdon Towers
	Client Name = Autodesk
	Organization Name = Brownsville, PA
	Project Address = 43 Market ST\r\nBrownsville, PA 15417
	Project Issue Date = 6/1/2023
	Project Name = Snowdon Towers
	Project Number = 7765328-33-E
	Project Status = Design Development
```

The [Get RVT Info](../tools/get-rvt-info.md) button in the pyRevit tab shows the same information inside Revit. Its file picker offers `.rvt`, `.rte` and `.rfa` files, so use the command for `.rft` files.

You can also provide a directory path instead of a single file, and the cli tool will look for all Revit files in that directory and its subdirectories, and print the results. It looks for `.rvt` files, unless you name the types with `--rvt`, `--rte`, `--rfa` and `--rft`. Use the `--csv` option and provide a file path so all this info is exported to a data file instead. You can use this pyrevit cli feature to periodically collect version information about your Revit files.

```powershell
$ pyrevit revits fileinfo "C:\Program Files\Autodesk\Revit 2026\Samples" --csv="C:\Reports\fileinfo.csv"
```

The CSV file has one row per file:

```text
filepath,productname,buildnumber,isworkshared,centralmodelpath,lastsavedpath,uniqueid,projectinfo,error
"C:\Program Files\Autodesk\Revit 2026\Samples\Snowdon Towers Sample Electrical.rvt","Autodesk Revit 2026","20250103_1515","False","","C:\Program Files\Autodesk\Revit Preview Release\Samples\Snowdon Towers Sample Electrical.rvt","6ec923be-fece-4309-ace9-8a14c4e05e4a","{""Building Name"":""Snowdon Towers"",""Client Name"":""Autodesk"",""Organization Name"":""Brownsville, PA"",""Project Address"":""43 Market ST\r\nBrownsville, PA 15417"",""Project Issue Date"":""6/1/2023"",""Project Name"":""Snowdon Towers"",""Project Number"":""7765328-33-E"",""Project Status"":""Design Development""}",
```

The project information is written as a JSON object in the `projectinfo` field. When parsing the csv file in your own code, you can pass this value to a json loader from string (e.g. `json.loads` in python) and get the json data object as result:

```json
{
    "Building Name": "Snowdon Towers",
    "Client Name": "Autodesk",
    "Organization Name": "Brownsville, PA",
    "Project Address": "43 Market ST\r\nBrownsville, PA 15417",
    "Project Issue Date": "6/1/2023",
    "Project Name": "Snowdon Towers",
    "Project Number": "7765328-33-E",
    "Project Status": "Design Development"
}
```

A file in the directory that could not be read gets a row with only its path, and the reason in the `error` field.
