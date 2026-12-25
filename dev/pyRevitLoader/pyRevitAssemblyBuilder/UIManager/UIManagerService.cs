#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.UI;
using pyRevitAssemblyBuilder.AssemblyMaker;
using pyRevitAssemblyBuilder.SessionManager;
using pyRevitAssemblyBuilder.UIManager.Builders;
using pyRevitAssemblyBuilder.UIManager.Buttons;
using pyRevitAssemblyBuilder.UIManager.ContextMenus;
using pyRevitExtensionParser;
using static pyRevitExtensionParser.ExtensionParser;

namespace pyRevitAssemblyBuilder.UIManager
{
    /// <summary>
    /// Service for building Revit UI elements from parsed extensions.
    /// Coordinates the creation of tabs, panels, and buttons using specialized builders.
    /// </summary>
    public class UIManagerService : IUIManagerService
    {
        private readonly ILogger _logger;
        private readonly IButtonPostProcessor _buttonPostProcessor;
        private readonly ITabBuilder _tabBuilder;
        private readonly IPanelBuilder _panelBuilder;
        private readonly IButtonBuilderFactory _buttonBuilderFactory;
        private readonly IStackBuilder _stackBuilder;
        private readonly IComboBoxBuilder _comboBoxBuilder;
        private readonly ICheckBoxBuilder _checkBoxBuilder;
        private readonly IUIRibbonScanner? _ribbonScanner;
        private readonly UIApplication _uiApp;
        private readonly NativeTabPanelBuilder _nativeTabPanelBuilder;
        private readonly BuildContext _buildContext;
        private readonly ContextMenuCatalog _contextMenus = new ContextMenuCatalog();
        private ParsedExtension? _currentExtension;

        /// <summary>
        /// Cached Rocket Mode setting. Re-read at start of each BuildUI so reload picks up settings changes.
        /// When true, non-critical startup work (e.g. icon pre-loading) is skipped to reduce load time.
        /// </summary>
        private bool _rocketMode;

        /// <summary>
        /// Snapshot of <see cref="IButtonPostProcessor.ResetAndGetStats"/> taken at the end of
        /// the most recent <see cref="BuildUI"/> call. Read by <see cref="EmitBuildUIPerfLines"/>.
        /// </summary>
        private (long ProcessMs, int Calls) _postProcessorStats;

        /// <summary>
        /// Snapshot of <see cref="IIconManager.ResetAndGetStats"/> taken at the end of the most
        /// recent <see cref="BuildUI"/> call.
        /// </summary>
        private (int CacheHits, int CacheMisses, long DecodeMs) _iconStats;

        /// <summary>
        /// Snapshot of <see cref="IButtonPostProcessor.ResetAndGetAddItemStats"/> taken at the
        /// end of the most recent <see cref="BuildUI"/> call.
        /// </summary>
        private (long AddItemMs, int Calls) _addItemStats;

        /// <summary>
        /// Gets the UIApplication instance used by this service.
        /// </summary>
        public UIApplication UIApplication => _uiApp;

        /// <summary>
        /// Gets whether rocket mode is enabled.
        /// When true, non-critical startup work is skipped and engine caching is used for compatible extensions.
        /// </summary>
        public bool RocketMode => _rocketMode;

        /// <summary>
        /// Initializes a new instance of the <see cref="UIManagerService"/> class.
        /// </summary>
        /// <param name="uiApp">The Revit UIApplication instance.</param>
        /// <param name="logger">The logger instance.</param>
        /// <param name="buttonPostProcessor">The button post-processor instance.</param>
        /// <param name="tabBuilder">The tab builder instance.</param>
        /// <param name="panelBuilder">The panel builder instance.</param>
        /// <param name="buttonBuilderFactory">The button builder factory instance.</param>
        /// <param name="stackBuilder">The stack builder instance.</param>
        /// <param name="comboBoxBuilder">The combo box builder instance.</param>
        /// <param name="buildContext">Shared build context that holds the current per-build settings; updated at the start of each <see cref="BuildUI"/> call so all builders observe the same snapshot.</param>
        /// <param name="ribbonScanner">Optional ribbon scanner for tracking UI elements.</param>
        public UIManagerService(
            UIApplication uiApp,
            ILogger logger,
            IButtonPostProcessor buttonPostProcessor,
            ITabBuilder tabBuilder,
            IPanelBuilder panelBuilder,
            IButtonBuilderFactory buttonBuilderFactory,
            IStackBuilder stackBuilder,
            IComboBoxBuilder comboBoxBuilder,
            ICheckBoxBuilder checkBoxBuilder,
            BuildContext buildContext,
            IUIRibbonScanner? ribbonScanner = null)
        {
            _uiApp = uiApp ?? throw new ArgumentNullException(nameof(uiApp));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _buttonPostProcessor = buttonPostProcessor ?? throw new ArgumentNullException(nameof(buttonPostProcessor));
            _tabBuilder = tabBuilder ?? throw new ArgumentNullException(nameof(tabBuilder));
            _panelBuilder = panelBuilder ?? throw new ArgumentNullException(nameof(panelBuilder));
            _buttonBuilderFactory = buttonBuilderFactory ?? throw new ArgumentNullException(nameof(buttonBuilderFactory));
            _stackBuilder = stackBuilder ?? throw new ArgumentNullException(nameof(stackBuilder));
            _comboBoxBuilder = comboBoxBuilder ?? throw new ArgumentNullException(nameof(comboBoxBuilder));
            _checkBoxBuilder = checkBoxBuilder ?? throw new ArgumentNullException(nameof(checkBoxBuilder));
            _buildContext = buildContext ?? throw new ArgumentNullException(nameof(buildContext));
            _ribbonScanner = ribbonScanner;
            _nativeTabPanelBuilder = new NativeTabPanelBuilder(uiApp, logger);

            RefreshBuildSettings(initial: true);
        }

        /// <summary>
        /// Re-reads <see cref="PyRevitConfig"/> and pushes the new <see cref="BuildSettings"/> into the
        /// shared <see cref="BuildContext"/>. Called at construction and at the start of every
        /// <see cref="BuildUI"/> so toggling beta / rocket mode takes effect on the next reload (#3109)
        /// and all builders observe the same snapshot.
        /// </summary>
        private void RefreshBuildSettings(bool initial)
        {
            var settings = ComponentSupportUtils.ReadBuildSettings(_uiApp, _logger);
            _buildContext.Update(settings);

            try
            {
                _rocketMode = PyRevitConfig.Load().RocketMode;
            }
            catch (Exception ex)
            {
                _logger.Debug($"Failed to read RocketMode config: {ex.Message}");
                if (initial)
                    _rocketMode = false;
            }

            var prefix = initial ? string.Empty : "Re-read config - ";
            _logger.Debug($"{prefix}Beta tools loading: {settings.LoadBeta}, Rocket mode: {_rocketMode}");
        }

        /// <summary>
        /// Builds the UI for the specified extension using the provided assembly information.
        /// </summary>
        /// <param name="extension">The parsed extension containing UI component definitions.</param>
        /// <param name="assemblyInfo">Information about the assembly containing command implementations.</param>
        public void BuildUI(ParsedExtension extension, ExtensionAssemblyInfo assemblyInfo)
        {
            if (extension == null)
            {
                _logger.Warning("Cannot build UI: extension is null.");
                return;
            }

            RefreshBuildSettings(initial: false);

            if (assemblyInfo == null)
            {
                _logger.Warning($"Cannot build UI for extension '{extension.Name}': assemblyInfo is null.");
                return;
            }

            if (extension.Children == null)
            {
                _logger.Debug($"Extension '{extension.Name}' has no children to build UI for.");
                return;
            }

            // Icon pre-loading removed for #3268: the legacy Python loader loads icons
            // on-demand during UI construction with no pre-loading step.
            // LoadBitmapSource() has its own BitmapCache, so each icon is decoded once.
            // The OS file cache is already warm from bundle.yaml parsing in PASS 1.

            _currentExtension = extension;
            _buildContext.CurrentExtension = extension;

            try
            {
                // Clear per-build accumulators on shared collaborators so what we capture below
                // attributes only to this extension's BuildUI window.
                _buttonPostProcessor.ResetAndGetStats();
                _buttonPostProcessor.ResetAndGetAddItemStats();
                _buttonPostProcessor.IconManager?.ResetAndGetStats();

                foreach (var component in extension.Children)
                {
                    if (component == null)
                        continue;

                    if (component.Type == CommandComponentType.ContextMenu)
                        CollectContextMenu(component, assemblyInfo);
                    else
                        RecursivelyBuildUI(component, null, null, extension.Name, assemblyInfo);
                }

                CollectFlaggedRibbonButtons(extension, assemblyInfo);

                _postProcessorStats = _buttonPostProcessor.ResetAndGetStats();
                _addItemStats = _buttonPostProcessor.ResetAndGetAddItemStats();
                _iconStats = _buttonPostProcessor.IconManager?.ResetAndGetStats() ?? (0, 0, 0L);
            }
            finally
            {
                _currentExtension = null;
                _buildContext.CurrentExtension = null;
            }
        }

        private void CollectContextMenu(ParsedComponent component, ExtensionAssemblyInfo assemblyInfo)
        {
            if (!IsComponentSupported(component))
                return;

            _contextMenus.Add(
                ContextMenuModelBuilder.MenuText(ExtensionParser.GetComponentTitle(component)),
                ContextMenuModelBuilder.Build(component, _buildContext.CurrentSettings, assemblyInfo.Location, _logger));
        }

        private void CollectFlaggedRibbonButtons(ParsedExtension extension, ExtensionAssemblyInfo assemblyInfo)
        {
            var groups = ContextMenuModelBuilder.CollectFlaggedButtons(
                extension.Children, _buildContext.CurrentSettings, assemblyInfo.Location, _logger);

            foreach (var (title, nodes) in groups)
                _contextMenus.AddFlaggedButtons(title, nodes);
        }

        /// <inheritdoc/>
        public void PublishContextMenus()
        {
#if !NETFRAMEWORK
            RevitContextMenuHost.Publish(_uiApp, _contextMenus, _logger);
#else
            if (_contextMenus.Titles.Count > 0)
                _logger.Debug("Context menu bundles need Revit 2025 or newer; skipping them.");
#endif
        }

        /// <summary>
        /// Emits the per-extension ribbon counter lines (post-processing, icons, AddItem)
        /// collected during the most recent <see cref="BuildUI"/> call. Called by the session
        /// manager immediately after the wrapping <c>[PERF] {ext.Name} - BuildUI: Xms</c> line
        /// so the detail sits underneath it in the log.
        /// </summary>
        public void EmitBuildUIPerfLines(string extensionName)
        {
            if (string.IsNullOrEmpty(extensionName))
                return;

            var pp = _postProcessorStats;
            if (pp.Calls > 0)
            {
                _logger.Debug($"[PERF]   {extensionName}/Post: {pp.ProcessMs}ms (x{pp.Calls})");
            }

            var ic = _iconStats;
            if (ic.CacheHits > 0 || ic.CacheMisses > 0 || ic.DecodeMs > 0)
            {
                _logger.Debug(
                    $"[PERF]   {extensionName}/Icons: hits={ic.CacheHits}, " +
                    $"misses={ic.CacheMisses}, decode={ic.DecodeMs}ms");
            }

            var ai = _addItemStats;
            if (ai.Calls > 0)
            {
                _logger.Debug($"[PERF]   {extensionName}/AddItem: {ai.AddItemMs}ms (x{ai.Calls})");
            }
        }

        /// <summary>
        /// Checks if a component is supported, as decided by <see cref="ComponentSupportUtils.IsSupported"/>.
        /// </summary>
        /// <param name="component">The component to check.</param>
        /// <returns>True if the component should be loaded, false otherwise.</returns>
        private bool IsComponentSupported(ParsedComponent component)
        {
            var settings = _buildContext.CurrentSettings;
            return ComponentSupportUtils.IsSupported(
                component,
                settings.CurrentVersion,
                settings.LoadBeta,
                _logger);
        }

        private void RecursivelyBuildUI(
            ParsedComponent component,
            ParsedComponent? parentComponent,
            RibbonPanel? parentPanel,
            string tabName,
            ExtensionAssemblyInfo assemblyInfo)
        {
            if (component == null)
            {
                _logger.Warning("Cannot build UI: component is null.");
                return;
            }

            if (assemblyInfo == null)
            {
                _logger.Warning("Cannot build UI: assemblyInfo is null.");
                return;
            }

            if (string.IsNullOrEmpty(tabName))
            {
                _logger.Warning($"Cannot build UI for component '{component.DisplayName}': tabName is null or empty.");
                return;
            }

            if (!IsComponentSupported(component))
                return;

            switch (component.Type)
            {
                case CommandComponentType.Tab:
                    HandleTab(component, assemblyInfo);
                    break;

                case CommandComponentType.Panel:
                    HandlePanel(component, tabName, assemblyInfo);
                    break;

                default:
                    if (component.HasSlideout)
                    {
                        // When a component is marked as a slideout, apply the slideout
                        EnsureSlideOutApplied(parentComponent, parentPanel);
                    }
                    else
                    {
                        // Only handle the component if it's not a slideout marker
                        HandleComponentBuilding(component, parentPanel, tabName, assemblyInfo);
                    }
                    break;
            }
        }

        private void HandleTab(ParsedComponent component, ExtensionAssemblyInfo assemblyInfo)
        {
            if (component.IsNativeTab)
            {
                HandleNativeTab(component, assemblyInfo);
                return;
            }

            // CreateTab handles find → tag → re-enable in a single ribbon scan.
            // Returns the tab's current Title if it was renamed (e.g. by a translation
            // script), or null if no rename detected.
            var renamedTabTitle = _tabBuilder.CreateTab(component);

            var tabName = component.DisplayName;

            // Mark tab as touched in the registry (matching Python's set_dirty_flag behavior)
            _ribbonScanner?.MarkElementTouched("tab", tabName);

            // If CreateTab detected a rename, also mark the current (renamed) Title
            // so CleanupOrphanedElements() doesn't deactivate the tab (#3167).
            if (!string.IsNullOrEmpty(renamedTabTitle))
            {
                _ribbonScanner?.MarkElementTouched("tab", renamedTabTitle!);
                _logger.Debug($"Tab '{tabName}' has current Title '{renamedTabTitle}' — marked both as touched.");
            }

            foreach (var child in component.Children ?? Enumerable.Empty<ParsedComponent>())
            {
                if (child == null)
                    continue;

                RecursivelyBuildUI(child, component, null, tabName, assemblyInfo);
            }
        }

        private void HandleNativeTab(ParsedComponent tabComponent, ExtensionAssemblyInfo assemblyInfo)
        {
            var extensionName = _currentExtension?.Name ?? string.Empty;

            var panels = (tabComponent.Children ?? Enumerable.Empty<ParsedComponent>())
                .Where(p => p != null && p.Type == CommandComponentType.Panel && IsComponentSupported(p))
                .ToList();

            string PanelId(ParsedComponent panel) => NativeTabPanelNaming.BuildPanelId(extensionName, panel.DisplayName);

            IEnumerable<string> PanelKeys(ParsedComponent panel) =>
                new[] { panel.DisplayName, ExtensionParser.GetComponentTitle(panel), PanelId(panel) };

            string? DirectiveTarget(ParsedComponent panel) =>
                tabComponent.LayoutDirectives != null
                && tabComponent.LayoutDirectives.TryGetValue(panel.DisplayName, out var directive)
                    ? directive?.Target
                    : null;

            foreach (var panelComponent in NativeTabPanelNaming.OrderByDirectiveTargets(panels, PanelKeys, DirectiveTarget))
            {
                var directiveTarget = NativeTabPanelNaming.ResolveDirectiveTarget(
                    panels,
                    PanelKeys,
                    PanelId,
                    panels.IndexOf(panelComponent),
                    DirectiveTarget(panelComponent));

                _nativeTabPanelBuilder.BuildPanel(
                    tabComponent,
                    panelComponent,
                    extensionName,
                    directiveTarget,
                    (stagingPanel, stagingTabName) => BuildNativePanelItems(panelComponent, stagingPanel, stagingTabName, assemblyInfo),
                    adwPanel => _panelBuilder.ApplyPanelBackgroundColors(adwPanel, panelComponent, tabComponent.DisplayName));
            }
        }

        private void BuildNativePanelItems(
            ParsedComponent panelComponent,
            RibbonPanel stagingPanel,
            string stagingTabName,
            ExtensionAssemblyInfo assemblyInfo)
        {
            var freshAssemblyInfo = new ExtensionAssemblyInfo(assemblyInfo.Name, assemblyInfo.Location, false);
            foreach (var child in panelComponent.Children ?? Enumerable.Empty<ParsedComponent>())
                RecursivelyBuildUI(child, panelComponent, stagingPanel, stagingTabName, freshAssemblyInfo);
        }

        private void HandlePanel(ParsedComponent component, string tabName, ExtensionAssemblyInfo assemblyInfo)
        {
            // Use PanelBuilder to create the panel
            var panel = _panelBuilder.CreatePanel(component, tabName);

            var panelName = component.DisplayName;

            // Mark panel as touched in the registry (matching Python's set_dirty_flag behavior)
            _ribbonScanner?.MarkElementTouched("panel", panelName, tabName);

            // Apply background colors if specified
            _panelBuilder.ApplyPanelBackgroundColors(panel, component, tabName);

            foreach (var child in component.Children ?? Enumerable.Empty<ParsedComponent>())
                RecursivelyBuildUI(child, component, panel, tabName, assemblyInfo);
        }

        private void EnsureSlideOutApplied(ParsedComponent? parentComponent, RibbonPanel? parentPanel)
        {
            if (parentPanel != null && parentComponent?.Type == CommandComponentType.Panel)
            {
                try
                {
                    parentPanel.AddSlideOut();
                }
                catch (Exception ex)
                {
                    // Slideout may already exist or panel may not support it
                    _logger.Debug($"Failed to add slideout to panel '{parentPanel.Name}'. Exception: {ex.Message}");
                }
            }
        }

        private void HandleComponentBuilding(
            ParsedComponent component,
            RibbonPanel? parentPanel,
            string tabName,
            ExtensionAssemblyInfo assemblyInfo)
        {
            // Get panel name for button tracking
            var panelName = parentPanel?.Name ?? "";

            switch (component.Type)
            {
                case CommandComponentType.Separator:
                    HandleSeparator(parentPanel, assemblyInfo);
                    break;

                case CommandComponentType.ContextMenu:
                    _logger.Warning($"Skipping context menu '{component.DisplayName}': a .contextmenu bundle must sit directly in the extension folder.");
                    break;

                case CommandComponentType.Stack:
                    var stackItems = StackItemSplit.Of(
                        (component.Children ?? Enumerable.Empty<ParsedComponent>()).Where(IsStackChildVisible));

                    if (stackItems.IsSingleItem)
                    {
                        HandleComponentBuilding(stackItems.OtherItems[0], parentPanel, tabName, assemblyInfo);
                        break;
                    }

                    var stackedCheckBoxIds = BuildStackItems(component, stackItems, parentPanel, tabName, assemblyInfo);
                    // Mark all children in the stack as touched
                    foreach (var scannerKey in stackItems.ScannerKeys(stackedCheckBoxIds))
                        _ribbonScanner?.MarkElementTouched("button", scannerKey, panelName);
                    break;

                case CommandComponentType.ComboBox:
                    if (ItemExistsInPanel(parentPanel, component.DisplayName))
                    {
                        _comboBoxBuilder.UpdateComboBox(component, parentPanel!);
                    }
                    else
                    {
                        _comboBoxBuilder.CreateComboBox(component, parentPanel!);
                    }
                    _ribbonScanner?.MarkElementTouched("button", component.DisplayName, panelName);
                    break;

                case CommandComponentType.CheckBox:
                    var checkBoxId = _checkBoxBuilder.CreateOrUpdateCheckBox(component, parentPanel!, tabName);
                    if (checkBoxId != null)
                        _ribbonScanner?.MarkElementTouched("button", checkBoxId, panelName);
                    break;

                default:
                    // Try to build using the button builder factory
                    if (_buttonBuilderFactory.HasBuilder(component.Type))
                    {
                        _buttonBuilderFactory.TryBuild(component, parentPanel!, tabName, assemblyInfo);
                        // Mark button as touched (whether created new or existing)
                        _ribbonScanner?.MarkElementTouched("button", component.DisplayName, panelName);
                    }
                    else
                    {
                        _logger.Debug($"No builder found for component type '{component.Type}' - '{component.DisplayName}'.");
                    }
                    break;
            }
        }

        private void HandleSeparator(RibbonPanel? parentPanel, ExtensionAssemblyInfo assemblyInfo)
        {
            // Skip adding separators during reload - they persist in the UI
            if (assemblyInfo?.IsReloading == true)
            {
                return;
            }

            if (parentPanel != null)
            {
                try
                {
                    parentPanel.AddSeparator();
                }
                catch (Exception ex)
                {
                    _logger.Debug($"Failed to add separator to panel '{parentPanel.Name}'. Exception: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Checks if a ribbon item with the specified name already exists in the panel.
        /// </summary>
        private bool ItemExistsInPanel(RibbonPanel? panel, string itemName)
        {
            if (panel == null || string.IsNullOrEmpty(itemName))
                return false;

            try
            {
                var existingItems = panel.GetItems();
                return existingItems.Any(item => item.Name == itemName);
            }
            catch (Exception ex)
            {
                _logger.Debug($"Error checking if item '{itemName}' exists in panel. Exception: {ex.Message}");
                return false;
            }
        }

        private bool IsStackChildVisible(ParsedComponent child)
        {
            var settings = _buildContext.CurrentSettings;
            return ComponentSupportUtils.IsStackChildVisible(
                child,
                settings.CurrentVersion,
                settings.LoadBeta,
                _logger);
        }

        /// <summary>
        /// Builds a stack's items as <see cref="StackItemSplit"/> splits them. The caller builds a
        /// stack's only item itself unless it is a checkbox.
        /// </summary>
        /// <returns>The ids of the stacked checkboxes it shows, which the ribbon scanner tracks instead
        /// of their names, because a standalone checkbox in the same panel can share a name.</returns>
        private IReadOnlyCollection<string> BuildStackItems(
            ParsedComponent stack,
            StackItemSplit stackItems,
            RibbonPanel? parentPanel,
            string tabName,
            ExtensionAssemblyInfo assemblyInfo)
        {
            if (stackItems.IsMixed)
                _logger.Warning($"Stack '{stack.DisplayName}' mixes checkboxes with other items; its checkboxes are placed beside the stack because they can only be stacked with other checkboxes.");

            if (stackItems.LoneOtherItem != null)
                HandleComponentBuilding(stackItems.LoneOtherItem, parentPanel, tabName, assemblyInfo);
            else if (stackItems.HasRevitApiStack)
                _stackBuilder.BuildStack(stack, parentPanel!, assemblyInfo);

            if (stackItems.CheckBoxes.Count == 0)
                return Array.Empty<string>();

            return _checkBoxBuilder.CreateOrUpdateCheckBoxStack(stack, stackItems.CheckBoxes, parentPanel!, tabName);
        }
    }
}
