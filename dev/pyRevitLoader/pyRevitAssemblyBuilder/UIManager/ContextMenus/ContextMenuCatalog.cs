#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using pyRevitAssemblyBuilder.SessionManager;

namespace pyRevitAssemblyBuilder.UIManager.ContextMenus
{
    /// <summary>
    /// The flyouts one session load contributes to Revit's right-click menu, keyed by title.
    /// Bundles with the same title share a flyout.
    /// </summary>
    internal sealed class ContextMenuCatalog
    {
        private readonly List<string> _titles = new List<string>();
        private readonly Dictionary<string, List<ContextMenuNode>> _menus =
            new Dictionary<string, List<ContextMenuNode>>(StringComparer.Ordinal);

        public IReadOnlyList<string> Titles => _titles;

        public int CommandCount => _menus.Values.Sum(ContextMenuVisibility.CountCommands);

        /// <summary>
        /// Adds a bundle's entries to the flyout with this title. A bundle without commands adds
        /// nothing, so it never causes a flyout to be registered.
        /// </summary>
        public void Add(string title, IReadOnlyList<ContextMenuNode> nodes)
        {
            if (string.IsNullOrWhiteSpace(title) || ContextMenuVisibility.CountCommands(nodes) == 0)
                return;

            if (_menus.TryGetValue(title, out var existing))
            {
                existing.Add(new ContextMenuSeparatorNode());
                existing.AddRange(nodes);
                return;
            }

            _titles.Add(title);
            _menus.Add(title, new List<ContextMenuNode>(nodes));
        }

        public IReadOnlyList<ContextMenuNode> NodesOf(string title)
        {
            return _menus.TryGetValue(title, out var nodes)
                ? nodes
                : (IReadOnlyList<ContextMenuNode>)Array.Empty<ContextMenuNode>();
        }

        /// <summary>
        /// Registers the flyouts that are not registered yet and remembers them in
        /// <paramref name="registeredTitles"/>. A title whose registration throws is retried on the next call.
        /// </summary>
        /// <remarks>
        /// Invariant: a title is registered at most once per Revit session. Revit accepts a repeated
        /// registration and then shows every item twice, and it has no way to unregister.
        /// </remarks>
        public void RegisterNewTitles(ISet<string> registeredTitles, Action<string> register, ILogger logger)
        {
            foreach (var title in _titles.Where(title => !registeredTitles.Contains(title)))
            {
                try
                {
                    register(title);
                    registeredTitles.Add(title);
                }
                catch (Exception ex)
                {
                    logger.Error($"Failed to register context menu '{title}'. Exception: {ex.Message}");
                }
            }
        }
    }
}
