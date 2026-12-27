#nullable enable
using System.Collections.Generic;
using System.Linq;
using pyRevitAssemblyBuilder.AssemblyMaker;
using pyRevitAssemblyBuilder.SessionManager;
using pyRevitAssemblyBuilder.UIManager.Buttons;
using pyRevitExtensionParser;
using static pyRevitExtensionParser.ExtensionParser;

namespace pyRevitAssemblyBuilder.UIManager.ContextMenus
{
    /// <summary>
    /// Turns the bundles inside a <c>.contextmenu</c> bundle into menu entries, applying the same
    /// layout, beta and Revit version rules as the ribbon.
    /// </summary>
    internal static class ContextMenuModelBuilder
    {
        public static List<ContextMenuNode> Build(
            ParsedComponent container,
            BuildSettings settings,
            string assemblyPath,
            ILogger? logger = null)
        {
            var nodes = new List<ContextMenuNode>();
            var children = ComponentSupportUtils.GetVisibleButtonGroupChildren(
                container.Children, settings.CurrentVersion, settings.LoadBeta, logger);

            foreach (var child in children)
            {
                switch (child.Type)
                {
                    case CommandComponentType.Separator:
                        nodes.Add(new ContextMenuSeparatorNode());
                        break;
                    case CommandComponentType.PushButton:
                    case CommandComponentType.UrlButton:
                    case CommandComponentType.InvokeButton:
                        nodes.Add(CreateCommand(child, assemblyPath));
                        break;
                    case CommandComponentType.PullDown:
                        nodes.Add(new ContextMenuSubmenuNode(
                            MenuText(GetComponentTitle(child)),
                            Build(child, settings, assemblyPath, logger)));
                        break;
                    default:
                        logger?.Warning(
                            $"Skipping '{child.DisplayName}' in context menu '{container.DisplayName}': " +
                            "only push, URL and invoke buttons and pulldowns can be in a context menu.");
                        break;
                }
            }

            return ContextMenuVisibility.Prune(nodes, _ => true);
        }

        /// <summary>
        /// Collects the ribbon buttons whose bundle sets <c>context_menu</c>, grouped by flyout title in
        /// the order the ribbon shows them. A flyout is named by the key's text, or after the button's
        /// tab when the key is <c>true</c>.
        /// </summary>
        /// <remarks>
        /// Invariant: a button gets a menu item only when the ribbon shows it, so the layout, beta and
        /// Revit version rules of every bundle above it apply. Bundles inside a <c>.contextmenu</c> bundle
        /// are not visited: at the extension root they are in the menu already, and inside a tab the
        /// ribbon skips the whole bundle.
        /// </remarks>
        public static List<(string Title, List<ContextMenuNode> Nodes)> CollectFlaggedButtons(
            IEnumerable<ParsedComponent>? extensionChildren,
            BuildSettings settings,
            string assemblyPath,
            ILogger? logger = null)
        {
            var groups = new List<(string Title, List<ContextMenuNode> Nodes)>();

            foreach (var tab in extensionChildren ?? Enumerable.Empty<ParsedComponent>())
            {
                if (tab?.Type != CommandComponentType.Tab || !IsShown(tab, settings, logger))
                    continue;

                if (tab.InContextMenu)
                    WarnNotAMenuCommand(tab, logger);

                CollectFlaggedButtons(tab, MenuText(GetComponentTitle(tab)), settings, assemblyPath, logger, groups);
            }

            return groups;
        }

        /// <summary>
        /// Makes a title safe to show in a Revit menu: line breaks meant for ribbon buttons become
        /// spaces, and <c>&amp;</c> is doubled because the menu reads a single one as a keyboard mnemonic.
        /// </summary>
        public static string MenuText(string title)
        {
            return title.Replace("\r\n", " ").Replace('\n', ' ').Replace("&", "&&").Trim();
        }

        private static void CollectFlaggedButtons(
            ParsedComponent parent,
            string tabTitle,
            BuildSettings settings,
            string assemblyPath,
            ILogger? logger,
            List<(string Title, List<ContextMenuNode> Nodes)> groups)
        {
            foreach (var child in parent.Children ?? Enumerable.Empty<ParsedComponent>())
            {
                if (child == null
                    || child.Type == CommandComponentType.Separator
                    || child.Type == CommandComponentType.ContextMenu
                    || !IsShown(child, settings, logger))
                    continue;

                if (child.InContextMenu)
                {
                    if (IsMenuCommand(child.Type))
                        AddToGroup(groups, FlyoutTitle(child, tabTitle), CreateCommand(child, assemblyPath));
                    else
                        WarnNotAMenuCommand(child, logger);
                }

                CollectFlaggedButtons(child, tabTitle, settings, assemblyPath, logger, groups);
            }
        }

        private static void WarnNotAMenuCommand(ParsedComponent component, ILogger? logger)
        {
            logger?.Warning(
                $"Ignoring 'context_menu' on '{component.DisplayName}': " +
                "only push, URL and invoke buttons can be added to the context menu.");
        }

        private static bool IsShown(ParsedComponent component, BuildSettings settings, ILogger? logger)
        {
            return ComponentSupportUtils.IsSupported(component, settings.CurrentVersion, settings.LoadBeta, logger);
        }

        private static bool IsMenuCommand(CommandComponentType type)
        {
            return type == CommandComponentType.PushButton
                || type == CommandComponentType.UrlButton
                || type == CommandComponentType.InvokeButton;
        }

        private static string FlyoutTitle(ParsedComponent button, string tabTitle)
        {
            return string.IsNullOrWhiteSpace(button.ContextMenuTitle) ? tabTitle : MenuText(button.ContextMenuTitle!);
        }

        private static void AddToGroup(
            List<(string Title, List<ContextMenuNode> Nodes)> groups,
            string title,
            ContextMenuNode node)
        {
            var group = groups.FirstOrDefault(existing => existing.Title == title);
            if (group.Nodes == null)
            {
                group = (title, new List<ContextMenuNode>());
                groups.Add(group);
            }

            group.Nodes.Add(node);
        }

        private static ContextMenuCommandNode CreateCommand(ParsedComponent component, string assemblyPath)
        {
            var title = MenuText(GetComponentTitle(component));
            if (component.HasConfigScript)
                title = $"{title} {UIManagerConstants.ConfigScriptTitlePostfix}";

            var className = RoslynCommandTypeGenerator.SanitizeClassName(component.UniqueId);

            return new ContextMenuCommandNode(
                title,
                className,
                assemblyPath,
                AvailabilityBinding.ForContext(className, component.Context),
                GetComponentTooltip(component));
        }
    }
}
