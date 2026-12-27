#nullable enable
#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using pyRevitAssemblyBuilder.SessionManager;
using RevitContextMenu = Autodesk.Revit.UI.ContextMenu;

namespace pyRevitAssemblyBuilder.UIManager.ContextMenus
{
    /// <summary>
    /// Shows the published <see cref="ContextMenuCatalog"/> in Revit's right-click menu, which Revit
    /// 2025 and newer let add-ins extend.
    /// </summary>
    /// <remarks>
    /// Revit keeps the registered menu creators for the whole session and has no way to unregister
    /// them, so the creators hold only their title and read the latest catalog on every right-click.
    /// That is what lets a pyRevit reload change the menu, including the command assembly it runs.
    /// <para>
    /// Important: Revit calls the creators on every right-click. Everything that reads from disk or
    /// loads types belongs in <see cref="Publish"/>, and nothing may throw back into Revit.
    /// </para>
    /// </remarks>
    internal static class RevitContextMenuHost
    {
        private const int CommandCountWarningThreshold = 150;

        private static readonly HashSet<string> RegisteredTitles = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<ContextMenuCommandNode, IExternalCommandAvailability?> Availabilities =
            new Dictionary<ContextMenuCommandNode, IExternalCommandAvailability?>();
        private static readonly HashSet<string> ReportedFailures = new HashSet<string>(StringComparer.Ordinal);

        private static ContextMenuCatalog _catalog = new ContextMenuCatalog();
        private static UIApplication? _uiApplication;
        private static ILogger? _logger;

        /// <summary>
        /// Replaces what the right-click menu shows and registers the flyouts Revit does not know yet.
        /// Must run in Revit API context.
        /// </summary>
        public static void Publish(UIApplication uiApplication, ContextMenuCatalog catalog, ILogger logger)
        {
            _uiApplication = uiApplication;
            _logger = logger;
            _catalog = catalog;
            Availabilities.Clear();
            ReportedFailures.Clear();

            foreach (var title in catalog.Titles)
                LoadAvailabilities(catalog.NodesOf(title));

            catalog.RegisterNewTitles(
                RegisteredTitles,
                title => uiApplication.RegisterContextMenu(title, new Creator(title)),
                logger);

            if (catalog.CommandCount > CommandCountWarningThreshold)
            {
                logger.Warning(
                    $"pyRevit adds {catalog.CommandCount} commands to the right-click menu. Revit enables " +
                    "only about 200 context menu commands, shared with other add-ins, and greys out the rest.");
            }
        }

        private static void LoadAvailabilities(IEnumerable<ContextMenuNode> nodes)
        {
            foreach (var node in nodes)
            {
                if (node is ContextMenuSubmenuNode submenu)
                    LoadAvailabilities(submenu.Children);
                else if (node is ContextMenuCommandNode command && command.AvailabilityClassName != null)
                    Availabilities[command] = CreateAvailability(command);
            }
        }

        private static IExternalCommandAvailability? CreateAvailability(ContextMenuCommandNode command)
        {
            try
            {
                var type = Assembly.LoadFrom(command.AssemblyPath)
                    .GetType(command.AvailabilityClassName!, throwOnError: true)!;
                return (IExternalCommandAvailability?)Activator.CreateInstance(type);
            }
            catch (Exception ex)
            {
                _logger?.Error(
                    $"Hiding context menu item '{command.Title}' because its context can't be loaded. " +
                    $"Exception: {ex.Message}");
                return null;
            }
        }

        private static void Fill(RevitContextMenu menu, IEnumerable<ContextMenuNode> nodes)
        {
            foreach (var node in nodes)
            {
                switch (node)
                {
                    case ContextMenuSeparatorNode _:
                        menu.AddItem(new SeparatorItem());
                        break;
                    case ContextMenuSubmenuNode submenu:
                        var child = new RevitContextMenu();
                        Fill(child, submenu.Children);
                        menu.AddItem(new SubMenuItem(submenu.Title, child));
                        break;
                    case ContextMenuCommandNode command:
                        var item = new CommandMenuItem(command.Title, command.ClassName, command.AssemblyPath);
                        if (!string.IsNullOrWhiteSpace(command.ToolTip))
                            item.SetToolTip(command.ToolTip);
                        menu.AddItem(item);
                        break;
                }
            }
        }

        private static CategorySet SelectedCategories(UIApplication uiApplication)
        {
            var categories = uiApplication.Application.Create.NewCategorySet();
            var uiDocument = uiApplication.ActiveUIDocument;
            if (uiDocument == null)
                return categories;

            var seen = new HashSet<ElementId>();
            foreach (var elementId in uiDocument.Selection.GetElementIds())
            {
                var category = uiDocument.Document.GetElement(elementId)?.Category;
                if (category != null && seen.Add(category.Id))
                    categories.Insert(category);
            }

            return categories;
        }

        private static void ReportOnce(string key, string message)
        {
            if (ReportedFailures.Add(key))
                _logger?.Error(message);
        }

        private sealed class Creator : IContextMenuCreator
        {
            private readonly string _title;

            public Creator(string title)
            {
                _title = title;
            }

            public void BuildContextMenu(RevitContextMenu menu)
            {
                try
                {
                    var uiApplication = _uiApplication;
                    if (uiApplication == null)
                        return;

                    var selectedCategories = new Lazy<CategorySet>(() => SelectedCategories(uiApplication));
                    Fill(menu, ContextMenuVisibility.Prune(
                        _catalog.NodesOf(_title),
                        command => IsAvailable(uiApplication, command, selectedCategories)));
                }
                catch (Exception ex)
                {
                    ReportOnce(_title, $"Failed to build context menu '{_title}'. Exception: {ex.Message}");
                }
            }

            private static bool IsAvailable(
                UIApplication uiApplication,
                ContextMenuCommandNode command,
                Lazy<CategorySet> selectedCategories)
            {
                if (command.AvailabilityClassName == null)
                    return true;

                if (!Availabilities.TryGetValue(command, out var availability) || availability == null)
                    return false;

                try
                {
                    return availability.IsCommandAvailable(uiApplication, selectedCategories.Value);
                }
                catch (Exception ex)
                {
                    ReportOnce(
                        command.ClassName,
                        $"Hiding context menu item '{command.Title}' because its context check failed. " +
                        $"Exception: {ex.Message}");
                    return false;
                }
            }
        }
    }
}
#endif
