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
