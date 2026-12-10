# Wipe

The **Wipe** pulldown in the **Project** panel of the pyRevit tab holds tools that delete content from the model. **Deep Purge** is the first entry.

## Deep Purge

**Deep Purge** finds line styles, line patterns, fill patterns and shared parameters that nothing in the model uses, and deletes the ones you pick.

1. Click **Wipe**, then **Deep Purge**. The window lists the kinds of content with the number of items of each kind.
2. Tick the kinds to check and click **Check for Unused**. A progress bar counts through the items. Checking takes time for a long list, so tick only the kinds you need.
3. The next window lists the unused items. Use the **Type** list to show one kind, and tick the items to delete. Review the list before you purge.
4. Click **Purge Selected**. A prompt reports how many items were purged and offers another pass. The report opens in the output window.

![Deep Purge window with Line Patterns ticked](../assets/tools/wipe/deep-purge-kinds.png)

![List of unused line patterns with two ticked](../assets/tools/wipe/deep-purge-unused.png)

<video controls muted playsinline preload="metadata" width="100%">
  <source src="../../assets/tools/wipe/deep-purge.mp4" type="video/mp4">
  <a href="../../assets/tools/wipe/deep-purge.mp4">Recording of the steps above</a>
</video>

The recording checks only **Line Patterns** and skips ahead while the check runs. The purged items are listed by type and name.

![Report of the purged line patterns](../assets/tools/wipe/deep-purge-report.png)

The prompt offers another pass because removing a line style can leave a line pattern unused.

In a workshared model, a prompt appears before the check starts. The check deletes and rolls back each item, and Revit can leave the items it tests checked out to you without releasing them on rollback. Click **Yes** to continue or **No** to leave the model untouched. After the check, synchronize with central and relinquish your elements so other users can edit them.

Each purge pass is one undo step named **Deep Purge**. After several passes, undo each pass to restore everything.

## Other Wipe tools

The pulldown holds further buttons, each named for what it wipes: **Wipe Model Components**, **Wipe Attached Constraints**, **Wipe Selected Families**, **Wipe Site Designer Line Styles**, **Wipe Unpurgeable Viewport Types**, **Wipe Data Schema**, **Wipe BIM360 Collab Cache**, **Wipe SubCategories**, **Wipe Unused Filters**, **Wipe Unused View Templates**, **Wipe Empty Elevation Tags**, **Remove Empty Tags**, **Wipe ArrowHeads type**, **Wipe All Project Parameters**, **Wipe AVF** and **Wipe External Services**.

Work on a copy of the model when you try one, and review the result before you save.
