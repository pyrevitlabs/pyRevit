using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;

using NUnit.Framework;
using PyRevitLabs.PyRevit.Runtime;

namespace pyRevitLabs.PyRevit.Runtime.Tests {
    /// <summary>
    /// Ribbon tabs listed by title stay hidden, including tabs that are added or retitled after
    /// hiding starts (pyrevitlabs/pyRevit#4536).
    /// </summary>
    [TestFixture]
    [Category("HostFree")]
    [Category("Unit")]
    [Category("Regression")]
    public class RibbonTabHiderTests {
        private const string Listed = "Listed";

        private sealed class FakeTab : System.ComponentModel.INotifyPropertyChanged {
            private string _title;
            private bool _isVisible = true;

            public FakeTab(string title) {
                _title = title;
            }

            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

            public int SubscriberCount => PropertyChanged?.GetInvocationList().Length ?? 0;

            public string Title {
                get => _title;
                set {
                    if (_title == value) return;
                    _title = value;
                    Changed();
                }
            }

            public bool IsVisible {
                get => _isVisible;
                set {
                    if (_isVisible == value) return;
                    _isVisible = value;
                    Changed();
                }
            }

            private void Changed([CallerMemberName] string? property = null) {
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(property));
            }
        }

        private static RibbonTabHider<FakeTab> Hider() {
            return new RibbonTabHider<FakeTab>(
                tab => tab.Title,
                tab => tab.IsVisible,
                (tab, visible) => tab.IsVisible = visible);
        }

        private static RibbonTabHider<FakeTab> Hiding(ObservableCollection<FakeTab> tabs) {
            var hider = Hider();
            hider.Start(new[] { Listed }, tabs);
            return hider;
        }

        private static ObservableCollection<FakeTab> Tabs(params FakeTab[] tabs) {
            return new ObservableCollection<FakeTab>(tabs);
        }

        [Test]
        public void StartHidesOnlyListedTabs() {
            var listed = new FakeTab(Listed);
            var other = new FakeTab("Other");

            var hider = Hiding(Tabs(listed, other));

            Assert.That(hider.IsHiding, Is.True);
            Assert.That(listed.IsVisible, Is.False);
            Assert.That(other.IsVisible, Is.True);
        }

        [Test]
        public void StartWithoutTitlesHidesNothing() {
            var tab = new FakeTab(Listed);
            var hider = Hider();

            hider.Start(new string[0], Tabs(tab));

            Assert.That(hider.IsHiding, Is.False);
            Assert.That(tab.IsVisible, Is.True);
        }

        [Test]
        public void TabAddedWhileHidingIsHidden() {
            var tabs = Tabs();
            Hiding(tabs);
            var late = new FakeTab(Listed);

            tabs.Add(late);

            Assert.That(late.IsVisible, Is.False);
        }

        [Test]
        public void TabRetitledToAListedTitleIsHidden() {
            var tab = new FakeTab("FolderName");
            Hiding(Tabs(tab));

            tab.Title = Listed;

            Assert.That(tab.IsVisible, Is.False);
        }

        [Test]
        public void TabRetitledToAnUnlistedTitleIsShownAgain() {
            var tab = new FakeTab(Listed);
            Hiding(Tabs(tab));

            tab.Title = "Configured Title";

            Assert.That(tab.IsVisible, Is.True);
        }

        [Test]
        public void HiddenTabMadeVisibleIsHiddenAgain() {
            var tab = new FakeTab(Listed);
            Hiding(Tabs(tab));

            tab.IsVisible = true;

            Assert.That(tab.IsVisible, Is.False);
        }

        [Test]
        public void StopRestoresOnlyTheTabsItHidAndStopsWatching() {
            var listed = new FakeTab(Listed);
            var alreadyHidden = new FakeTab(Listed) { IsVisible = false };
            var tabs = Tabs(listed, alreadyHidden);
            var hider = Hiding(tabs);

            hider.Stop();
            var late = new FakeTab(Listed);
            tabs.Add(late);

            Assert.That(hider.IsHiding, Is.False);
            Assert.That(listed.IsVisible, Is.True);
            Assert.That(alreadyHidden.IsVisible, Is.False);
            Assert.That(late.IsVisible, Is.True);
            Assert.That(listed.SubscriberCount, Is.Zero);
            Assert.That(alreadyHidden.SubscriberCount, Is.Zero);
        }

        [Test]
        public void ProtectedTabIsNeverHidden() {
            var protectedTab = new FakeTab(Listed);
            var hider = new RibbonTabHider<FakeTab>(
                tab => tab.Title,
                tab => tab.IsVisible,
                (tab, visible) => tab.IsVisible = visible,
                tab => ReferenceEquals(tab, protectedTab));

            hider.Start(new[] { Listed }, Tabs(protectedTab));

            Assert.That(protectedTab.IsVisible, Is.True);
        }
    }
}
