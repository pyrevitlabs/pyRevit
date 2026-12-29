using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Autodesk.Windows;
using NUnit.Framework;
using pyRevitAssemblyBuilder.UIManager;
using pyRevitLoader.Tests.TestSupport;
using UiTabBuilder = pyRevitAssemblyBuilder.UIManager.Builders.TabBuilder;

namespace pyRevitExtensionParserTest
{
    /// <summary>
    /// Ribbon panels are found by the name in their id rather than their displayed title, and a tab
    /// title is only replaced while nothing else has renamed it.
    /// </summary>
    /// <remarks>
    /// Runs the AdWindows.dll of an installed Revit, so it is tagged Revit and CI never selects it.
    /// The fixture is ignored when no installed Revit has an AdWindows.dll for the runtime the tests
    /// run on; see the project README.
    /// </remarks>
    [TestFixture]
    [Category("Revit")]
    [Category("Integration")]
    [Apartment(ApartmentState.STA)]
    [NonParallelizable]
    public class RibbonNamingAdWindowsTests
    {
        private readonly List<string> _tabNames = new List<string>();

        [OneTimeSetUp]
        public void LoadInstalledAdWindows()
        {
            if (InstalledAdWindows.Register() == null)
                Assert.Ignore($"No installed Revit has an AdWindows.dll that runs on {RuntimeInformation.FrameworkDescription}.");
        }

        [TearDown]
        public void ForgetAppliedTitles()
        {
            foreach (var name in _tabNames)
                UiTabBuilder.AppliedTitles.TryRemove(name, out _);
            _tabNames.Clear();
        }

        [OneTimeTearDown]
        public void StopResolvingAdWindows()
        {
            InstalledAdWindows.Unregister();
        }

        [Test]
        public void GetStableName_UsesTheNameAfterTheLastPercentInTheId()
        {
            var panel = Panel("CustomCtrl_%Tools%Leaders", "Beschriftung");

            Assert.That(RibbonPanelNaming.GetStableName(panel), Is.EqualTo("Leaders"));
        }

        [TestCase("")]
        [TestCase("NoSeparator")]
        [TestCase("CustomCtrl_%Tools%")]
        public void GetStableName_FallsBackToTheTitleWhenTheIdCarriesNoName(string id)
        {
            Assert.That(RibbonPanelNaming.GetStableName(Panel(id, "Leaders")), Is.EqualTo("Leaders"));
        }

        [Test]
        public void FindByName_PrefersTheIdNameOverAnEarlierPanelWithThatTitle()
        {
            var titled = Panel("CustomCtrl_%Tools%Other", "Leaders");
            var named = Panel("CustomCtrl_%Tools%Leaders", "Beschriftung");

            Assert.That(RibbonPanelNaming.FindByName(new[] { titled, named }, "Leaders"), Is.SameAs(named));
        }

        [Test]
        public void FindByName_FallsBackToTheTitleWhenNoIdCarriesTheName()
        {
            var titled = Panel("NoSeparator", "Leaders");

            Assert.That(RibbonPanelNaming.FindByName(new[] { Panel("CustomCtrl_%Tools%Other", "Other"), titled }, "leaders"), Is.SameAs(titled));
        }

        [Test]
        public void FindByName_MatchesIdNamesIgnoringCaseAndSkipsNullPanels()
        {
            var named = Panel("CustomCtrl_%Tools%Leaders", "Beschriftung");

            Assert.That(RibbonPanelNaming.FindByName(new[] { null!, named }, "LEADERS"), Is.SameAs(named));
            Assert.That(RibbonPanelNaming.FindByName(new[] { named }, "Missing"), Is.Null);
        }

        [Test]
        public void ShouldApplyTitle_WhenTheTabStillHasItsName_ReturnsTrue()
        {
            var name = UniqueTabName();

            Assert.That(UiTabBuilder.ShouldApplyTitle(new RibbonTab { Title = name }, name, "Titel"), Is.True);
        }

        [Test]
        public void ShouldApplyTitle_WhenTheTabAlreadyHasTheNewTitle_ReturnsFalse()
        {
            var name = UniqueTabName();

            Assert.That(UiTabBuilder.ShouldApplyTitle(new RibbonTab { Title = "Titel" }, name, "Titel"), Is.False);
        }

        [Test]
        public void ShouldApplyTitle_WhenSomeoneRenamedTheTab_ReturnsFalse()
        {
            var name = UniqueTabName();

            Assert.That(UiTabBuilder.ShouldApplyTitle(new RibbonTab { Title = "Renamed by someone" }, name, "Titel"), Is.False);
        }

        [Test]
        public void ShouldApplyTitle_WithAnAppliedTitle_OnlyReplacesThatTitle()
        {
            var name = UniqueTabName();
            UiTabBuilder.AppliedTitles[name] = "First";

            Assert.That(UiTabBuilder.ShouldApplyTitle(new RibbonTab { Title = "First" }, name, "Second"), Is.True);
            Assert.That(UiTabBuilder.ShouldApplyTitle(new RibbonTab { Title = name }, name, "Second"), Is.False);
            Assert.That(UiTabBuilder.ShouldApplyTitle(new RibbonTab { Title = "Third" }, name, "Second"), Is.False);
        }

        [Test]
        public void ShouldApplyTitle_IgnoresAnEmptyNewTitle()
        {
            var name = UniqueTabName();

            Assert.That(UiTabBuilder.ShouldApplyTitle(new RibbonTab { Title = name }, name, ""), Is.False);
        }

        private string UniqueTabName()
        {
            var name = "Tab" + Guid.NewGuid().ToString("N");
            _tabNames.Add(name);
            return name;
        }

        private static Autodesk.Windows.RibbonPanel Panel(string id, string title)
        {
            return new Autodesk.Windows.RibbonPanel { Source = new RibbonPanelSource { Id = id, Title = title } };
        }
    }
}
