using System;
using System.Collections.Generic;

namespace pyRevitExtensionParser
{
    /// <summary>
    /// Maps reserved <c>.tab</c> folder names to the native Revit ribbon tabs they extend.
    /// </summary>
    /// <remarks>
    /// A reserved tab folder never creates a pyRevit tab; its panels are inserted into the native
    /// tabs listed here. Names are matched case-insensitively.
    /// </remarks>
    public static class NativeTabRegistry
    {
        private static readonly IReadOnlyList<string> NoTargets = new List<string>().AsReadOnly();

        /// <summary>
        /// Gets the reserved tab folder name mapped to the AdWindows tab ids it targets.
        /// </summary>
        public static IReadOnlyDictionary<string, IReadOnlyList<string>> NativeTabTargets { get; } =
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
            {
                { "Modify", new List<string> { "Modify", "Second_Modify" }.AsReadOnly() }
            };

        /// <summary>
        /// Determines whether a tab folder name (without the <c>.tab</c> suffix) is reserved for a native tab.
        /// </summary>
        /// <param name="tabName">Tab name, case-insensitive.</param>
        public static bool IsReservedTab(string tabName)
        {
            return !string.IsNullOrEmpty(tabName) && NativeTabTargets.ContainsKey(tabName);
        }

        /// <summary>
        /// Gets the native tab ids a reserved tab extends.
        /// </summary>
        /// <param name="tabName">Tab name, case-insensitive.</param>
        /// <returns>The target tab ids, or an empty list when the name is not reserved.</returns>
        public static IReadOnlyList<string> GetTargetTabIds(string tabName)
        {
            if (!string.IsNullOrEmpty(tabName) && NativeTabTargets.TryGetValue(tabName, out var ids))
                return ids;
            return NoTargets;
        }
    }
}
