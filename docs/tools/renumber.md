# Renumber

**Renumber** numbers elements in the order you click them. It is in the **Modify** panel of the pyRevit tab.

![Picker with the element types Rooms, Spaces, Doors, Doors by Rooms, Walls, Windows, Parking, Levels and Grids](../assets/tools/renumber/pick-category.png)

**Doors by Rooms** has its own prompts: you pick a door, and also a room when the door does not have exactly one room on its from or to side. The door is numbered from the room, and another door that holds that number moves to the next free number, whichever duplicate mode Shift-click selects. The steps below describe the other element types.

1. Click **Renumber**, then choose the element type in the picker.
2. Enter the number to start with.
3. Click the elements in the order they should be numbered. The first click gets the start number, and each following click gets the next number. If another element already holds a number that is assigned, that element moves to the next free number, so elements you did not click can change number. Shift-click **Renumber** to choose Alert or Skip instead of this default.
4. Press **Esc** to finish.

![The start number window with 11 entered](../assets/tools/renumber/start-number.png)

<video controls muted playsinline preload="metadata" width="100%">
  <source src="../../assets/tools/renumber/renumber.mp4" type="video/mp4">
  <a href="../../assets/tools/renumber/renumber.mp4">Recording of the steps above</a>
</video>

In the recording, grids 9, 8 and 7 are clicked in that order after the start number 11. They become 11, 12 and 13.

![Grids 13, 12 and 11 after renumbering](../assets/tools/renumber/renumbered-grids.png)

The whole run is one undo step. Revit's undo list shows **Renumber Grids** for this run.
