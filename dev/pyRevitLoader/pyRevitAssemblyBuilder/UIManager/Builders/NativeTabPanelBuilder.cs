#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Collections.Specialized;
using System.Linq;
using Autodesk.Revit.UI;
using Autodesk.Windows;
using System.Windows.Threading;
using pyRevitAssemblyBuilder.SessionManager;
using pyRevitExtensionParser;
using AdwRibbonPanel = Autodesk.Windows.RibbonPanel;
using AdwRibbonTab = Autodesk.Windows.RibbonTab;
using RevitRibbonPanel = Autodesk.Revit.UI.RibbonPanel;

namespace pyRevitAssemblyBuilder.UIManager.Builders
{
    /// <summary>
    /// Inserts pyRevit panels into native Revit tabs (for example the contextual Modify tab).
    /// </summary>
    /// <remarks>
    /// <para>Approach: the Revit API cannot add panels to a native tab, so the items are built by the
    /// regular button builders on a panel of the hidden tab <see cref="UIManagerConstants.NativeStagingTabName"/>.
    /// For each target tab a fresh staging panel is built, then a new AdWindows panel with its own
    /// <see cref="RibbonPanelSource"/> is created in the target tab and the built items are moved into it.
    /// A ribbon item can belong to one panel only, so the items are rebuilt once per target tab.
    /// Moved items keep their Revit command bindings. Staged items are always built as a fresh (non-reload) build because the staging panel is new.</para>
    /// <para>The panel is visible only while the target tab is the contextual tab and, when the panel
    /// declares categories, the selection or the tab title matches (see <see cref="NativeTabVisibilityHelper"/>).</para>
    /// <para>Warning: this relies on AdWindows internals. When no target tab exists the panel is skipped
    /// with a warning; no fallback tab is created.</para>
    /// <para>Invariant: the staging tab is never tagged as a pyRevit tab, so the ribbon scanner neither
    /// tracks nor reveals it. <see cref="NativeTabPanelRegistry.Clear"/> must run before each rebuild.</para>
    /// </remarks>
    public class NativeTabPanelBuilder
    {
        private readonly UIApplication _uiApp;
        private readonly ILogger _logger;
        private int _stagingCounter;

        /// <summary>
        /// Initializes a new instance of the <see cref="NativeTabPanelBuilder"/> class.
        /// </summary>
        /// <param name="uiApp">The Revit UIApplication instance.</param>
        /// <param name="logger">The logger instance.</param>
        public NativeTabPanelBuilder(UIApplication uiApp, ILogger logger)
        {
            _uiApp = uiApp ?? throw new ArgumentNullException(nameof(uiApp));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        /// <summary>
        /// Builds one panel component into every native target tab of <paramref name="tabComponent"/>.
        /// </summary>
        /// <param name="tabComponent">The reserved tab component, such as <c>Modify.tab</c>.</param>
        /// <param name="panelComponent">The panel to insert.</param>
        /// <param name="extensionName">Name of the owning extension, used for the panel id.</param>
        /// <param name="directiveTarget">Panel id or title the panel's layout directive points at, with sibling
        /// panels already resolved to their ids, or null.</param>
        /// <param name="populate">Builds the panel's items onto the supplied staging Revit panel; receives the
        /// staging tab name.</param>
        /// <param name="onPanelInserted">Called with each final panel after it is inserted into a target tab, so
        /// per-panel styling such as background colors reaches the panel the user sees.</param>
        public void BuildPanel(
            ParsedComponent tabComponent,
            ParsedComponent panelComponent,
            string extensionName,
            string? directiveTarget,
            Action<RevitRibbonPanel, string> populate,
            Action<AdwRibbonPanel>? onPanelInserted = null)
        {
            var targets = FindTargetTabs(tabComponent.DisplayName);
            if (targets.Count == 0)
            {
                _logger.Warning(
                    $"Native tab '{tabComponent.DisplayName}' was not found in the ribbon; panel '{panelComponent.DisplayName}' of extension '{extensionName}' is skipped.");
                return;
            }

            var panelId = NativeTabPanelNaming.BuildPanelId(extensionName, panelComponent.DisplayName);
            var title = ExtensionParser.GetComponentTitle(panelComponent);
            if (string.IsNullOrEmpty(title))
                title = panelComponent.DisplayName;

            foreach (var target in targets)
            {
                try
                {
                    InsertIntoTab(target, tabComponent, panelComponent, panelId, title, directiveTarget, populate, onPanelInserted);
                }
                catch (Exception ex)
                {
                    _logger.Warning($"Failed to add panel '{panelComponent.DisplayName}' to native tab '{target.Id}'. Exception: {ex.Message}");
                }
            }
        }

        private List<AdwRibbonTab> FindTargetTabs(string tabName)
        {
            var tabs = ComponentManager.Ribbon?.Tabs;
            if (tabs == null)
                return new List<AdwRibbonTab>();

            var targetIds = NativeTabRegistry.GetTargetTabIds(tabName);
            return targetIds
                .Select(id => tabs.FirstOrDefault(t => t != null && string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)))
                .Where(t => t != null)
                .Select(t => t!)
                .ToList();
        }

        private void InsertIntoTab(
            AdwRibbonTab target,
            ParsedComponent tabComponent,
            ParsedComponent panelComponent,
            string panelId,
            string title,
            string? directiveTarget,
            Action<RevitRibbonPanel, string> populate,
            Action<AdwRibbonPanel>? onPanelInserted)
        {
            var staged = BuildStagingPanel(panelId, populate);
            if (staged == null)
            {
                _logger.Warning($"Could not build items for native panel '{panelComponent.DisplayName}'.");
                return;
            }

            var source = new RibbonPanelSource { Id = panelId, Title = title, Name = title };
            foreach (var item in staged.Source.Items.ToList())
            {
                staged.Source.Items.Remove(item);
                source.Items.Add(item);
            }

            if (staged.Source.DialogLauncher != null)
            {
                source.DialogLauncher = staged.Source.DialogLauncher;
                staged.Source.DialogLauncher = null;
            }

            var panel = new UIFramework.RvtRibbonPanel { Source = source, IsContextualTabThemeIgnored = true };

            var insertIndex = ResolveInsertIndex(target, tabComponent, panelComponent, directiveTarget);
            target.Panels.Insert(insertIndex, panel);
            onPanelInserted?.Invoke(panel);

            var categories = panelComponent.Categories ?? new List<string>();
            var dispatcher = Dispatcher.CurrentDispatcher;
            var applying = false;

            void ApplyVisibility()
            {
                if (applying)
                    return;

                applying = true;
                try
                {
                    var visible = NativeTabVisibilityHelper.ShouldShowPanel(
                        target.IsContextualTab,
                        target.Title,
                        categories,
                        target.IsContextualTab && categories.Count > 0 ? CollectSelectedCategoryNames() : null);
                    if (panel.IsVisible != visible)
                        panel.IsVisible = visible;
                }
                finally
                {
                    applying = false;
                }
            }

            void UpdateVisibility()
            {
                ApplyVisibility();
                dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ApplyVisibility));
                dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(ApplyVisibility));
            }

            PropertyChangedEventHandler handler = (sender, args) =>
            {
                if (args.PropertyName == nameof(AdwRibbonTab.IsContextualTab)
                    || args.PropertyName == nameof(AdwRibbonTab.Title)
                    || string.IsNullOrEmpty(args.PropertyName))
                    UpdateVisibility();
            };

            NotifyCollectionChangedEventHandler collectionHandler = (sender, args) => UpdateVisibility();

            PropertyChangedEventHandler panelHandler = (sender, args) =>
            {
                if (args.PropertyName == nameof(AdwRibbonPanel.IsVisible))
                    ApplyVisibility();
            };

            target.PropertyChanged += handler;
            target.Panels.CollectionChanged += collectionHandler;
            panel.PropertyChanged += panelHandler;
            NativeTabPanelRegistry.Register(target, panel, handler, collectionHandler, panelHandler);
            var unsubscribeSelection = SubscribeSelectionChanged(UpdateVisibility);
            if (unsubscribeSelection != null)
                NativeTabPanelRegistry.RegisterCleanup(unsubscribeSelection);
            UpdateVisibility();
        }

        /// <summary>
        /// Subscribes to <c>UIApplication.SelectionChanged</c> (Revit 2023+) through reflection so the
        /// assembly still loads on older Revit versions.
        /// </summary>
        /// <returns>The unsubscribe action, or null when the event is unavailable.</returns>
        private Action? SubscribeSelectionChanged(Action onChanged)
        {
            try
            {
                var selectionEvent = _uiApp.GetType().GetEvent("SelectionChanged");
                var handlerType = selectionEvent?.EventHandlerType;
                var argsType = handlerType?.GetGenericArguments().FirstOrDefault();
                if (selectionEvent == null || handlerType == null || argsType == null)
                    return null;

                var relay = new SelectionRelay(onChanged);
                var method = typeof(SelectionRelay).GetMethod(nameof(SelectionRelay.Handle))!.MakeGenericMethod(argsType);
                var handler = Delegate.CreateDelegate(handlerType, relay, method);
                selectionEvent.AddEventHandler(_uiApp, handler);
                return () => selectionEvent.RemoveEventHandler(_uiApp, handler);
            }
            catch (Exception ex)
            {
                _logger.Debug($"Failed to subscribe to selection changes. Exception: {ex.Message}");
                return null;
            }
        }

        private sealed class SelectionRelay
        {
            private readonly Action _onChanged;

            public SelectionRelay(Action onChanged)
            {
                _onChanged = onChanged;
            }

            public void Handle<TArgs>(object? sender, TArgs args)
            {
                _onChanged();
            }
        }

        private AdwRibbonPanel? BuildStagingPanel(string panelId, Action<RevitRibbonPanel, string> populate)
        {
            var stagingTab = EnsureStagingTab();
            if (stagingTab == null)
                return null;

            var stagingName = $"{panelId}_{++_stagingCounter}_{Guid.NewGuid().ToString("N").Substring(0, 8)}";
            var revitPanel = _uiApp.CreateRibbonPanel(UIManagerConstants.NativeStagingTabName, stagingName);
            try
            {
                populate(revitPanel, UIManagerConstants.NativeStagingTabName);
            }
            finally
            {
                HideStagingTab();
            }

            return RibbonPanelNaming.FindByName(stagingTab.Panels, stagingName);
        }

        private AdwRibbonTab? EnsureStagingTab()
        {
            var tab = FindStagingTab();
            if (tab != null)
                return tab;

            try
            {
                _uiApp.CreateRibbonTab(UIManagerConstants.NativeStagingTabName);
            }
            catch (Exception ex)
            {
                _logger.Debug($"Failed to create staging tab '{UIManagerConstants.NativeStagingTabName}'. Exception: {ex.Message}");
            }

            tab = FindStagingTab();
            if (tab != null)
                tab.IsVisible = false;
            return tab;
        }

        private static AdwRibbonTab? FindStagingTab()
        {
            return ComponentManager.Ribbon?.Tabs.FirstOrDefault(t =>
                t != null
                && (t.Id == UIManagerConstants.NativeStagingTabName || t.Title == UIManagerConstants.NativeStagingTabName));
        }

        private static void HideStagingTab()
        {
            var tab = FindStagingTab();
            if (tab != null)
                tab.IsVisible = false;
        }

        private static int ResolveInsertIndex(
            AdwRibbonTab target,
            ParsedComponent tabComponent,
            ParsedComponent panelComponent,
            string? directiveTarget)
        {
            var existing = target.Panels
                .Select(p => (Id: p.Source?.Id ?? string.Empty, Title: p.Source?.Title ?? string.Empty))
                .ToList();

            LayoutDirective? directive = null;
            tabComponent.LayoutDirectives?.TryGetValue(panelComponent.DisplayName, out directive);
            if (directive == null)
                return existing.Count;

            switch (directive.DirectiveType?.ToLowerInvariant())
            {
                case "beforeall":
                    return 0;
                case "afterall":
                    return existing.Count;
                case "before":
                    return NativeTabPanelNaming.ComputeInsertIndex(existing, directiveTarget, null);
                case "after":
                    return NativeTabPanelNaming.ComputeInsertIndex(existing, null, directiveTarget);
                default:
                    return existing.Count;
            }
        }

        private IReadOnlyList<string> CollectSelectedCategoryNames()
        {
            var names = new List<string>();
            try
            {
                var uiDoc = _uiApp.ActiveUIDocument;
                var document = uiDoc?.Document;
                var ids = uiDoc?.Selection?.GetElementIds();
                if (document == null || ids == null)
                    return names;

                foreach (var id in ids)
                {
                    var category = document.GetElement(id)?.Category;
                    if (category == null)
                        continue;

                    names.Add(category.Name);
                    var builtInName = TryGetBuiltInCategoryName(category);
                    if (builtInName != null)
                        names.Add(builtInName);
                }
            }
            catch (Exception ex)
            {
                _logger.Debug($"Failed to read selected categories. Exception: {ex.Message}");
            }

            return names;
        }

        private static string? TryGetBuiltInCategoryName(Autodesk.Revit.DB.Category category)
        {
            var idType = category.Id.GetType();
            var rawValue = (idType.GetProperty("Value") ?? idType.GetProperty("IntegerValue"))?.GetValue(category.Id);
            if (rawValue == null)
                return null;

            var number = Convert.ToInt64(rawValue);
            if (number > int.MaxValue || number < int.MinValue)
                return null;

            var builtIn = (Autodesk.Revit.DB.BuiltInCategory)(int)number;
            return Enum.IsDefined(typeof(Autodesk.Revit.DB.BuiltInCategory), builtIn) ? builtIn.ToString() : null;
        }
    }
}
