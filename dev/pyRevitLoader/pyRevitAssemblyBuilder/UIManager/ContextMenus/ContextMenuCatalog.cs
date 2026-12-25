#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using pyRevitAssemblyBuilder.SessionManager;

namespace pyRevitAssemblyBuilder.UIManager.ContextMenus
{
    /// <summary>
    /// The flyouts one session load contributes to Revit's right-click menu, keyed by title.
    /// Bundles and flagged ribbon buttons with the same title share a flyout, where the entries of
    /// every bundle come before the flagged buttons, whatever order the extensions loaded in.
    /// </summary>
    internal sealed class ContextMenuCatalog
    {
        private readonly List<string> _titles = new List<string>();
        private readonly Dictionary<string, List<ContextMenuNode>> _bundleNodes =
            new Dictionary<string, List<ContextMenuNode>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<ContextMenuNode>> _buttonNodes =
            new Dictionary<string, List<ContextMenuNode>>(StringComparer.Ordinal);

        public IReadOnlyList<string> Titles => _titles;

        public int CommandCount => _titles.Sum(title => ContextMenuVisibility.CountCommands(NodesOf(title)));

        /// <summary>
        /// Adds a bundle's entries to the flyout with this title. A bundle without commands adds
        /// nothing, so it never causes a flyout to be registered.
        /// </summary>
        public void Add(string title, IReadOnlyList<ContextMenuNode> nodes)
        {
            AddTo(_bundleNodes, title, nodes);
        }

        /// <summary>
        /// Adds flagged ribbon buttons to the flyout with this title, after its bundle entries.
        /// </summary>
        public void AddFlaggedButtons(string title, IReadOnlyList<ContextMenuNode> nodes)
        {
            AddTo(_buttonNodes, title, nodes);
        }

        public IReadOnlyList<ContextMenuNode> NodesOf(string title)
        {
            var nodes = new List<ContextMenuNode>();
            if (_bundleNodes.TryGetValue(title, out var bundleNodes))
                AppendGroup(nodes, bundleNodes);
            if (_buttonNodes.TryGetValue(title, out var buttonNodes))
                AppendGroup(nodes, buttonNodes);
            return nodes;
        }

        private void AddTo(
            Dictionary<string, List<ContextMenuNode>> menus,
            string title,
            IReadOnlyList<ContextMenuNode> nodes)
        {
            if (string.IsNullOrWhiteSpace(title) || ContextMenuVisibility.CountCommands(nodes) == 0)
                return;

            if (!_titles.Contains(title, StringComparer.Ordinal))
                _titles.Add(title);

            if (!menus.TryGetValue(title, out var group))
                menus.Add(title, group = new List<ContextMenuNode>());

            AppendGroup(group, nodes);
        }

        private static void AppendGroup(List<ContextMenuNode> target, IReadOnlyList<ContextMenuNode> nodes)
        {
            if (target.Count > 0)
                target.Add(new ContextMenuSeparatorNode());

            target.AddRange(nodes);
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
