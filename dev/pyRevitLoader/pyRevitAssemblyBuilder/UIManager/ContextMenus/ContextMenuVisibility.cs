#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace pyRevitAssemblyBuilder.UIManager.ContextMenus
{
    /// <summary>
    /// Reduces a menu to what one right-click should show.
    /// </summary>
    internal static class ContextMenuVisibility
    {
        /// <summary>
        /// Drops unavailable commands, then every submenu left without a command and every separator
        /// that would lead, trail or repeat.
        /// </summary>
        public static List<ContextMenuNode> Prune(
            IEnumerable<ContextMenuNode> nodes,
            Func<ContextMenuCommandNode, bool> isAvailable)
        {
            var shown = new List<ContextMenuNode>();
            ContextMenuSeparatorNode? pendingSeparator = null;

            foreach (var node in nodes)
            {
                if (node is ContextMenuSeparatorNode separator)
                {
                    if (shown.Count > 0)
                        pendingSeparator = separator;
                    continue;
                }

                var kept = Keep(node, isAvailable);
                if (kept == null)
                    continue;

                if (pendingSeparator != null)
                {
                    shown.Add(pendingSeparator);
                    pendingSeparator = null;
                }

                shown.Add(kept);
            }

            return shown;
        }

        /// <summary>Counts the commands of a menu, including those in its submenus.</summary>
        public static int CountCommands(IEnumerable<ContextMenuNode> nodes)
        {
            return nodes.Sum(node => node switch
            {
                ContextMenuCommandNode _ => 1,
                ContextMenuSubmenuNode submenu => CountCommands(submenu.Children),
                _ => 0
            });
        }

        private static ContextMenuNode? Keep(ContextMenuNode node, Func<ContextMenuCommandNode, bool> isAvailable)
        {
            switch (node)
            {
                case ContextMenuCommandNode command:
                    return isAvailable(command) ? command : null;
                case ContextMenuSubmenuNode submenu:
                    var children = Prune(submenu.Children, isAvailable);
                    return children.Count > 0 ? new ContextMenuSubmenuNode(submenu.Title, children) : null;
                default:
                    return null;
            }
        }
    }
}
