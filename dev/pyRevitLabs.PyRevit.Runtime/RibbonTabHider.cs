using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace PyRevitLabs.PyRevit.Runtime {
    /// <summary>
    /// The hiding behind <see cref="RibbonTabVisibilityUtils"/>, which binds it to the Revit ribbon.
    /// It takes the tab type as a parameter so that it can be tested without AdWindows.
    /// </summary>
    internal sealed class RibbonTabHider<TTab> where TTab : class, INotifyPropertyChanged {
        private readonly Func<TTab, string> _getTitle;
        private readonly Func<TTab, bool> _isVisible;
        private readonly Action<TTab, bool> _setVisible;
        private readonly Func<TTab, bool> _neverHide;
        private readonly HashSet<TTab> _watchedTabs = new HashSet<TTab>();
        private readonly HashSet<TTab> _hiddenTabs = new HashSet<TTab>();
        private HashSet<string> _hiddenTabTitles = new HashSet<string>();
        private ObservableCollection<TTab> _tabs;

        public RibbonTabHider(
                Func<TTab, string> getTitle,
                Func<TTab, bool> isVisible,
                Action<TTab, bool> setVisible,
                Func<TTab, bool> neverHide = null) {
            _getTitle = getTitle;
            _isVisible = isVisible;
            _setVisible = setVisible;
            _neverHide = neverHide ?? (tab => false);
        }

        public bool IsHiding { get; private set; }

        public void Start(IEnumerable<string> tabTitles, ObservableCollection<TTab> tabs) {
            Stop();

            _hiddenTabTitles = new HashSet<string>(tabTitles);
            if (_hiddenTabTitles.Count == 0)
                return;

            IsHiding = true;

            _tabs = tabs;
            _tabs.CollectionChanged += OnTabsCollectionChanged;
            foreach (var tab in _tabs)
                WatchTab(tab);
        }

        public void Stop() {
            if (_tabs != null)
                _tabs.CollectionChanged -= OnTabsCollectionChanged;
            _tabs = null;

            foreach (var tab in _watchedTabs)
                tab.PropertyChanged -= OnTabPropertyChanged;
            foreach (var tab in _hiddenTabs) {
                try {
                    _setVisible(tab, true);
                }
                catch { }
            }
            _watchedTabs.Clear();
            _hiddenTabs.Clear();
            _hiddenTabTitles.Clear();
            IsHiding = false;
        }

        private void WatchTab(TTab tab) {
            if (_watchedTabs.Add(tab))
                tab.PropertyChanged += OnTabPropertyChanged;
            ApplyVisibility(tab);
        }

        private void ApplyVisibility(TTab tab) {
            if (!_neverHide(tab) && _hiddenTabTitles.Contains(_getTitle(tab))) {
                if (_isVisible(tab)) {
                    _hiddenTabs.Add(tab);
                    _setVisible(tab, false);
                }
            }
            else if (_hiddenTabs.Remove(tab)) {
                _setVisible(tab, true);
            }
        }

        private void OnTabsCollectionChanged(object sender, NotifyCollectionChangedEventArgs e) {
            if (e.NewItems == null) return;
            foreach (TTab tab in e.NewItems)
                WatchTab(tab);
        }

        private void OnTabPropertyChanged(object sender, PropertyChangedEventArgs e) {
            if (!IsHiding) return;
            if (e.PropertyName != "IsVisible" && e.PropertyName != "Title") return;

            var tab = sender as TTab;
            if (tab != null)
                ApplyVisibility(tab);
        }
    }
}
