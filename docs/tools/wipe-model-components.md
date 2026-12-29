# Wipe Model Components

**Wipe Model Components** deletes whole kinds of elements from a project in one go: views by type, sheets, schedules, groups, links, rooms, materials, patterns, filters, the elements on a workset and more. Use it to strip a model before you hand it to a consultant, or to clean up a model built from an old template.

The button is in the ***Wipe*** pulldown of the ***Project*** panel on the pyRevit tab. It works in project documents only and stays disabled in families.

!!! warning "Work on a copy"

    The tool deletes a lot of elements at once. Run it on a detached or saved copy of the model and check the result before you save.

## Picking the options

The **Wipe Options** window lists every option, sorted by name. Check the options you want, or type in the search field to filter the list, then click **Wipe Model**. Closing the window without clicking **Wipe Model** changes nothing.

![Wipe Options window](../assets/tools/wipe-model-components/wipe-options.png)

The options run in a fixed order, not in the order of the list: the options for constraints, external links, rooms, areas and views run first, then the others. For example, **Remove All Empty Elevation Markers** also removes the markers that the view options leave empty.

## The options

### Views

| Option | What it removes |
|---|---|
| **Remove All Views (of any kind, except open views)** | Every view, schedule and legend. |
| **Remove All Views (*type* only)** | The views of one type: floor plans, reflected ceiling plans, engineering plans, area plans, 3D views, drafting views, sections, detail views or elevations. |
| **Remove All Unreferenced Views (*type* only)** | The views of one type that no sheet reference or reference viewer points to. |
| **Remove All Unsheeted Views (*type* only)** | The views of one type that are not placed on a sheet, either directly or through one of their dependent views. |
| **Remove All Views (Schedules only)** | The schedules, except keynote legends. |
| **Remove All Views (Legends only)** | The legends and the keynote legends. |
| **Remove All View Templates** | The view templates. |
| **Remove All Sheets (except open sheets)** | The sheets. |

The view options always keep the views that are open in Revit, view templates, the project browser, the default `{3D}` view and views whose name contains `<`. The legend option removes keynote legends even when they are open.

### Annotation and datum elements

| Option | What it removes |
|---|---|
| **Remove All Constraints** | Every dimension constraint (locks and equality constraints). |
| **Remove All View-Specific Constraints** | The constraints that belong to one view. |
| **Remove All Empty Elevation Markers** | The elevation markers without any elevation view. |
| **Remove All Reference Planes** | Every reference plane. |
| **Remove All Reference Planes (Unnamed Only)** | The reference planes without a name. |
| **Remove All Scope Boxes** | The scope boxes. |

### Model content

| Option | What it removes |
|---|---|
| **Remove (and Explode) All Groups** | Ungroups every group, then removes the model and detail group types. The members of the groups stay in the model. |
| **Remove All External Links** | The linked Revit models and CAD files, with their instances. CAD imports stay. |
| **Remove All Rooms** | The rooms. |
| **Remove All Areas** | The areas. |
| **Remove All Room Separation Lines** | The room separation lines. |
| **Remove All Area Separation Lines** | The area boundary lines. |
| **Remove All Elements on Workset "*name*"** | Every element on the workset. One option per user workset appears in workshared models. |

### Styles and settings

| Option | What it removes |
|---|---|
| **Remove All Materials** | Every material except those whose name contains `poche`. |
| **Remove All Materials (only Render Materials)** | The materials whose name starts with `Render Material`. |
| **Remove All Imported Line Patterns** | The line patterns whose name starts with `import`, in any letter case. |
| **Remove All Patterns (Model)** | The model fill patterns. |
| **Remove All Patterns (Drafting)** | The drafting fill patterns. Revit keeps `<Solid fill>`. |
| **Remove All Filters** | The view filters and the saved selections. |
| **Call Revit "Purge Unused" after completion** | Nothing. Revit opens its **Purge Unused** window once the other options have finished. |

The two materials options and **Remove All Imported Line Patterns** match by name, and templates in other languages name these things differently. Before one of them deletes anything, a list shows the matched names with every entry checked. Uncheck what you want to keep, then click **Delete Checked**. Closing the list skips the option.

## The report

The output window lists every option you checked, under its name, with one of these results:

- **Removed *n* of *m* elements.** Revit removed *n* of the *m* elements the option found.
- **Nothing to remove.** The option found nothing.
- **Skipped, nothing was removed.** You closed the list of matched names, or unchecked every entry.
- **Revit rolled this option back, nothing was removed.** See [Revit warnings and errors](#revit-warnings-and-errors).

When Revit refuses to delete some elements, a table **Elements Revit could not remove** follows, with one row per error message. Click the count in the **Elements** column to select those elements.

![Report in the output window](../assets/tools/wipe-model-components/wipe-report.png)

If an option fails with an error, the report shows the error under that option, and the other options still run.

## Revit warnings and errors

Each option runs in its own transaction, so Revit may show its warning or error dialog after an option, for example when a deleted reference plane hosts other elements. Click **OK** on a warning to keep the result. Click **Cancel** on an error to roll that one option back; the report then says that nothing was removed, and the next option runs.

## Undo

The whole wipe is one entry in Revit's undo list, named **Wipe Model Components**. One **Undo** restores everything the options removed, with one exception: removed external links stay removed, and so do the constraints that referenced them. Reload the links by hand if you need them back.
