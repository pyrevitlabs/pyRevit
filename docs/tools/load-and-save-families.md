# Load and Save Families

Three buttons move families between a model and a folder of `.rfa` files:

- **Save Families** writes families of the model to a folder.
- **Load Families** loads families from a folder and its subfolders.
- **Load More Types** loads the missing types of one family from the file it came from.

You find them in the **Family** pulldown on the ***Project*** panel of the pyRevit tab.

## Save Families

**Save Families** works in a project. It saves each family under its family name, as `<family name>.rfa`.

1. The list shows every editable family of the model as `Category: Family`. In-place families and families that cannot be edited are not listed. Type in the filter box to narrow the list, check the families to save and click **Save**.

    ![Family list of Save Families](../assets/tools/load-and-save-families/save-families-picker.png)

2. Pick the folder to save to.
3. Choose what happens when a file with the same name is already in the folder: **Skip Existing Families** leaves the file alone, **Overwrite Existing Families** replaces it. When Revit overwrites a family file, it keeps the previous file as a backup, such as `Door Tag.0001.rfa`.

    ![Option for existing files](../assets/tools/load-and-save-families/save-families-existing-option.png)

4. Choose how to organize the files: **Save to a single folder**, or **Create subfolders by category**, which puts each family in a subfolder named after its category.

    ![Option for subfolders](../assets/tools/load-and-save-families/save-families-folder-option.png)

A progress bar counts the families. Cancel it to stop after the current family; the families saved until then stay saved and are listed.

The output window shows the folder and a table with one row per family: its category, the file path relative to the folder, and the result, which is **Saved**, **Overwritten**, **Skipped, file exists** or **Failed** with the reason Revit gave.

![Saved families table](../assets/tools/load-and-save-families/save-families-report.png)

Cancelling one of the prompts ends the tool without saving anything.

## Load Families

**Load Families** works in a project and in a family. The name of a loaded family is the file name without `.rfa`.

1. Pick the folder that holds the families. The tool searches it and all its subfolders.
2. The list shows the `.rfa` files with their path relative to that folder, the top folder first. Revit backup files, such as `Door Tag.0001.rfa`, are not listed. Check the families to load and click **Load Families**. If the folder has no `.rfa` files, the tool says so and stops.

    ![File list of Load Families](../assets/tools/load-and-save-families/load-families-picker.png)

3. If some of the checked families are already in the document, the tool says how many and asks what to do with them. **Skip Them** leaves those families as they are. **Overwrite Them** loads them again from the file, which replaces the family and the parameter values of its types with the ones in the file. Without a family that is already loaded, this question does not appear.

    ![Option for families that are already loaded](../assets/tools/load-and-save-families/load-families-existing-option.png)

4. Choose **Load All Types Per Family**, or **Ask Which Types To Load Per Family**.

    ![Loading option](../assets/tools/load-and-save-families/load-families-types-option.png)

    With **Ask Which Types To Load Per Family**, a list of types opens for each family that has more than one type, titled with the family name. Types with numbers in their names are sorted by those numbers. Check the types and click **Load type(s)**. Closing the list without a type leaves that family out.

    ![Type list of one family](../assets/tools/load-and-save-families/load-families-type-picker.png)

A progress bar counts the families. Cancel it to stop after the current family; the families loaded until then stay loaded. Each family is loaded in its own transaction, so **Undo** takes back one family at a time.

When everything loads as asked, the output window stays closed. Otherwise it lists the families in up to three tables, each with the family name and file path:

- **Families that were overwritten**
- **Families that were already loaded and skipped**
- **Families that were not loaded**: Revit refused the file, or no type was picked for it.

## Load More Types

**Load More Types** works in a project. Select an instance of a loadable family in a view, or one of its types in the Project Browser, then click the button.

The tool reads the path of the file the family was loaded from, and lists the types of that file that are not in the model. Check the types and click **Load**. Types that are already in the model are not offered and are not changed.

![Types missing from the model](../assets/tools/load-and-save-families/load-more-types-picker.png)

The tool stops with a message when:

- the selection is a system family, such as a wall or a floor, which has no family file;
- the file the family was loaded from is no longer at its path, or the family has no stored path;
- every type of the file is already in the model.

!!! note "Family left open"

    **Load More Types** opens the family in the background to read its file path and does not close it. The family stays open as a document without a window.
