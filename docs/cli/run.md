# Run scripts on models

You can run a python script in any of the installed Revit versions from the command prompt. The syntax is in the command reference, under [`run`](reference.md#run).

```powershell
$ pyrevit run "C:\myscript.py" --inputs='{"level": "Level 1"}'

# the execution environment and the output of the script are printed after completion
==> Execution Environment
Execution Id: "75a32a23-54b6-450f-a265-12d611970eda"
Product: 2026.1 Update | Version: 26.1.0.35 | Build: 20250519_1515(x64) | Language: 1033 | Path: "C:\Program Files\Autodesk\Revit 2026\"
Clone: dev | Branch: "develop" | Version: "7.2.0.26332+1140" | Path: "C:\pyRevit\dev"
Engine: DEFAULT (netcore) | Kernel: IronPython 2 | Version: 2712 | Runtime: True | Path: "C:\pyRevit\dev\bin\netcore\engines\IPY2712PR\pyRevitLoader.dll" | Desc: "Custom pyRevit IronPython 2 Engine"
Script: "C:\myscript.py"
Working Directory: "C:\Users\<user>\AppData\Local\Temp\75a32a23-54b6-450f-a265-12d611970eda"
Journal File: "C:\Users\<user>\AppData\Local\Temp\75a32a23-54b6-450f-a265-12d611970eda\PyRevitRunner_75a32a23-54b6-450f-a265-12d611970eda.txt"
Manifest File: "C:\Users\<user>\AppData\Local\Temp\75a32a23-54b6-450f-a265-12d611970eda\PyRevitRunner.addin"
Log File: "C:\Users\<user>\AppData\Local\Temp\75a32a23-54b6-450f-a265-12d611970eda\PyRevitRunner_75a32a23-54b6-450f-a265-12d611970eda.log"
==> Execution Log
2026
{"level":"Level 1"}
```

The script above prints `HOST_APP.version` and `__inputs__`. `--inputs` passes a JSON object to the script, which reads it as JSON text from `__inputs__`; `--inputs-file` reads the object from a file instead. Windows PowerShell 5.1 and PowerShell before 7.3 drop the double quotes inside an argument passed to a command, so use `--inputs-file` there.

The command exits with a non-zero code and prints the reason when the script raises an error, or when Revit closes before the script starts or finishes. In an IronPython script, `script.exit()` and `sys.exit()` end the run successfully, also when `sys.exit()` is given a non-zero code.

A `#! python3` script runs on the [Active CPython Engine](../get-started/configure.md) when the clone has it, and on the newest CPython engine of the clone otherwise.

- `--purge`: Runner creates a temporary directory under `%TEMP%` for this execution. Specifying this option, will clear the temporary files after completion. This is helpful when running a script over many files. The output of the script is still printed, after `Execution env is successfully purged.`; the log file itself is deleted with the directory.

If `--revit` option is not specified, the run command will use the newest installed version of Revit to run the command. You can however specify the version of Revit e.g. `--revit=2026`

Without `--clone`, pyRevit uses the clone and engine version that is attached to Revit, to run the script; So make sure that pyRevit is already attached to the Revit version you are intending to use.
If it is not attached to that Revit version, the command prints an error and exits with a non-zero exit code without running the script.

- `--clone=<clone_name_or_path>`: Run on another clone instead, given as the name of a registered clone or the path of a clone. The run uses that clone's default engine and its `pyRevitRunner.dll`, and neither reads nor changes the attachment, so pyRevit does not have to be attached to the Revit version. This is the way to try a runner or loader change from a git worktree. The run also writes a `pyRevit.addin` for that clone into its working directory (printed as `Loader Manifest File:`). It has the standard add-in id, so Revit loads that clone's loader and runner and does not load the attached clone of that Revit version. The run also names that manifest in the environment of the Revit it starts, as `pyrevit launch` does, so the code running in Revit, such as the agent host, reports that clone as the attached one. The shared config is not changed.
- `--import=<import_path>`: Copy the content of this folder into the run's working directory. The folder must not contain another pyRevit add-in manifest: a differently named `.addin` with the standard pyRevit add-in id is copied next to the generated manifests and can bring the attached clone's loader back.

All the pyrevit modules are accessible inside the script, and `clr.AddReference` finds the pyRevit assemblies by name.

#### Add-ins in a run session

The Revit that `run` starts reads add-in manifests from the run's working directory, not from the `Addins` folders under `%APPDATA%` and `%PROGRAMDATA%`, so the add-ins installed there are not loaded. Add-ins that ship with Revit still load. To load another add-in in a run, put its `.addin` manifest, with the files it names by relative path, in a folder and pass that folder as `--import`.

!!! warning "Unattended runs and the agent host"

    With the [agent host](../agents/configuration.md) enabled and `session_start` or `recording_start` set to `auto`, pyRevit asks you to confirm `auto` each time Revit starts. The runner journal can't answer that prompt, so the run waits until someone does. Before unattended runs, set both to `user` with `pyrevit configs agent sessionstart user` and `pyrevit configs agent recordingstart user`, or turn the host off with `pyrevit configs agent disable`. These commands change the config the CLI uses. If the attached clone reads a different one, set the values in that file instead; see [Which file pyRevit uses](../teams/configuration-file.md#which-file-pyrevit-uses).

Instead of a script path, you can give the name of a run command, a `<name>_command.py` script that an extension provides in its `commands` folder. `pyrevit run commands` lists them per clone:

```powershell
$ pyrevit run commands
==> Commands in Clone "dev"
list_views | "C:\pyRevit\dev\extensions\pyRevitDevTools.extension\commands\list_views_command.py"
$ pyrevit run list_views --revit=2026
```

#### Running a Script on Revit Models

You can also specify a single or multiple models to `pyrevit run` command. If a model is specified, the run command selects a version of Revit that is used to create that model by default. As the previous example, you can still manually specify which version of Revit to use. Be aware that Revit will fail if the model version is newer, or needs to upgrade the model if it is an older version.

```powershell
$ pyrevit run "C:\myscript.py" "C:\Model1.rvt"
$ pyrevit run "C:\myscript.py" --models="C:\All-My-Models.txt" --revit=2026

# target models will be listed at the end of env report
==> Target Models
C:\Models\Project_A.rvt
C:\Models\Project_B.rvt
```

- `<model_file>`: Path to a Revit model file.
- `--models=<model_list_file>`: Path to a text file listing multiple models, one per line. `--revit` is required with it.

**Important Note:**

**The run command does not attempt to open the model in Revit.** Opening a model is a complex process and has many configurations e.g. Opening central or detached, Workset configurations, etc. The run command uses a simple journal file to bootstrap Revit and avoids using complex journal structures to provide configurations on opening models since journals are heavily GUI based and could easily break in the future. Revit API provides ample functionality on opening models. It’s best practice to open the model inside your script.

The execution environment provides the global variable `__models__` set to a list of model file paths. Your script can read the models from this variable and attempt at opening each.

```python
from pyrevit import HOST_APP

# __models__ is set to a list of model file paths
# __models__ = ['C:\model1.rvt']
for model in __models__:
    uidoc = HOST_APP.uiapp.OpenAndActivateDocument(model)
    doc = uidoc.Document
    # do something here with the document
```

The developer is assumed to understand the complexity and memory needs of the target models. Hence the run command does not provide any functionality to run multiple Revit instances on a single machine since it has very limited information about the resource needs of the target models.

The pyrevit run is intended to provide a simple interface for execution of python scripts on Revit model(s) from command line. You can write your own python or PowerShell scripts that processes the list of your models, understands their resource needs and the available resources of the host machine, and starts one or many `pyrevit run` instances to execute the scripts on the models.
