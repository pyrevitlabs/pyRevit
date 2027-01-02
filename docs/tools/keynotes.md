# Keynotes

pyRevit has a built in **Keynote Manager**. It reads and edits standard Revit keynote text files. Revit and text editors can use the same file. The tool is **Manage Keynotes** in the **Drawing Set** panel of the pyRevit tab. Shift-click it to reset the window configuration and open.

## Setting Up the Keynote File

Let's create a keynote text file for this test similar to what is shown below.

```text
A0.0	SITE
A1.0	PLANS
A2.0	ROOF
A3.0	RCP
A4.0	ELEVATION
A5.0	SECTIONS
A6.0	OPENINGS
A7.0	INTERIOR
0.01	BIO SWALE	A0.0
1.01	08 0000 - OVERHEAD SECTIONAL DOOR	A1.0
2.01	07 0000 - TPO ROOFING	A2.0
3.01	09 0000 - GYPSUM CEILING	A3.0
4.01	05 0000 - GLAZED METAL RAILING	A4.0
5.01	<placeholder>	A5.0
6.01	<placeholder>	A6.0
7.01	08 0000 - STOREFRONT WINDOW SYSTEM	A7.0
```

Now create an empty test model, and launch the **Manage Keynotes** tool. When the keynote file of the model cannot be found, the tool says *Keynote file not found* and asks you to select one. Select the keynote file we just created.

### Sidecar location

Opening a standard TXT leaves its contents unchanged. **Sidecar** shows where Keynote Manager stores edit locks. The local default is under `%LOCALAPPDATA%\pyRevit\Keynotes`, in a separate folder for each source path. For example, the lock database for Keynotes.txt is Keynotes.pyrevit.

Choose **Sidecar**, then **Choose Folder**, to use a dedicated folder on a server or in Desktop Connector. The choice is saved per user and source path. Use **Use Local Default** to reset it. Ask other editors to close the file before changing locations. Changing folders leaves the previous lock database in place. Keep unrelated files with the same name in separate folders.

For manual edits, keep the tabs and encoding intact. Press **Refresh** after another editor saves. If the TXT changes during an edit, Keynote Manager stops the save. Copy your draft, cancel the edit, refresh and reapply it.

### Files with embedded metadata

Keynote Manager recognizes a TXT beginning with a `# @datastore` header and keeps using its embedded database. To switch, use **Export All** to write a separate TXT, check the exported entries, then use **Change File** to point Revit to it. Coordinate this change across projects that use the same file.

## Manage Keynotes Window

The window shows the keynote file as one tree. The top-level rows are groups (the categories of the keynote file) and the rows under them are keynotes, which can have child keynotes of their own. The status bar shows the keynote file and how many groups and keynotes it holds, and how many keynotes are used in the model.

![Keynote Manager window](../assets/tools/keynotes/keynote-manager.png)

### File toolbar

![File toolbar](../assets/tools/keynotes/keynote-manager-file-toolbar.png)

| Button | What it does |
|---|---|
| **Import** | Imports keynotes from a standard Revit keynote `.txt` file (Ctrl+I) |
| **Export All**, **Export Visible** | Writes all the keynotes, or only the listed ones, to a clean Revit keynote file |
| **Change File** | Attaches another keynote file to the project |
| **Sidecar** | Shows the edit lock location and lets you change it for a standard TXT |
| Show in Explorer | Shows the keynote file in Explorer |
| **Refresh** | Reloads the keynote file (F5) |
| **Update Model** | Reloads the keynote file in Revit, so the model shows the changes |
| Release locks | Releases the locks a closed or crashed Revit session left behind, see [Edit Locks](#edit-locks) |

### Search

The search bar filters the tree as you type. **Filters** adds a ready-made filter to the search: used or unused keynotes, locked or unlocked ones, element, material or user keynotes only, a regular expression, or a CSI MasterFormat division number. The regular expression and division filters also have an *Exclude* form.

### Editing the tree

The toolbar above the tree works on the selected rows. Most of them are also in the right-click menu.

![Tree toolbar](../assets/tools/keynotes/keynote-manager-tree-toolbar.png)

| Command | Shortcut |
|---|---|
| Expand all, Collapse all | |
| Add group (top-level category) | |
| Add keynote | Ctrl+N |
| Indent: make the keynote a child of the sibling above | Tab |
| Promote: move the keynote up one level | Shift+Tab |
| Move up, Move down | Ctrl+Up, Ctrl+Down |
| Edit | F2, or double-click the row |
| Duplicate | Ctrl+D |
| Copy, Paste here | Ctrl+C, Ctrl+V |
| Change key | |
| Change text capitalization | |
| Delete | Del |
| Find in model | |
| Place in model, see [Placing Keynotes](#placing-keynotes) | Alt+click the keynote |

Drag a row onto another one to move it under a new parent. Ctrl+click and Shift+click select several rows.

Every group and every keynote needs a unique key. When you add one, the window lists the keys that are already taken.

A group that still has keynotes, and a keynote that has child keynotes or is used in the model, cannot be deleted.

### Copying keynotes between projects

**Copy** and **Paste here** also work between two projects that use different keynote files. Before anything is written, the **Paste Keynotes** window lists every copied row with what is currently in the target file and the result: added, text replaced, already there, or locked by another user. Only the ticked rows are written. Taking a row that conflicts replaces the text of the target keynote and keeps its place in the tree.

![Paste Keynotes window](../assets/tools/keynotes/paste-keynotes.png)

### Placing Keynotes

![Keynote Manager with the Place options, a keynote and the place button marked](../assets/tools/keynotes/keynote-place-button.png)

1. Under **Place**, at the top right of the window, choose **User**, **Element** or **Material**. This sets the kind of keynote tag. It does not place anything.
2. Click a keynote in the tree.
3. Click the place button, the pin at the right end of the tree toolbar, just left of **Place**. Revit starts its keynote tool with that key.
4. Click in the view. For a **User** keynote with a leader, click the element first, then the leader point, then the tag position. With **Leader** cleared in Revit's keynote tool, there is no leader point to click.
5. Revit's keynote tool stays active, so keep clicking to place more tags with the same keynote. The new tags show **?** while you place them.
6. Press **Esc** twice to finish. Every new tag then gets the key and its text.

<video controls muted playsinline preload="metadata" width="100%">
  <source src="../../assets/tools/keynotes/keynote-place-button.mp4" type="video/mp4">
  <a href="../../assets/tools/keynotes/keynote-place-button.mp4">Recording of the steps above</a>
</video>

Alt+click on a keynote in the tree does steps 2 and 3 in one click. The window stays open while you place, so Alt+click the next keynote to place it. Double-clicking a keynote edits it and does not place it.

The right-click menu of a keynote also has **Place User Keynote**, **Place Element Keynote** and **Place Material Keynote**. They place the keynote as that kind and leave the choice under **Place** as it is.

Groups cannot be placed, so the place button stays grey while a group is selected. A keynote that another user has locked cannot be placed either.

When the window title and the status bar show **Safe Mode**, pyRevit could not give the tool a persistent engine, and the place button stays grey for every keynote. Close Keynote Manager, reload pyRevit and open it again.

When no tag seems to appear:

- The tags show **?** until you press **Esc** twice.
- When Revit's Keynoting Settings number keynotes **By Sheet**, a tag that shows the keynote number keeps showing **?** until its view is placed on a sheet.
- When keynote tags are hidden in the view, by Visibility/Graphics or a view template, Revit places them anyway and warns that none of the created elements are visible.
- When no Keynote Tag family is loaded in the project, Keynote Manager says so and places nothing. Load a Keynote Tag family first.

**Find in model** lists the places where the selected keynote is used in the pyRevit output window, one line per keynote tag. Click an element id in the list to go to that keynote. In a workshared model, the line also names the last user who edited the tag.

```text
Keynote: 2157876 | Source: User | View: Level 1
Keynote: 2157877 | Source: User | View: Level 1
```

## Working with a shared keynote file

Keynote Manager can operate in two modes:

- ***Local Network:*** in this mode, Keynote Manager is working with `.txt` keynote file that is shared between Revit users on a local network. This means that the same keynote file is being used and modified by multiple users.
- ***Autodesk cloud:*** in this mode, Keynote Manager is working with `.txt` keynote file that is hosted on BIM 360 or Autodesk Construction Cloud and is made available locally by the **Autodesk Desktop Connector**. The connector must be installed and running.

Local sidecars coordinate only sessions using the same local database. For shared edit locks, all users must select the same sidecar on a shared filesystem. The manager uses a temporary write guard beside the TXT and checks for external changes before replacing it. A text editor can still write independently. A synchronized folder can show stale copies of both files, so coordinate edits with your team.

- ***Autodesk cloud:*** Keynote Manager asks the **Autodesk Desktop Connector** to lock the keynote file when a user opens Keynote Manager. When the connector cannot sync or lock the file, the manager still opens, so check the lock on the file before a long editing session. A warning in the output window names a file that could not be locked or released.

    ![](../assets/tools/keynotes/screen-shot-2021-12-30-at-21-13-30.png)

    Verify the cloud lock before editing. A synchronized sidecar alone cannot guarantee exclusive access.

    !!! warning ""

        You can unlock the keynote file from the Autodesk web portal

## Edit Locks

Edit locks live in the sidecar for standard files and in the TXT for embedded databases. After a crash, use the release locks button in the file toolbar. Check with each listed editor before releasing a lock. The manager cannot distinguish an abandoned lock from an active one.
