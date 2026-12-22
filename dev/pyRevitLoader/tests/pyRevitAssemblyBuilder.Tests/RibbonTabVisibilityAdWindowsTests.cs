using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Threading;
using Autodesk.Windows;
using NUnit.Framework;
using PyRevitLabs.PyRevit.Runtime;
using pyRevitLoader.Tests.TestSupport;

namespace pyRevitExtensionParserTest
{
    /// <summary>
    /// Ribbon tabs listed by title stay hidden, including tabs that are added or retitled after
    /// hiding starts (#4536).
    /// </summary>
    /// <remarks>
    /// Runs the AdWindows.dll of an installed Revit, so it is tagged Revit and CI never selects it.
    /// The fixture is ignored when no installed Revit has an AdWindows.dll for the runtime the tests
    /// run on; see the project README.
    /// </remarks>
    [TestFixture]
    [Category("Revit")]
    [Category("Integration")]
    [Category("Regression")]
    [Apartment(ApartmentState.STA)]
    [NonParallelizable]
    public class RibbonTabVisibilityAdWindowsTests
    {
        private const string Listed = "Listed";

        [OneTimeSetUp]
        public void LoadInstalledAdWindows()
        {
            if (InstalledAdWindows.Register() == null)
                Assert.Ignore($"No installed Revit has an AdWindows.dll that runs on {RuntimeInformation.FrameworkDescription}.");
        }

        [TearDown]
        public void ShowHiddenTabs()
        {
            StopHiding();
        }

        [OneTimeTearDown]
        public void StopResolvingAdWindows()
        {
            InstalledAdWindows.Unregister();
        }

        [Test]
        public void StartHidingTabs_HidesOnlyListedTabs()
        {
            var listed = Tab(Listed);
            var other = Tab("Other");

            StartHiding(Tabs(listed, other));

            Assert.That(listed.IsVisible, Is.False);
            Assert.That(other.IsVisible, Is.True);
        }

        [Test]
        public void TabAddedWhileHiding_IsHidden()
        {
            var tabs = Tabs();
            StartHiding(tabs);
            var late = Tab(Listed);

            tabs.Add(late);

            Assert.That(late.IsVisible, Is.False);
        }

        [Test]
        public void TabRetitledToAListedTitle_IsHidden()
        {
            var tab = Tab("FolderName");
            StartHiding(Tabs(tab));

            tab.Title = Listed;

            Assert.That(tab.IsVisible, Is.False);
        }

        [Test]
        public void TabRetitledToAnUnlistedTitle_IsShownAgain()
        {
            var tab = Tab(Listed);
            StartHiding(Tabs(tab));

            tab.Title = "Configured Title";

            Assert.That(tab.IsVisible, Is.True);
        }

        [Test]
        public void HiddenTabMadeVisible_IsHiddenAgain()
        {
            var tab = Tab(Listed);
            StartHiding(Tabs(tab));

            tab.IsVisible = true;

            Assert.That(tab.IsVisible, Is.False);
        }

        [Test]
        public void StopHidingTabs_RestoresOnlyTheTabsItHidAndStopsWatching()
        {
            var listed = Tab(Listed);
            var hiddenByRevit = Tab(Listed);
            hiddenByRevit.IsVisible = false;
            var tabs = Tabs(listed, hiddenByRevit);
            StartHiding(tabs);

            StopHiding();
            var late = Tab(Listed);
            tabs.Add(late);

            Assert.That(listed.IsVisible, Is.True);
            Assert.That(hiddenByRevit.IsVisible, Is.False);
            Assert.That(late.IsVisible, Is.True);
        }

        private static void StartHiding(ObservableCollection<RibbonTab> tabs)
        {
            RibbonTabVisibilityUtils.StartHidingTabs(new[] { Listed }, tabs);
        }

        private static void StopHiding()
        {
            RibbonTabVisibilityUtils.StopHidingTabs();
        }

        private static ObservableCollection<RibbonTab> Tabs(params RibbonTab[] tabs)
        {
            return new ObservableCollection<RibbonTab>(tabs);
        }

        private static RibbonTab Tab(string title)
        {
            return new RibbonTab { Title = title };
        }
    }
}
