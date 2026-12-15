# Batch Sheet Maker

**Batch Sheet Maker** creates many sheets or placeholder sheets from a typed list. It is in the **Sheets** pulldown of the **Drawing set** panel of the pyRevit tab.

![Batch Sheet Maker window with two sheet lines and a Drawn By value](../assets/tools/batch-sheet-maker/batch-sheet-maker-window.png)

1. Type one sheet per line: the sheet number, a Tab, then the sheet name.
2. Optionally, set a value for one or more sheet parameters. They apply to every sheet in the batch.
3. Choose **Create Sheets** or **Create Placeholders**, then click **Create**.
4. With **Create Sheets**, pick a title block in the **Select Titleblock** window. Choose **No Title Block** for sheets without one. Placeholders have no title block, so Revit does not ask for one.

<video controls muted playsinline preload="metadata" width="100%">
  <source src="../../assets/tools/batch-sheet-maker/batch-sheet-maker.mp4" type="video/mp4">
  <a href="../../assets/tools/batch-sheet-maker/batch-sheet-maker.mp4">Recording of the steps above</a>
</video>

## Sheet numbers

One line can describe several sheets that share a name. The window shows both forms:

| Form | Example | Creates |
| --- | --- | --- |
| Range | `S901--S903` or `S901::S903` | S901, S902, S903 |
| List | `S904,S905` or `S904;S905` | S904, S905 |

Every sheet of a range or list gets the name on that line.

## Sheet parameters

The **Sheet Parameters** list holds the text parameters of a sheet that can be written, except the sheet number and name. Typing a value in a row ticks it, and only ticked rows are set.

![Select Titleblock window](../assets/tools/batch-sheet-maker/select-titleblock.png)

## Undo

The whole batch is one undo step. Revit's undo list shows **Batch Create Sheets** or **Batch Create Placeholders**.
