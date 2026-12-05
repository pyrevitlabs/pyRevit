# FamSlide

**FamSlide** opens a panel next to the Family Editor with a slider, a checkbox or a value box for every parameter of the family you are editing. Each change goes to the current family type straight away, so you see how the family flexes, or which constraint fails, without opening the Family Types dialog for every value.

The button is in the **Family** pulldown on the ***Project*** panel of the pyRevit tab. It works in the Family Editor only, in Revit 2022 and later, and is disabled in a project.

![FamSlide panel](../assets/tools/famslide/famslide-panel.png)

## The panel

The header shows the name of the family document. The panel stays open while you work in Revit: it follows the active document and rebuilds itself after every change to the model, including changes you make in Revit itself. When the active document is not a family, the header says **No family document is active** and the list is empty.

The parameters are listed in three groups, each sorted by name:

- **Value Parameters**: the parameters of the family that are not Yes/No parameters.
- **BuiltIn Parameters**: the parameters Revit defines for the family category.
- **Yes/No Parameters**: every Yes/No parameter, built-in or not.

Click a group header to fold it; the panel remembers which groups are folded while it is open.

Each row has the parameter name, a control and the value of the current family type in the units of the family:

| Parameter | Control |
|---|---|
| Length, angle, number, integer and other numeric parameters | A slider and a value box |
| Yes/No | A checkbox |
| Text | A value box |
| Material, nested family type and other element parameters | The value only, read-only |

Rows that cannot be changed directly have a disabled control and show their value as plain text: parameters with a formula, locked parameters, read-only parameters and element parameters.

### Labels

The coloured labels under each name say how the parameter is used:

| Label | Meaning |
|---|---|
| **in use** | The parameter labels at least one dimension. |
| **uF** | Another parameter's formula uses its name. |
| **dF** | A formula drives the parameter. |
| **built-in** | Revit defines the parameter. |
| **instance** / **type** | Whether it is an instance or a type parameter. |
| **associated** | It is associated with a parameter of an element or a nested family. |
| **locked** | The parameter is locked. |

## Changing values

- **Slider**: drag it and release the mouse button, or click it and use the arrow keys, **Home** or **End**. The value is applied when you release the mouse button or the key. An arrow key moves a length by a tenth of a foot and an angle by a tenth of a radian.
- **Value box**: type a value in the units the family shows, such as `1200` or `1200 mm`, and press **Enter** or click elsewhere.
- **Checkbox**: click it.

Each change is one transaction named **FamSlide: Set** and the parameter name, so **Undo** in Revit takes it back.

The slider range is a guess from the current value, from zero to three times the value, from 0 to 100 for an integer and a full turn for an angle. A value typed in the box can lie outside the range; the slider range then grows with it.

## Toolbar

The buttons at the bottom of the panel, from left to right:

- **Shuffle parameter values** sets every numeric parameter that can be changed directly to a random value within its slider range, and every such Yes/No parameter to a random state, after you confirm. Use it to check that the family holds together over a range of values.
- **Delete all unused parameters** removes, after you confirm, every parameter of the family that does not label a dimension, is not in a formula, is not driven by one, is not associated with another parameter and is not built-in. FamSlide cannot see every use of a parameter, so check the list of parameters before you save the family.
- **Show only editable parameters** hides the rows that cannot be changed directly. Click it again to show all rows.
- **Show/hide labels** hides or shows the labels under the names.
- **Save preset** stores the current values of the parameters that can be changed directly, for this family, while the panel is open.
- **Restore preset** sets those parameters back to the stored values, after you confirm. FamSlide stores a preset for each family when it first shows that family, so **Restore preset** also takes you back to the values the family had then.

**Refresh Document** reads the parameters of the active family again, for example after you added one in the Family Types dialog. **Close** closes the panel. Clicking the FamSlide button while the panel is open brings it to the front.

Shuffle, Delete all unused parameters and Restore preset are one transaction each, so one **Undo** in Revit takes the whole action back.

## Renaming parameters and switching instance and type

Right-click a row to:

- **Rename…** the parameter. A name that is already in use is refused with a message.
- **Make Instance Parameter** or **Make Type Parameter**. The item is disabled for a parameter with a formula.

Built-in parameters have no menu.

## Limits

- Presets are kept only while the panel is open and are not saved with the family.
- The tooltip of a slider while you drag shows the value in Revit's internal units (feet for lengths, radians for angles), rounded to a whole number. The value box shows the value in the family's units.
- Integer and currency parameters show no value in the value box.
- A value Revit does not accept, such as text in a length box, is not applied and no message appears. The box keeps the text until the panel is rebuilt.
- Locked parameters cannot be changed in FamSlide, although Revit itself accepts a new value for them. Change them in the Family Types dialog.
