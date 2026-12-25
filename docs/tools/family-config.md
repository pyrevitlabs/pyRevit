# Export and Import Family Config

**Export Family Config** writes parameters of a family, and optionally their values, to a YAML file. **Import Family Config** reads such a file into another family: it adds the parameters that are missing, sets formulas and values, and creates the family types the file lists. Use them to give several families the same set of parameters and types, or to keep a parameter set as a file.

Both buttons are in the **Family** pulldown on the ***Project*** panel of the pyRevit tab. They work in the Family Editor only and are disabled in a project.

## Export Family Config

1. Open the family and click **Export Family Config**.
2. Choose where to save the file, in the dialog **Save the family configuration file**.
3. The list **Select Parameters to Export** shows every parameter of the family, with tags for type parameters, built-in parameters, parameters used as labels and parameters associated with others. Use **Parameter Filters** or the search box to narrow it, check the parameters and click **Export**.

    ![Parameter list of Export Family Config](../assets/tools/family-config/export-parameter-picker.png)

4. Answer **Do you want to export family types as well?**
    - **Yes** writes every family type with the values of the checked parameters.
    - **No** asks **Do you want to include the current parameter values as default?** Answer **Yes** to write the values of the current family type as default values, or **No** to write the parameter definitions only.

The output window then shows how many parameters were exported, how many of them are shared, which values the file holds and where it was saved.

Cancelling the save dialog or closing the parameter list ends the tool without writing a file.

## Import Family Config

1. Open the family that gets the parameters and click **Import Family Config**.
2. Pick the file in the dialog **Select a family configuration file**.

The tool then works through the file in one transaction, so one **Undo** takes back the whole import:

- A parameter that is not in the family is added with the type, group, instance or type setting, and category the file gives it. A shared parameter is added from the shared parameter definition stored in the file, with its GUID.
- A parameter that is already in the family, found by name, keeps its definition. Only its formula and values change.
- Formulas are set after all parameters exist, so a formula can use a parameter that comes later in the file.
- Each family type in the file is created if the family does not have it, and gets the values from the file. Parameters with a formula keep their formula; their value in the file is ignored.

The output window lists the result in two tables:

- **Parameters**: each parameter of the file with **Added**, **Already in the family, definition kept**, or **Not added** and the reason, and whether its formula or default value was set.
- **Family types**: each type with **Created** or **Updated**, the number of values set, and the values that could not be set, with the reason.

![Import report](../assets/tools/family-config/import-report.png)

A value Revit refuses, such as text in a number parameter or a nested family type that is not loaded, is listed under **Values not set**. The rest of the file is still imported.

The tool stops with a message when the file cannot be read or holds no parameters and no family types.

## The family configuration file

The file is YAML with three sections. This example was written by Revit 2026 from the Revit sample family `rac_basic_sample_family.rfa` with added parameters, shortened to four parameters and one type:

```yaml
parameters:
  P06 Length:
    group: autodesk.parameter.group:dimensions-1.0.0
    reporting: false
    type: autodesk.spec.aec:length-2.0.1
    formula:
    instance: false
  P06 Double Length:
    group: autodesk.parameter.group:dimensions-1.0.0
    reporting: false
    type: autodesk.spec.aec:length-2.0.1
    formula: P06 Length * 2
    instance: false
  P06 Nested:
    group: autodesk.parameter.group:general-1.0.0
    reporting: false
    category: Generic Models
    type: autodesk.revit.category.family:genericModel-1.0.0
    formula:
    instance: false
  P06 Shared Depth:
    group: autodesk.parameter.group:dimensions-1.0.0
    reporting: false
    GUID: 76048d66-fe65-4b0d-b69c-487eba3ac205
    type: autodesk.spec.aec:length-2.0.1
    formula:
    instance: false
xref_sharedparams: >+
  # This is a Revit shared parameter file.
  ...
  PARAM	76048d66-fe65-4b0d-b69c-487eba3ac205	P06 Shared Depth	LENGTH		1	1		1	0
types:
  0762 x 0762mm:
    P06 Length: 1219.20
    P06 Double Length: 2438.40
    P06 Nested: 'Family3 : Nested B'
    P06 Shared Depth: 1066.80
```

- **parameters** holds one entry per parameter. `type` and `group` are the Revit identifiers of the parameter's type and group. `category` is written for family type parameters, `GUID` for shared parameters, and `default` when the current values were exported as defaults.
- **xref_sharedparams** is the text of a shared parameter file with the definitions of the shared parameters. Import uses it instead of your own shared parameter file, and restores your shared parameter file setting afterwards.
- **types** holds one entry per family type, with a value per parameter. A value of a family type parameter is written as `Family : Type`, as Revit shows it.

When you write a file by hand, a parameter without `type` becomes a text parameter, and one without `group` goes in the **Construction** group. From Revit 2023, a new parameter whose group your Revit version does not have goes in **Other**.

## Limits

- This page describes files written by Revit 2023 and later, which store `type` and `group` as identifiers such as `autodesk.spec.aec:length-2.0.1`. Files written by Revit 2021 or 2022, and imports into those versions, were not checked.
- The `category` of a family type parameter is the category name in the Revit language that wrote the file, so a file written in an English Revit fails for that parameter in a Revit in another language.
- Measured values, such as lengths, are written as Revit shows them in the family's units, without the unit. Import them into a family that uses the same units and the same decimal separator.
- A family type parameter can only be added when the family already has a nested family of that category loaded. Otherwise the report says which category to load.
- A family type whose name is only spaces is not imported.
