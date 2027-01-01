#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Autodesk.Windows;
using pyRevitAssemblyBuilder.SessionManager;
using pyRevitExtensionParser;

namespace pyRevitAssemblyBuilder.UIManager
{
    /// <summary>
    /// Service for scanning and managing pyRevit UI elements in the ribbon.
    /// Uses a registry-based approach to track which elements are pyRevit-managed
    /// and which have been touched during the current session.
    ///
    /// This mirrors Python's _PyRevitUI wrapper approach where:
    /// 1. A registry tracks all pyRevit UI elements by their IDs
    /// 2. During session load, elements are marked as "touched" when created/updated
    /// 3. After loading, untouched elements are deactivated (hidden)
    /// </summary>
    /// <remarks>
    /// Invariant: only panels in <see cref="PyRevitPanels"/> are scanned or changed. A pyRevit tab can
    /// also hold panels of Revit or of another add-in.
    /// </remarks>
    public class RibbonScanner : IUIRibbonScanner
    {
        private readonly ILogger _logger;

        // Registry of known pyRevit UI elements
        // Key format: "{type}:{id}" or "{type}:{parentId}:{id}" for hierarchical items
        // Value: true if touched during current session, false otherwise
        private readonly Dictionary<string, bool> _elementRegistry = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        // Prefix used to identify pyRevit tabs (matching Python behavior)
        private const string PYREVIT_TAB_PREFIX = "pyRevit";

        /// <summary>
        /// Initializes a new instance of the <see cref="RibbonScanner"/> class.
        /// </summary>
        /// <param name="logger">The logger instance for diagnostics.</param>
        public RibbonScanner(ILogger logger)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        /// <inheritdoc/>
        public void ResetDirtyFlags()
        {
            try
            {
                // If registry is empty, scan the existing ribbon to discover pyRevit UI elements
                // This handles the case where pyRevit was already loaded before this instance was created
                // (matching Python's get_current_ui() which scans ribbon on first access)
                if (_elementRegistry.Count == 0)
                {
                    ScanExistingPyRevitElements();
                }

                // Mark all registered elements as untouched (dirty = false in Python terminology)
                var keys = _elementRegistry.Keys.ToList();
                foreach (var key in keys)
                {
                    _elementRegistry[key] = false;
                }

                _logger.Debug($"Reset dirty flags on {keys.Count} registered pyRevit UI elements.");
            }
            catch (Exception ex)
            {
                _logger.Error($"Error resetting dirty flags: {ex.Message}");
            }
        }

        /// <summary>
        /// Scans the existing ribbon for pyRevit UI elements and adds them to the registry.
        /// This is called on first use to discover tabs/panels/buttons that were created in a previous session.
        /// Matches Python's _PyRevitUI.__init__() which scans ribbon tabs on construction.
        /// </summary>
        private void ScanExistingPyRevitElements()
        {
            try
            {
                var ribbon = ComponentManager.Ribbon;
                if (ribbon?.Tabs == null)
                {
                    _logger.Debug("Cannot scan existing elements: ribbon or tabs is null.");
                    return;
                }

                int tabCount = 0;
                int panelCount = 0;
                int buttonCount = 0;

                foreach (var tab in ribbon.Tabs)
                {
                    if (tab == null) continue;

                    // Check if this is a pyRevit tab by looking at the Tag property
                    // pyRevit tabs are tagged with UIManagerConstants.PyRevitTabIdentifier
                    if (!IsPyRevitTabByTag(tab))
                        continue;

                    var tabName = tab.Title ?? tab.Id;
                    if (string.IsNullOrEmpty(tabName))
                        continue;

                    // Register the tab
                    var tabKey = BuildKey("tab", tabName, null);
                    _elementRegistry[tabKey] = false; // Will be marked true when touched
                    tabCount++;

                    // Register panels in this tab
                    if (tab.Panels != null)
                    {
                        foreach (var panelObj in tab.Panels)
                        {
                            var panel = panelObj as RibbonPanel;
                            if (panel == null || !IsPyRevitPanel(panel)) continue;

                            var panelName = RibbonPanelNaming.GetStableName(panel);
                            if (string.IsNullOrEmpty(panelName))
                                continue;

                            var panelKey = BuildKey("panel", panelName, tab.Id);
                            _elementRegistry[panelKey] = false;
                            panelCount++;

                            // Register buttons in this panel
                            if (panel.Source?.Items != null)
                            {
                                buttonCount += ScanPanelItems(panel.Source.Items, panelName);
                            }
                        }
                    }
                }

                _logger.Info($"Scanned ribbon and discovered {tabCount} pyRevit tabs with {panelCount} panels and {buttonCount} buttons.");
            }
            catch (Exception ex)
            {
                _logger.Error($"Error scanning existing pyRevit elements: {ex.Message}");
            }
        }

        /// <summary>
        /// Recursively scans panel items (buttons, split buttons, pulldowns, stacks) and registers them.
        /// </summary>
        private int ScanPanelItems(IEnumerable<RibbonItem> items, string panelName)
        {
            int count = 0;
            foreach (var item in items)
            {
                if (item == null) continue;

                // Handle RibbonRowPanel (stack) specially - its children should use panelName as parent
                // This matches how UIManagerService marks stack children:
                //   _ribbonScanner?.MarkElementTouched("button", child.DisplayName, panelName);
                if (item is RibbonRowPanel rowPanel && rowPanel.Items != null)
                {
                    // Scan stack items with panelName as parent (not the row panel's name)
                    foreach (var stackItem in rowPanel.Items)
                    {
                        if (stackItem == null) continue;

                        var stackItemName = GetButtonIdentifier(stackItem);
                        if (string.IsNullOrEmpty(stackItemName))
                            continue;

                        // Use panelName as parent to match UIManagerService's MarkElementTouched
                        var stackItemKey = BuildKey("button", stackItemName, panelName);
                        _elementRegistry[stackItemKey] = false;
                        count++;

                        // Also scan children of stack items (e.g., split buttons in stack)
                        if (stackItem is RibbonSplitButton splitInStack && splitInStack.Items != null)
                        {
                            count += ScanContainerItems(splitInStack.Items, stackItemName);
                        }
                        else if (stackItem is RibbonMenuButton menuInStack && menuInStack.Items != null)
                        {
                            count += ScanContainerItems(menuInStack.Items, stackItemName);
                        }
                    }
                    continue;
                }

                var buttonName = GetButtonIdentifier(item);
                if (string.IsNullOrEmpty(buttonName))
                    continue;

                var itemKey = BuildKey("button", buttonName, panelName);
                _elementRegistry[itemKey] = false;
                count++;

                // Scan children of container buttons (split buttons, pulldowns)
                if (item is RibbonSplitButton splitButton && splitButton.Items != null)
                {
                    count += ScanContainerItems(splitButton.Items, buttonName);
                }
                else if (item is RibbonMenuButton menuButton && menuButton.Items != null)
                {
                    count += ScanContainerItems(menuButton.Items, buttonName);
                }
            }
            return count;
        }

        /// <summary>
        /// Scans children of container buttons (split, pulldown, stack).
        /// </summary>
        private int ScanContainerItems(IEnumerable<RibbonItem> items, string parentName)
        {
            int count = 0;
            foreach (var item in items)
            {
                if (item == null) continue;

                var buttonName = GetButtonIdentifier(item);
                if (string.IsNullOrEmpty(buttonName))
                    continue;

                var buttonKey = BuildKey("button", buttonName, parentName);
                _elementRegistry[buttonKey] = false;
                count++;
            }
            return count;
        }

        private static string GetButtonIdentifier(RibbonItem item)
        {
            return GetButtonIdentifier(item.Id, item is RibbonCheckBox, item.AutomationName);
        }

        /// <summary>
        /// Gets the identifier for a ribbon item used for tracking.
        /// Extracts the button's internal name from the Id property.
        /// </summary>
        /// <param name="automationName">The item's AutomationName, used when it has no id.</param>
        /// <remarks>
        /// Invariant: a checkbox is tracked by its full id, which is what <see cref="UIManagerService"/>
        /// marks for checkboxes. Revit keeps button names unique within a panel, but a standalone
        /// checkbox and a stacked one can share a name there, so their last id segments collide.
        /// Important: keep this overload free of AdWindows types, so it is tested without Revit.
        /// </remarks>
        internal static string GetButtonIdentifier(string? id, bool isCheckBox, string? automationName)
        {
            // The Id property contains the control ID in format like:
            // "CustomCtrl_%CustomCtrl_%Add-Ins%TabName%ButtonName" or just "ButtonName"
            // We need to extract the last segment which is the button's DisplayName
            // This matches what UIManagerService.MarkElementTouched() uses (DisplayName from folder basename)

            if (id == null || id.Length == 0)
            {
                // Fallback to AutomationName if Id is not available
                return automationName ?? "";
            }

            if (isCheckBox)
                return id;

            // Extract the last segment after the last '%' character
            var lastPercentIndex = id.LastIndexOf('%');
            if (lastPercentIndex >= 0 && lastPercentIndex < id.Length - 1)
            {
                return id.Substring(lastPercentIndex + 1);
            }
            return id; // Return as-is if no '%' found
        }

        /// <summary>
        /// Checks if a tab is a pyRevit tab by examining its Tag property.
        /// </summary>
        private bool IsPyRevitTabByTag(RibbonTab tab)
        {
            try
            {
                // Check if the tab has been tagged as a pyRevit tab
                var tag = tab.Tag as string;
                return tag == UIManagerConstants.PyRevitTabIdentifier;
            }
            catch
            {
                return false;
            }
        }

        /// <inheritdoc/>
        public void MarkElementTouched(string elementType, string elementId, string? parentId = null)
        {
            if (string.IsNullOrEmpty(elementType) || string.IsNullOrEmpty(elementId))
                return;

            var key = BuildKey(elementType, elementId, parentId);
            _elementRegistry[key] = true; // Mark as touched
        }

        /// <inheritdoc/>
        public bool IsRegisteredElement(string elementType, string elementId)
        {
            if (string.IsNullOrEmpty(elementType) || string.IsNullOrEmpty(elementId))
                return false;

            var key = BuildKey(elementType, elementId, null);
            return _elementRegistry.ContainsKey(key);
        }

        /// <inheritdoc/>
        public void CleanupOrphanedElements()
        {
            try
            {
                // Early exit if registry is empty (first load - nothing to cleanup)
                if (_elementRegistry.Count == 0)
                {
                    _logger.Debug("Registry is empty (first load) - skipping cleanup.");
                    return;
                }

                var ribbon = ComponentManager.Ribbon;
                if (ribbon?.Tabs == null)
                {
                    _logger.Debug("Cannot cleanup orphaned elements: ribbon or tabs is null.");
                    return;
                }

                // Get all untouched elements (those with value = false)
                var untouchedElements = _elementRegistry
                    .Where(kvp => !kvp.Value)
                    .Select(kvp => kvp.Key)
                    .ToList();

                // Early exit if no untouched elements
                if (untouchedElements.Count == 0)
                {
                    _logger.Debug("No untouched elements to cleanup - all elements were touched.");
                    return;
                }

                _logger.Debug($"Found {untouchedElements.Count} untouched elements to cleanup: {string.Join(", ", untouchedElements)}");

                int hiddenCount = 0;

                // Process untouched tabs
                foreach (var tab in ribbon.Tabs.ToList())
                {
                    if (tab == null) continue;

                    var tabKey = BuildKey("tab", tab.Title ?? tab.Id, null);

                    // Only process if this is a registered pyRevit tab that wasn't touched
                    var isNativeTarget = NativeTabRegistry.IsReservedTab(tab.Id);
                    if (isNativeTarget && untouchedElements.Contains(tabKey))
                    {
                        tab.Tag = null;
                        HideRegularPanels(tab);
                        _logger.Debug($"Native tab '{tab.Title}' is no longer a pyRevit tab; hid its regular pyRevit panels.");
                        continue;
                    }

                    if (untouchedElements.Contains(tabKey))
                    {
                        hiddenCount += RemoveTab(tab);
                        continue;
                    }

                    // Process panels in this tab
                    if (tab.Panels != null)
                    {
                        foreach (var panelObj in tab.Panels.ToList())
                        {
                            var panel = panelObj as RibbonPanel;
                            if (panel == null || !IsPyRevitPanel(panel)) continue;

                            var panelName = RibbonPanelNaming.GetStableName(panel);
                            var panelKey = BuildKey("panel", panelName, tab.Id);

                            if (untouchedElements.Contains(panelKey))
                            {
                                DeactivatePanel(panel);
                                hiddenCount++;
                                _logger.Debug($"Deactivated orphaned panel: {panelName}");
                                continue; // Skip processing buttons if panel is hidden
                            }

                            // Process buttons in this panel
                            if (panel.Source?.Items != null)
                            {
                                foreach (var item in panel.Source.Items.ToList())
                                {
                                    if (item == null) continue;

                                    // Handle RibbonRowPanel (stack) - check children with panelName as parent
                                    if (item is RibbonRowPanel rowPanel && rowPanel.Items != null)
                                    {
                                        foreach (var stackItem in rowPanel.Items.ToList())
                                        {
                                            if (stackItem == null) continue;

                                            var stackItemName = GetButtonIdentifier(stackItem);
                                            var stackItemKey = BuildKey("button", stackItemName, panelName);

                                            if (untouchedElements.Contains(stackItemKey))
                                            {
                                                DeactivateItem(stackItem);
                                                hiddenCount++;
                                                _logger.Debug($"Deactivated orphaned stack item: {stackItemName}");
                                            }
                                        }
                                        continue;
                                    }

                                    // Use same identifier method as scanning for consistency
                                    var buttonName = GetButtonIdentifier(item);
                                    var buttonKey = BuildKey("button", buttonName, panelName);

                                    if (untouchedElements.Contains(buttonKey))
                                    {
                                        DeactivateItem(item);
                                        hiddenCount++;
                                        _logger.Debug($"Deactivated orphaned button: {buttonName}");
                                    }
                                }
                            }
                        }
                    }
                }

                // Remove deactivated elements from registry
                foreach (var key in untouchedElements)
                {
                    _elementRegistry.Remove(key);
                }

                _logger.Info($"Cleaned up {hiddenCount} orphaned pyRevit UI elements.");
            }
            catch (Exception ex)
            {
                _logger.Error($"Error cleaning up orphaned elements: {ex.Message}");
            }
        }

        /// <inheritdoc/>
        public void ResetPanelBackgrounds()
        {
            try
            {
                var ribbon = ComponentManager.Ribbon;
                if (ribbon?.Tabs == null)
                {
                    _logger.Debug("Cannot reset panel backgrounds: ribbon or tabs is null.");
                    return;
                }

                int resetCount = 0;

                foreach (var tab in ribbon.Tabs)
                {
                    if (tab?.Panels == null) continue;

                    // Only process pyRevit tabs (matching Python behavior)
                    if (!IsPyRevitTabByTag(tab))
                        continue;

                    foreach (var panelObj in tab.Panels)
                    {
                        var panel = panelObj as RibbonPanel;
                        if (panel == null || !IsPyRevitPanel(panel)) continue;

                        // Reset custom backgrounds
                        try
                        {
                            panel.CustomPanelBackground = null;
                            panel.CustomPanelTitleBarBackground = null;
                            panel.CustomSlideOutPanelBackground = null;
                            resetCount++;
                        }
                        catch (Exception ex)
                        {
                            _logger.Debug($"Failed to reset background for panel: {ex.Message}");
                        }
                    }
                }

                _logger.Debug($"Reset backgrounds on {resetCount} pyRevit panels.");
            }
            catch (Exception ex)
            {
                _logger.Error($"Error resetting panel backgrounds: {ex.Message}");
            }
        }

        /// <summary>
        /// Builds a registry key for an element.
        /// </summary>
        private static string BuildKey(string elementType, string elementId, string? parentId)
        {
            if (string.IsNullOrEmpty(parentId))
                return $"{elementType}:{elementId}";
            return $"{elementType}:{parentId}:{elementId}";
        }

        private static bool IsPyRevitPanel(RibbonPanel panel)
        {
            return PyRevitPanels.Contains(panel.Source?.Id);
        }

        /// <summary>
        /// Hides a tab that pyRevit no longer builds. A tab that also holds panels of Revit or another
        /// add-in stays, and loses only pyRevit's panels.
        /// </summary>
        /// <remarks>
        /// Important: the tag stays. If the extension comes back, its old panel is used again, and only
        /// a tagged tab is scanned for buttons it no longer has.
        /// </remarks>
        /// <returns>The number of elements it hid.</returns>
        private int RemoveTab(RibbonTab tab)
        {
            var panels = tab.Panels?.OfType<RibbonPanel>().ToList() ?? new List<RibbonPanel>();
            if (panels.All(IsPyRevitPanel))
            {
                DeactivateTab(tab);
                _logger.Debug($"Deactivated orphaned tab: {tab.Title}");
                return 1;
            }

            var ownPanels = panels.Where(IsPyRevitPanel).ToList();
            ownPanels.ForEach(DeactivatePanel);
            _logger.Debug($"Deactivated {ownPanels.Count} orphaned panels in shared tab: {tab.Title}");
            return ownPanels.Count;
        }

        /// <summary>
        /// Deactivates a ribbon tab (sets visible=false, enabled=false).
        /// Matches Python's deactivate() behavior.
        /// </summary>
        private void DeactivateTab(RibbonTab tab)
        {
            try
            {
                tab.IsVisible = false;
                tab.IsEnabled = false;
            }
            catch (Exception ex)
            {
                _logger.Debug($"Failed to deactivate tab '{tab?.Title}': {ex.Message}");
            }
        }

        private void HideRegularPanels(RibbonTab tab)
        {
            foreach (var panelObj in tab.Panels.ToList())
            {
                var panel = panelObj as RibbonPanel;
                if (panel != null && NativeTabPanelNaming.IsRegularPanelId(panel.Source?.Id))
                    DeactivatePanel(panel);
            }
        }

        /// <summary>
        /// Deactivates a ribbon panel (sets visible=false, enabled=false).
        /// </summary>
        private void DeactivatePanel(RibbonPanel panel)
        {
            try
            {
                panel.IsVisible = false;
                panel.IsEnabled = false;
            }
            catch (Exception ex)
            {
                _logger.Debug($"Failed to deactivate panel '{panel?.Source?.Title}': {ex.Message}");
            }
        }

        /// <summary>
        /// Deactivates a ribbon item (sets visible=false, enabled=false).
        /// </summary>
        private void DeactivateItem(RibbonItem item)
        {
            try
            {
                item.IsVisible = false;
                item.IsEnabled = false;
            }
            catch (Exception ex)
            {
                _logger.Debug($"Failed to deactivate item '{item?.AutomationName}': {ex.Message}");
            }
        }

        /// <inheritdoc/>
        public void SortUI(IEnumerable<ExternalLayoutDirective> directives)
        {
            if (directives == null)
                return;

            try
            {
                var ribbon = ComponentManager.Ribbon;
                if (ribbon?.Tabs == null)
                {
                    _logger.Debug("Cannot sort UI: ribbon or tabs is null.");
                    return;
                }

                int sortedCount = 0;
                foreach (var directive in directives
                    .Where(d => d != null && !string.IsNullOrEmpty(d.TabName) && !string.IsNullOrEmpty(d.ComponentName)))
                {
                    // Find the tab containing this panel
                    var tab = ribbon.Tabs.FirstOrDefault(t =>
                        t?.Title == directive.TabName || t?.Id == directive.TabName);

                    if (tab?.Panels == null)
                    {
                        _logger.Debug($"SortUI: Tab '{directive.TabName}' not found for directive on '{directive.ComponentName}'.");
                        continue;
                    }

                    // Find the panel to move by its Source.Title or Source.AutomationName
                    var panelToMoveIndex = FindPanelIndex(tab.Panels, directive.ComponentName);
                    if (panelToMoveIndex < 0)
                    {
                        _logger.Debug($"SortUI: Panel '{directive.ComponentName}' not found in tab '{directive.TabName}'.");
                        continue;
                    }

                    switch (directive.DirectiveType?.ToLowerInvariant())
                    {
                        case "beforeall":
                            // Move to first position
                            if (panelToMoveIndex > 0)
                            {
                                tab.Panels.Move(panelToMoveIndex, 0);
                                sortedCount++;
                                _logger.Debug($"SortUI: Moved panel '{directive.ComponentName}' to first position in tab '{directive.TabName}'.");
                            }
                            break;

                        case "afterall":
                            // Move to last position
                            if (panelToMoveIndex < tab.Panels.Count - 1)
                            {
                                tab.Panels.Move(panelToMoveIndex, tab.Panels.Count - 1);
                                sortedCount++;
                                _logger.Debug($"SortUI: Moved panel '{directive.ComponentName}' to last position in tab '{directive.TabName}'.");
                            }
                            break;

                        case "before":
                            if (string.IsNullOrEmpty(directive.Target))
                                continue;

                            var targetBeforeIndex = FindPanelIndex(tab.Panels, directive.Target);
                            if (targetBeforeIndex < 0)
                            {
                                _logger.Debug($"SortUI: Target panel '{directive.Target}' not found for 'before' directive on '{directive.ComponentName}'.");
                                continue;
                            }

                            // Move panel to position before the target
                            // If panel is after target, we need to account for removal shifting indices
                            if (panelToMoveIndex != targetBeforeIndex && panelToMoveIndex != targetBeforeIndex - 1)
                            {
                                var destIndex = panelToMoveIndex < targetBeforeIndex ? targetBeforeIndex - 1 : targetBeforeIndex;
                                tab.Panels.Move(panelToMoveIndex, destIndex);
                                sortedCount++;
                                _logger.Debug($"SortUI: Moved panel '{directive.ComponentName}' before '{directive.Target}' in tab '{directive.TabName}'.");
                            }
                            break;

                        case "after":
                            if (string.IsNullOrEmpty(directive.Target))
                                continue;

                            var targetAfterIndex = FindPanelIndex(tab.Panels, directive.Target);
                            if (targetAfterIndex < 0)
                            {
                                _logger.Debug($"SortUI: Target panel '{directive.Target}' not found for 'after' directive on '{directive.ComponentName}'.");
                                continue;
                            }

                            // Move panel to position after the target
                            if (panelToMoveIndex != targetAfterIndex && panelToMoveIndex != targetAfterIndex + 1)
                            {
                                var destIndex = panelToMoveIndex < targetAfterIndex ? targetAfterIndex : targetAfterIndex + 1;
                                tab.Panels.Move(panelToMoveIndex, destIndex);
                                sortedCount++;
                                _logger.Debug($"SortUI: Moved panel '{directive.ComponentName}' after '{directive.Target}' in tab '{directive.TabName}'.");
                            }
                            break;

                        default:
                            _logger.Debug($"SortUI: Unknown directive type '{directive.DirectiveType}' for panel '{directive.ComponentName}'.");
                            break;
                    }
                }

                if (sortedCount > 0)
                {
                    _logger.Info($"Applied {sortedCount} external layout directives.");
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"Error applying external layout directives: {ex.Message}");
            }
        }

        /// <summary>
        /// Finds the index of a panel in the panels collection by name.
        /// Matches against Source.Title, Source.AutomationName, or Id.
        /// </summary>
        private static int FindPanelIndex(RibbonPanelCollection panels, string name)
        {
            if (panels == null || string.IsNullOrEmpty(name))
                return -1;

            for (int i = 0; i < panels.Count; i++)
            {
                var panel = panels[i] as RibbonPanel;
                if (panel == null)
                    continue;

                // Check various naming properties
                var panelTitle = panel.Source?.Title;
                var panelAutoName = panel.Source?.AutomationName;
                var panelId = panel.Source?.Id;

                if (string.Equals(panelTitle, name, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(panelAutoName, name, StringComparison.OrdinalIgnoreCase) ||
                    (panelId != null && panelId.EndsWith(name, StringComparison.OrdinalIgnoreCase)))
                {
                    return i;
                }
            }

            return -1;
        }
    }
}
