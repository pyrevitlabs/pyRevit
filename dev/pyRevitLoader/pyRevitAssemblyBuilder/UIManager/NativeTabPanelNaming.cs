#nullable enable
using System;
using System.Collections.Generic;
using System.Text;

namespace pyRevitAssemblyBuilder.UIManager
{
    /// <summary>
    /// Names and positions panels that pyRevit adds to native Revit tabs.
    /// </summary>
    /// <remarks>
    /// Invariant: free of Revit and AdWindows references so it stays unit testable on any host.
    /// </remarks>
    public static class NativeTabPanelNaming
    {
        /// <summary>
        /// Prefix of every panel id pyRevit gives a panel inserted into a native Revit tab.
        /// </summary>
        public const string PanelIdPrefix = "pyrev_";

        private const string ExtensionSuffix = ".extension";
        private const string PanelSuffix = ".panel";

        /// <summary>
        /// Builds the panel id <c>pyrev_&lt;extension&gt;_&lt;panel&gt;</c>.
        /// </summary>
        /// <remarks>
        /// Both parts are lowercased, stripped of their <c>.extension</c> / <c>.panel</c> suffix and every
        /// character outside <c>[a-z0-9-]</c> becomes <c>_</c>. Hyphens are kept so names that differ only
        /// by <c>-</c> versus <c>_</c> stay distinct, and two extensions with a same-named panel never share an id.
        /// </remarks>
        public static string BuildPanelId(string extensionName, string panelName)
        {
            return PanelIdPrefix
                + Sanitize(extensionName, ExtensionSuffix)
                + "_"
                + Sanitize(panelName, PanelSuffix);
        }

        /// <summary>
        /// Returns the index at which a panel should be inserted among the existing native panels.
        /// </summary>
        /// <param name="existingPanels">Id and title of each panel currently in the tab, in order.</param>
        /// <param name="beforeTarget">Panel id or title to insert before, or null.</param>
        /// <param name="afterTarget">Panel id or title to insert after, or null.</param>
        /// <returns>The index before or after the matched panel (matched by id or title, case-insensitive;
        /// <paramref name="beforeTarget"/> wins over <paramref name="afterTarget"/>), or the panel count
        /// (append) when there is no directive or the target is not found.</returns>
        public static int ComputeInsertIndex(
            IReadOnlyList<(string Id, string Title)> existingPanels,
            string? beforeTarget,
            string? afterTarget)
        {
            var count = existingPanels.Count;

            var beforeIndex = IndexOf(existingPanels, beforeTarget);
            if (beforeIndex >= 0)
                return beforeIndex;

            var afterIndex = IndexOf(existingPanels, afterTarget);
            return afterIndex >= 0 ? afterIndex + 1 : count;
        }

        /// <summary>
        /// Returns true when a ribbon panel id was produced by the Revit API for a regular pyRevit panel
        /// (<c>CustomCtrl_%tab%name</c>), as opposed to a native Revit panel.
        /// </summary>
        public static bool IsRegularPanelId(string? panelId)
        {
            return !string.IsNullOrEmpty(panelId) && panelId!.IndexOf('%') >= 0;
        }

        /// <summary>
        /// Orders panels so every panel is placed after the sibling its <c>before:</c> or <c>after:</c>
        /// directive targets, which lets chained directives resolve regardless of declaration order.
        /// </summary>
        /// <param name="items">Panels in declaration order.</param>
        /// <param name="keys">Names (name, title, id) a directive may use to reference the panel.</param>
        /// <param name="target">The directive target of the panel, or null.</param>
        /// <returns>The panels with targets first. Panels whose target is not a sibling keep their relative
        /// order; a cycle is broken at the first panel reached, so no panel is dropped.</returns>
        public static List<T> OrderByDirectiveTargets<T>(
            IReadOnlyList<T> items,
            Func<T, IEnumerable<string>> keys,
            Func<T, string?> target)
        {
            var result = new List<T>(items.Count);
            var state = new int[items.Count];

            void Visit(int index)
            {
                if (state[index] != 0)
                    return;

                state[index] = 1;
                var sibling = FindSibling(items, keys, index, target(items[index]));
                if (sibling >= 0)
                    Visit(sibling);
                state[index] = 2;
                result.Add(items[index]);
            }

            for (var i = 0; i < items.Count; i++)
                Visit(i);

            return result;
        }

        /// <summary>
        /// Returns the ribbon id of the sibling panel a directive target names, or the target unchanged.
        /// </summary>
        /// <remarks>
        /// Must agree with <see cref="OrderByDirectiveTargets{T}"/>: pass the same items in the same order and
        /// the same keys, so the sibling placed first is the one the returned id points at.
        /// </remarks>
        /// <param name="items">Panels in declaration order.</param>
        /// <param name="keys">Names (name, title, id) a directive may use to reference the panel.</param>
        /// <param name="id">The ribbon id the panel gets when inserted.</param>
        /// <param name="index">Index in <paramref name="items"/> of the panel that owns the directive.</param>
        /// <param name="target">The directive target of that panel, or null.</param>
        /// <returns>The id of the matched sibling. A native panel, an unknown name, the panel itself and null
        /// are not siblings and are returned as given.</returns>
        public static string? ResolveDirectiveTarget<T>(
            IReadOnlyList<T> items,
            Func<T, IEnumerable<string>> keys,
            Func<T, string> id,
            int index,
            string? target)
        {
            var sibling = FindSibling(items, keys, index, target);
            return sibling >= 0 ? id(items[sibling]) : target;
        }

        private static int FindSibling<T>(
            IReadOnlyList<T> items,
            Func<T, IEnumerable<string>> keys,
            int from,
            string? wanted)
        {
            if (string.IsNullOrWhiteSpace(wanted))
                return -1;

            var name = wanted!.Trim();
            for (var i = 0; i < items.Count; i++)
            {
                if (i == from)
                    continue;
                foreach (var key in keys(items[i]))
                {
                    if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
                        return i;
                }
            }

            return -1;
        }

        private static int IndexOf(IReadOnlyList<(string Id, string Title)> panels, string? target)
        {
            if (string.IsNullOrWhiteSpace(target))
                return -1;

            var wanted = target!.Trim();
            for (var i = 0; i < panels.Count; i++)
            {
                if (string.Equals(panels[i].Id, wanted, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(panels[i].Title, wanted, StringComparison.OrdinalIgnoreCase))
                    return i;
            }

            return -1;
        }

        private static string Sanitize(string? value, string suffix)
        {
            var text = (value ?? string.Empty).Trim();
            if (text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                text = text.Substring(0, text.Length - suffix.Length);

            var builder = new StringBuilder(text.Length);
            foreach (var character in text.ToLowerInvariant())
            {
                var isAllowed = (character >= 'a' && character <= 'z') || (character >= '0' && character <= '9') || character == '-';
                builder.Append(isAllowed ? character : '_');
            }

            return builder.ToString();
        }
    }
}
