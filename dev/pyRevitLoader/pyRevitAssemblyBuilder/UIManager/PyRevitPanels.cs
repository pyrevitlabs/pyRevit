#nullable enable
using System;
using System.Collections.Generic;

namespace pyRevitAssemblyBuilder.UIManager
{
    /// <summary>
    /// Remembers the ribbon panels that pyRevit created, by the id Revit gave them.
    /// </summary>
    /// <remarks>
    /// The tag on a tab does not tell whose panels it holds: an extension can add its panels to a tab
    /// of Revit, such as Modify, or to one that another add-in created. Those panels are not pyRevit's
    /// to hide or repaint.
    ///
    /// Static, because the panels stay in the ribbon while every reload starts a new session manager.
    /// </remarks>
    internal static class PyRevitPanels
    {
        private static readonly object SyncRoot = new object();
        private static readonly HashSet<string> Ids = new HashSet<string>(StringComparer.Ordinal);

        internal static void Add(string? panelId)
        {
            if (string.IsNullOrEmpty(panelId))
                return;
            lock (SyncRoot)
                Ids.Add(panelId!);
        }

        internal static bool Contains(string? panelId)
        {
            if (string.IsNullOrEmpty(panelId))
                return false;
            lock (SyncRoot)
                return Ids.Contains(panelId!);
        }

        internal static void Clear()
        {
            lock (SyncRoot)
                Ids.Clear();
        }
    }
}
