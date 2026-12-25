#nullable enable
using System.Collections.Generic;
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
        /// Makes a title safe to show in a Revit menu: line breaks meant for ribbon buttons become
        /// spaces, and <c>&amp;</c> is doubled because the menu reads a single one as a keyboard mnemonic.
        /// </summary>
        public static string MenuText(string title)
        {
            return title.Replace("\r\n", " ").Replace('\n', ' ').Replace("&", "&&").Trim();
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
