---
name: revit-files
description: Use when working with Revit files, .rvt, .rte, .rfa, .rft, templates and libraries, opening documents, save, print and export limits in guarded runs, e.g. "open this model", "find the mechanical template".
---

# Revit files

## File types

| Extension | What it is | Open or create it with |
|---|---|---|
| `.rvt` | A project: the building model, its views and sheets. Also used for central and local models of a workshared project; `Name.0001.rvt` files next to it are backups. | `app.OpenDocumentFile(path)`, or `uiapp.OpenAndActivateDocument(path)` to show it to the user |
| `.rte` | A project template: the starting settings, types, views and families of a new project. | `app.NewProjectDocument(path)` |
| `.rfa` | A loadable family: doors, furniture, equipment, fixtures. | `doc.LoadFamily(path)` to load it into a project; `app.OpenDocumentFile(path)` to read it. A family opened from disk cannot be changed or saved in a guarded run. |
| `.rft` | A family template: fixes the new family's category and how it is hosted. | `app.NewFamilyDocument(path)` |

Text files often travel with them: a type catalog (`Door.txt` next to `Door.rfa`) lists the family's types, a shared parameters file defines parameters shared across families and projects (`app.SharedParametersFilename`), and a keynote file holds keynote text.

**`app.OpenDocumentFile` on a `.rte` opens the template itself, not a new project.** Its `PathName` is the template's path, and saving it would overwrite the template. For a new project, always use `app.NewProjectDocument`.

## Where templates and libraries live

Read the paths from Revit instead of guessing them:

```python
import os

family_templates = app.FamilyTemplatePath
default_project_template = app.DefaultProjectTemplate
libraries = dict(app.GetLibraryPaths())
generic_model = os.path.join(family_templates, "English", "Metric Generic Model.rft")
```

- **Family templates** sit in a language folder under `app.FamilyTemplatePath` (`English`, `English-Imperial`, ...). The name tells the category and the hosting: `Metric Generic Model.rft` is unhosted, and there are `... wall based`, `... face based`, `... ceiling based`, `... floor based`, `... line based` variants, plus templates per category (`Metric Door.rft`, `Metric Electrical Fixture wall based.rft`, `Metric Duct Elbow.rft`, ...). List the folder to see what is installed.
- **Project templates** are under `%ProgramData%\Autodesk\RVT <version>\Templates\<language>\`, for example `DefaultMetric.rte`, `Structural Analysis-DefaultMetric.rte`, `Mechanical-Default_Metric.rte`, `Plumbing-Default_Metric.rte`, `Electrical-Default_Metric.rte`, `Default-Multi-Discipline_Metric.rte`. `app.DefaultProjectTemplate` is the one the user's Revit starts new projects from.
- **Family libraries:** `app.GetLibraryPaths()`. Recent Revit versions install only part of the library and download the rest on demand, so a family may simply not be on disk. Say so instead of substituting a different category.

## Saving: what a run can and can't do

- **Guarded runs cannot save documents.** The host blocks `Save` and `SaveAs` for documents that were open, created, or opened from disk during a run. Documents a modify run creates or opens stay open in the agent session when the run is committed or changes nothing, and close without saving when the session ends; after a query, a dry run, or a failed or discarded run, the host closes them without saving. Use a run to inspect or prepare a document, then have the user save it in Revit after the run.
- **The document that was open when the run started can't be saved from a run.** Revit refuses with "Operation is not permitted when there is any open transaction phase started by API client", because the run holds a transaction group on it. Ask the user to save it in Revit.
- **Revit exports go to `export_dir`.** `Document.Export` and `Document.ExportImage` work in any run mode when they target the run's `export_dir`; any other target is cancelled. To use a subfolder, create it first with `os.makedirs`: Revit fails with "The folder does not exist" otherwise. Background exports (`PDFExportOptions.SetExportInBackground(True)`, Revit 2025 and later) are cancelled too, because their files arrive after the run; export synchronously. Other APIs that write files, such as `ViewSchedule.Export`, are not checked, so point them at `export_dir` yourself. The response lists the files in `exports`. An export shows the model as the script had it at that moment, and the files stay even when the run's changes are rolled back or declined, so export from the state you want the user to get.
- **Exported files are temporary.** Run records, exports included, last at least 14 days, and after that any host start or later recorded run, including one in another Revit instance, may delete them, even while this Revit session stays open. Tell the user so when you give them the paths, and offer to copy the deliverables to a folder they name: with your own file tools after the run, or by asking the user to copy them. Never write to the user's folders from the script.
- **Files written during a dry run stay on disk.** A dry run rolls back model changes, not files. That includes files from APIs the host doesn't block, such as `ViewSchedule.Export`, shared parameter file edits and `TransmissionData.WriteTransmissionData`.
- **Check cleanup outcomes.** `changes.other_documents` reports `rolled_back` only after a successful transaction-group rollback, and `discarded_on_close` only after a document opened from disk has actually closed. `rollback_incomplete` means changes remain in memory: tell the user to close that document without saving. Check `unclosed_documents` and `warnings` before reporting success.

## Creating files from templates

Pick a family template by category and hosting before creating a family. A family's hosting cannot be changed later, so a light that must sit on a ceiling needs a ceiling-based template. Project templates sit in language folders under one root, and the default template can be in a different one (`English-Imperial` while the metric templates are in `English`).

A guarded run can inspect template paths and make reversible changes to an existing document, but it cannot create a durable `.rfa` or `.rvt`: it blocks both `Save` and `SaveAs`. Call `create_family` with a `path` for the new `.rfa` (and a `template` when the default Generic Model family template isn't the category or hosting you need) or `create_project` with a `path` for the new `.rvt`. The host creates the file from the template, saves it and opens it for the user; it never overwrites a file, and the user's policy decides whether it asks first. If it can't find the default family template, the error lists what it searched: pass a `.rft` path.

## Opening a document for the user

Model tools work only in the agent session's documents, and only the user can start a session or add a document to it, in the agent panel. To work in another model, ask the user to open it in Revit and add it to the session. A session that started automatically takes in every document as it opens.

Call `open_document` with the `path` of an existing `.rvt` or `.rfa` to open it for the user and make it the active document; a file this Revit already has open is only activated. It refuses a workshared project, so ask the user to open that one in Revit with Create New Local. A file it opens joins the current session and stays open when it ends; one that was already open does not, so ask the user to add it in the agent panel. The user's policy decides whether it asks first.

A run can also open and show a file itself:

```python
try:
    uiapp.OpenAndActivateDocument(inputs["path"])
except Exception as error:
    note = str(error)
result = {"active": uiapp.ActiveUIDocument.Document.Title if uiapp.ActiveUIDocument else None}
```

- **A file a committed or unchanged modify run opens joins the session.** Its key is in the run's `opened_documents`. A file the user opens doesn't: requests that name it answer `document_not_in_session` until the user adds it to a session they started, in the agent panel. Ask them to add it, then call `get_context` for its key.
- **Called from a run while another project is open, `OpenAndActivateDocument` raises "An internal error has occurred" but still opens and activates the file.** The run's transaction group on the open project causes it. Don't treat the exception as failure: check `uiapp.ActiveUIDocument` in the result.
- **With no document open, nothing runs while sessions start in the panel**, because a session needs a document to start on: ask the user to open one, or, when the task starts from scratch, call `create_project` or `create_family` as above, or `open_document` for an existing file. Under the `ask` policy they need no session; the new document is in the session only if one was already open. Only with `[agent] session_start` set to `auto` do runs execute with `doc` and `uidoc` set to `None` and the decision `no_document`, and `OpenAndActivateDocument` returns normally there. Call `run_query` without `document` for that.
- `app.OpenDocumentFile(path)` opens a file in the background, with no window. In a query it closes when the run ends. To read it over several calls, open it in a modify run that changes nothing, then name its key from `opened_documents`. It stays open until the session ends: a later run can't close it, because runs can't close documents that were open when they started. Changing an open document outside the agent session, or a project or family you opened from a file, fails the run with `other_document_modified`, and it can't be saved.

## Before you report done

- [ ] Every file you wrote exists (`os.path.exists`), and you told the user its full path.
- [ ] No existing file was replaced without the user's agreement.
- [ ] Every document you created or opened in the background is closed: it's no longer in `app.Documents`.
- [ ] A loaded family is found in the project by name, with the types you expected.
- [ ] The document the user sees is the one they expect (`get_context`).
