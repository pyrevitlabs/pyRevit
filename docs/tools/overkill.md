# Overkill

**Overkill** deletes lines that other lines cover. It is in the **Modify** panel of the pyRevit tab. Where lines lie on the same line and overlap, one line is extended to span them and the others are deleted. Lines of different kinds, such as detail lines, model lines and room separators, are never merged with each other.

Select the lines first, or select nothing:

- **With lines selected**, Overkill works on the selected lines.
- **With nothing selected**, Overkill asks which lines to process in the active view. The picker offers **All Lines**, **Detail Lines**, **Model Lines** and **Room Separators**.

When it finishes, Overkill reports how many lines it removed.

## Lines in groups

Overkill leaves lines that belong to a model group or a detail group as they are, and reports how many it skipped. They are not extended, deleted or used to remove other lines. Revit disables Overkill in Edit Group mode.

![Overkill reporting that 4 lines were removed](../assets/tools/overkill/lines-removed.png)

<video controls muted playsinline preload="metadata" width="100%">
  <source src="../../assets/tools/overkill/overkill.mp4" type="video/mp4">
  <a href="../../assets/tools/overkill/overkill.mp4">Recording of the steps above</a>
</video>

In the recording, a drafting view holds seven detail lines. Overkill removes four of them and three remain.

## Line weights

The picker has a **Consider Line Weights** switch, on by default. While it is on, lines with different line weights are not treated as the same line, so a wide line over a thin line stays. Turn the switch off to merge lines regardless of their weight. The switch is part of the picker, so it is available only when nothing is selected.

The whole run is one undo step named **Overkill**.
