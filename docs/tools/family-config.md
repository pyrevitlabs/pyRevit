# Export and Import Family Config

**Export Family Config** writes parameters of a family, and optionally their values, to a YAML file. **Import Family Config** reads such a file into another family: it adds the parameters that are missing, sets formulas and values, and creates the family types the file lists. Use them to give several families the same set of parameters and types, or to keep a parameter set as a file.

Both buttons are in the **Family** pulldown on the ***Project*** panel of the pyRevit tab. They work in the Family Editor only and are disabled in a project.

## Export Family Config

1. Open the family and click **Export Family Config**.
2. Choose where to save the file, in the dialog **Save the family configuration file**.
3. The list **Select Parameters to Export** shows every parameter of the family, with tags for type parameters, built-in parameters, parameters used as labels and parameters associated with others. Use **Parameter Filters** or the search box to narrow it, check the parameters and click **Export**. The file lists them in the order of the **Family Types** dialog.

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
- A parameter that is already in the family, found by name, keeps its definition. Only its formula and values change, and it is made reporting if the file says so.
- Formulas are set after all parameters exist, so a formula can use a parameter that comes later in the file.
- A parameter the file marks as reporting, and gives no formula, is made reporting. If Revit refuses, the report says why.
- Each family type in the file is created under the name the file gives it if the family does not have it, and gets the values from the file. Parameters with a formula keep their formula; their value in the file is ignored. Reporting parameters get no value.
- A family without types gets a temporary **Default** type so that formulas can be set. It is deleted when the file adds other family types.

The output window lists the result in two tables:

- **Parameters**: each parameter of the file with **Added**, **Already in the family, definition kept**, or **Not added** and the reason, and whether its formula or default value was set and it was made reporting.
- **Family types**: each type with **Created**, **Updated**, or **Skipped** and the reason, the number of values set, and the values that could not be set, with the reason. Revit refuses, for example, a type name that is only spaces.

![Import report](../assets/tools/family-config/import-report.png)

A value Revit refuses, such as text in a number parameter or a nested family type that is not loaded, is listed under **Values not set**. The rest of the file is still imported.

The tool stops with a message when the file cannot be read or holds no parameters and no family types.

## The family configuration file

The file is YAML with three sections. This example was written by Revit 2026 from the Revit sample family `rac_basic_sample_family.rfa` with added parameters, shortened to four parameters and one type:

```yaml
parameters:
  P06 Length:
    type: autodesk.spec.aec:length-2.0.1
    group: autodesk.parameter.group:dimensions-1.0.0
    instance: false
    reporting: false
    formula:
  P06 Double Length:
    type: autodesk.spec.aec:length-2.0.1
    group: autodesk.parameter.group:dimensions-1.0.0
    instance: false
    reporting: false
    formula: P06 Length * 2
  P06 Nested:
    type: autodesk.revit.category.family:genericModel-1.0.0
    group: autodesk.parameter.group:general-1.0.0
    instance: false
    reporting: false
    formula:
    category: OST_GenericModel
  P06 Shared Depth:
    type: autodesk.spec.aec:length-2.0.1
    group: autodesk.parameter.group:dimensions-1.0.0
    instance: false
    reporting: false
    formula:
    GUID: 76048d66-fe65-4b0d-b69c-487eba3ac205
types:
  0762 x 0762mm:
    P06 Length: internal:4.0
    P06 Double Length: internal:8.0
    P06 Nested: 'Family3 : Nested B'
    P06 Shared Depth: internal:3.5
xref_sharedparams: >+
  # This is a Revit shared parameter file.
  ...
  PARAM	76048d66-fe65-4b0d-b69c-487eba3ac205	P06 Shared Depth	LENGTH		1	1		1	0
```

- **parameters** holds one entry per parameter. `type` and `group` are the Revit identifiers of the parameter's type and group. `category` is written for family type parameters, as the `BuiltInCategory` name, which is the same in every Revit language. `GUID` is written for shared parameters, and `default` when the current values were exported as defaults.
- **xref_sharedparams** is the text of a shared parameter file with the definitions of the shared parameters. Import uses it instead of your own shared parameter file, and restores your shared parameter file setting afterwards.
- **types** holds one entry per family type, with a value per parameter. A value of a family type parameter is written as `Family : Type`, as Revit shows it. A measured value, such as a length, is written as `internal:<number>` in Revit's internal units (feet for lengths), so it does not depend on the units or decimal separator of the family.

When you write a file by hand, a parameter without `type` becomes a text parameter, and one without `group` goes in the **Construction** group. From Revit 2023, a new parameter whose group your Revit version does not have goes in **Other**. A measured value without `internal:` is read in the units of the family, for example `1200`.

## Limits

- Revit 2021 and 2022 write the names of their own parameter types and groups instead of identifiers such as `autodesk.spec.aec:length-2.0.1`. Import translates between the two forms; this was not checked in a running Revit 2021 or 2022.
- A family type parameter can only be added when the family already has a nested family of that category loaded. Otherwise the report says which category to load.
