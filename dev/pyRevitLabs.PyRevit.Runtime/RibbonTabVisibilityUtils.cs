using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace PyRevitLabs.PyRevit.Runtime {
    /// <summary>
    /// Hides ribbon tabs by intercepting PropertyChanged on each target
    /// RibbonTab data object. When Revit sets IsVisible=true during a
    /// view switch, the callback fires synchronously and overrides it
    /// back to false — before the WPF layout pass renders.
    /// Tabs added to the ribbon or retitled while hiding is active, such as
    /// tabs built later during startup, are hidden when their title is listed.
    /// A hidden tab is shown again when it gets a title that is not listed.
    ///
    /// Called from MinifyUI smartbutton via pyrevit.runtime.types.
    /// </summary>
    public static class RibbonTabVisibilityUtils {
        public static bool IsHidingTabs { get; private set; }

        private static HashSet<string> _hiddenTabTitles = new HashSet<string>();
        private static HashSet<Autodesk.Windows.RibbonTab> _watchedTabs
            = new HashSet<Autodesk.Windows.RibbonTab>();
        private static HashSet<Autodesk.Windows.RibbonTab> _hiddenTabs
            = new HashSet<Autodesk.Windows.RibbonTab>();
        private static ObservableCollection<Autodesk.Windows.RibbonTab> _ribbonTabs;

        public static void StartHidingTabs(IEnumerable<string> tabTitles) {
            StartHidingTabs(tabTitles, Autodesk.Windows.ComponentManager.Ribbon.Tabs);
        }

        internal static void StartHidingTabs(
                IEnumerable<string> tabTitles,
                ObservableCollection<Autodesk.Windows.RibbonTab> ribbonTabs) {
            StopHidingTabs();

            _hiddenTabTitles = new HashSet<string>(tabTitles);
            if (_hiddenTabTitles.Count == 0)
                return;

            IsHidingTabs = true;

            _ribbonTabs = ribbonTabs;
            _ribbonTabs.CollectionChanged += OnTabsCollectionChanged;
            foreach (var tab in _ribbonTabs)
                WatchTab(tab);
        }

        public static void StopHidingTabs() {
            if (_ribbonTabs != null)
                _ribbonTabs.CollectionChanged -= OnTabsCollectionChanged;
            _ribbonTabs = null;

            foreach (var tab in _watchedTabs) {
                try {
                    var inpc = tab as INotifyPropertyChanged;
                    if (inpc != null)
                        inpc.PropertyChanged -= OnTabPropertyChanged;
                }
                catch { }
            }
            foreach (var tab in _hiddenTabs) {
                try {
                    tab.IsVisible = true;
                }
                catch { }
            }
            _watchedTabs.Clear();
            _hiddenTabs.Clear();
            _hiddenTabTitles.Clear();
            IsHidingTabs = false;
        }

        private static void WatchTab(Autodesk.Windows.RibbonTab tab) {
            var inpc = tab as INotifyPropertyChanged;
            if (inpc != null && _watchedTabs.Add(tab))
                inpc.PropertyChanged += OnTabPropertyChanged;
            ApplyVisibility(tab);
        }

        private static void ApplyVisibility(Autodesk.Windows.RibbonTab tab) {
            if (_hiddenTabTitles.Contains(tab.Title)) {
                if (tab.IsVisible) {
                    _hiddenTabs.Add(tab);
                    tab.IsVisible = false;
                }
            }
            else if (_hiddenTabs.Remove(tab)) {
                tab.IsVisible = true;
            }
        }

        private static void OnTabsCollectionChanged(
                object sender,
                NotifyCollectionChangedEventArgs e) {
            if (e.NewItems == null) return;
            foreach (Autodesk.Windows.RibbonTab tab in e.NewItems)
                WatchTab(tab);
        }

        private static void OnTabPropertyChanged(
                object sender,
                PropertyChangedEventArgs e) {
            if (!IsHidingTabs) return;
            if (e.PropertyName != "IsVisible" && e.PropertyName != "Title") return;

            var tab = sender as Autodesk.Windows.RibbonTab;
            if (tab != null)
                ApplyVisibility(tab);
        }
    }
}
