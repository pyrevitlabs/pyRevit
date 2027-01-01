#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Collections.Specialized;
using System.Linq;
using Autodesk.Windows;

namespace pyRevitAssemblyBuilder.UIManager
{
    /// <summary>
    /// Tracks the panels pyRevit inserted into native Revit tabs and the visibility handlers attached to
    /// those tabs so a reload can undo them.
    /// </summary>
    /// <remarks>
    /// Invariant: thread-safe. <see cref="Clear"/> must run before a session rebuilds the UI, otherwise
    /// a reload duplicates panels and leaves stale <see cref="INotifyPropertyChanged"/> subscriptions.
    /// </remarks>
    public static class NativeTabPanelRegistry
    {
        private static readonly object SyncRoot = new object();
        private static readonly List<Entry> Entries = new List<Entry>();
        private static readonly List<Action> Cleanups = new List<Action>();

        /// <summary>
        /// Records an action that <see cref="Clear"/> runs to release a subscription not tied to a single
        /// panel, such as the Revit selection-changed handler.
        /// </summary>
        public static void RegisterCleanup(Action cleanup)
        {
            lock (SyncRoot)
                Cleanups.Add(cleanup);
        }

        private sealed class Entry
        {
            public Entry(
                RibbonTab tab,
                RibbonPanel panel,
                PropertyChangedEventHandler handler,
                NotifyCollectionChangedEventHandler collectionHandler,
                PropertyChangedEventHandler panelHandler)
            {
                Tab = tab;
                Panel = panel;
                Handler = handler;
                CollectionHandler = collectionHandler;
                PanelHandler = panelHandler;
            }

            public RibbonTab Tab { get; }
            public RibbonPanel Panel { get; }
            public PropertyChangedEventHandler Handler { get; }
            public NotifyCollectionChangedEventHandler CollectionHandler { get; }
            public PropertyChangedEventHandler PanelHandler { get; }
        }

        /// <summary>
        /// Records an inserted panel together with the handlers subscribed to its tab, the tab's panel
        /// collection and the panel itself.
        /// </summary>
        public static void Register(
            RibbonTab tab,
            RibbonPanel panel,
            PropertyChangedEventHandler handler,
            NotifyCollectionChangedEventHandler collectionHandler,
            PropertyChangedEventHandler panelHandler)
        {
            lock (SyncRoot)
                Entries.Add(new Entry(tab, panel, handler, collectionHandler, panelHandler));
        }

        /// <summary>
        /// Unsubscribes every handler, removes the registered panels and any panel whose id starts with
        /// <see cref="NativeTabPanelNaming.PanelIdPrefix"/> from the native target tabs, and empties the
        /// hidden staging tab.
        /// </summary>
        public static void Clear()
        {
            lock (SyncRoot)
            {
                foreach (var entry in Entries)
                {
                    try
                    {
                        entry.Tab.PropertyChanged -= entry.Handler;
                        entry.Tab.Panels.CollectionChanged -= entry.CollectionHandler;
                        entry.Panel.PropertyChanged -= entry.PanelHandler;
                        entry.Tab.Panels.Remove(entry.Panel);
                    }
                    catch
                    {
                    }
                }

                Entries.Clear();

                foreach (var cleanup in Cleanups)
                {
                    try
                    {
                        cleanup();
                    }
                    catch
                    {
                    }
                }

                Cleanups.Clear();
                RemoveTaggedPanelsFromTargetTabs();
                ClearStagingTab();
            }
        }

        private static void RemoveTaggedPanelsFromTargetTabs()
        {
            var tabs = ComponentManager.Ribbon?.Tabs;
            if (tabs == null)
                return;

            var targetIds = pyRevitExtensionParser.NativeTabRegistry.NativeTabTargets.Values
                .SelectMany(ids => ids)
                .ToList();

            foreach (var tab in tabs.Where(t => t != null && targetIds.Contains(t.Id, StringComparer.OrdinalIgnoreCase)).ToList())
            {
                foreach (var panel in tab.Panels.OfType<RibbonPanel>().Where(IsNativePanel).ToList())
                    tab.Panels.Remove(panel);
            }
        }

        private static void ClearStagingTab()
        {
            var stagingTab = ComponentManager.Ribbon?.Tabs
                .FirstOrDefault(t => t != null && t.Id == UIManagerConstants.NativeStagingTabName);
            if (stagingTab == null)
                return;

            stagingTab.Panels.Clear();
            stagingTab.IsVisible = false;
        }

        private static bool IsNativePanel(RibbonPanel panel)
        {
            return panel.Source?.Id?.StartsWith(NativeTabPanelNaming.PanelIdPrefix, StringComparison.Ordinal) == true;
        }
    }
}
