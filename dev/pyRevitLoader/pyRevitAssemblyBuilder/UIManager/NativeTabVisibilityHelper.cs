#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace pyRevitAssemblyBuilder.UIManager
{
    /// <summary>
    /// Decides whether a panel contributed to a native Revit tab is shown for the current selection.
    /// </summary>
    /// <remarks>
    /// Invariant: free of Revit and AdWindows references so the rule stays unit testable on any host.
    /// </remarks>
    public static class NativeTabVisibilityHelper
    {
        private const string CategoryPrefix = "OST_";

        /// <summary>
        /// Returns whether a native tab panel should be visible.
        /// </summary>
        /// <param name="isContextualTab">Whether the native tab is currently the contextual (selection) tab.</param>
        /// <param name="tabTitle">The current tab title, for example <c>Modify | Walls</c>.</param>
        /// <param name="filterCategories">Category names declared by the panel; null or empty shows the panel for any selection.</param>
        /// <param name="selectedCategoryNames">Localized category names and BuiltInCategory names of the selected elements.</param>
        /// <returns>False outside the contextual tab. Otherwise true without a filter, or when a filter entry
        /// matches a selected name or the title suffix after the last <c>|</c>. A leading <c>OST_</c> is ignored
        /// and comparison is case-insensitive.</returns>
        public static bool ShouldShowPanel(
            bool isContextualTab,
            string? tabTitle,
            IReadOnlyList<string>? filterCategories,
            IReadOnlyList<string>? selectedCategoryNames)
        {
            if (!isContextualTab)
                return false;

            var filter = Normalize(filterCategories);
            if (filter.Count == 0)
                return true;

            var candidates = new HashSet<string>(Normalize(selectedCategoryNames), StringComparer.OrdinalIgnoreCase);
            var titleSuffix = GetTitleSuffix(tabTitle);
            if (titleSuffix.Length > 0)
                candidates.Add(titleSuffix);

            return filter.Any(candidates.Contains);
        }

        private static string GetTitleSuffix(string? tabTitle)
        {
            if (string.IsNullOrWhiteSpace(tabTitle))
                return string.Empty;

            var separator = tabTitle!.LastIndexOf('|');
            if (separator < 0)
                return string.Empty;

            return StripPrefix(tabTitle.Substring(separator + 1));
        }

        private static List<string> Normalize(IReadOnlyList<string>? names)
        {
            if (names == null)
                return new List<string>();

            return names
                .Select(StripPrefix)
                .Where(name => name.Length > 0)
                .ToList();
        }

        private static string StripPrefix(string? name)
        {
            var trimmed = (name ?? string.Empty).Trim();
            return trimmed.StartsWith(CategoryPrefix, StringComparison.OrdinalIgnoreCase)
                ? trimmed.Substring(CategoryPrefix.Length)
                : trimmed;
        }
    }
}
