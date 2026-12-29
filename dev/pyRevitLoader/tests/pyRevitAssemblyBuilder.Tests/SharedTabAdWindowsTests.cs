using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Autodesk.Windows;
using NUnit.Framework;
using pyRevitAssemblyBuilder.UIManager;
using pyRevitAssemblyBuilder.UIManager.Panels;
using pyRevitLoader.Tests.TestSupport;
using Brushes = System.Windows.Media.Brushes;

namespace pyRevitExtensionParserTest
{
    /// <summary>
    /// A reload hides what pyRevit no longer builds. On a tab it shares with Revit or with another
    /// add-in, that must not touch what they put there.
    /// </summary>
    /// <remarks>
    /// Regression tests for #4422. Runs the AdWindows.dll of an installed Revit, so it is tagged Revit
    /// and CI never selects it; see <see cref="RibbonNamingAdWindowsTests"/>.
    /// Important: a field of an AdWindows type must have no initializer. It makes the constructor load
    /// AdWindows before <see cref="LoadInstalledAdWindows"/> can say where it is, which fails in a debug
    /// build.
    /// </remarks>
    [TestFixture]
    [Category("Revit")]
    [Category("Integration")]
    [Category("Regression")]
    [Apartment(ApartmentState.STA)]
    [NonParallelizable]
    public class SharedTabAdWindowsTests
    {
        private const string TabName = "Shared";

        private string? _adWindowsPath;
        private RibbonControl? _previousRibbon;

        private static RibbonTab SharedTab => ComponentManager.Ribbon.Tabs.Single();

        [OneTimeSetUp]
        public void LoadInstalledAdWindows()
        {
            _adWindowsPath = InstalledAdWindows.Register();
            if (_adWindowsPath == null)
                Assert.Ignore($"No installed Revit has an AdWindows.dll that runs on {RuntimeInformation.FrameworkDescription}.");
        }

        [OneTimeTearDown]
        public void StopResolvingAdWindows()
        {
            InstalledAdWindows.Unregister();
        }

        [SetUp]
        public void ShowATab()
        {
            TestContext.Out.WriteLine($"AdWindows: {_adWindowsPath} on {RuntimeInformation.FrameworkDescription}");
            _previousRibbon = ComponentManager.Ribbon;
            var ribbon = new RibbonControl();
            ribbon.Tabs.Add(new RibbonTab { Id = TabName, Title = TabName, Tag = UIManagerConstants.PyRevitTabIdentifier });
            ShowRibbon(ribbon);
        }

        [TearDown]
        public void RestoreTheRibbon()
        {
            PyRevitPanels.Clear();
            ShowRibbon(_previousRibbon);
        }

        private static void ShowRibbon(RibbonControl? ribbon)
        {
            typeof(ComponentManager).GetProperty(nameof(ComponentManager.Ribbon))!.SetValue(null, ribbon);
        }

        [Test]
        public void Reload_LeavesPanelsAlone_ThatPyRevitDidNotCreate()
        {
            var native = AddPanel("select_shr", "Select", "ID_BUTTON_SELECT");
            var vendor = AddPanel($"CustomCtrl_%{TabName}%Vendor", "Vendor", $"CustomCtrl_%CustomCtrl_%{TabName}%Vendor%Run");
            var own = AddOwnPanel("Tools", "Align");

            Reload(scanner =>
            {
                scanner.MarkElementTouched("tab", TabName);
                scanner.MarkElementTouched("panel", "Tools", TabName);
                scanner.MarkElementTouched("button", "Align", "Tools");
            });

            Assert.That(new[] { native, vendor, own }.Select(IsShown), Is.All.True);
        }

        [Test]
        public void Reload_HidesOnlyItsOwnPanels_WhenTheExtensionIsGone()
        {
            var native = AddPanel("select_shr", "Select", "ID_BUTTON_SELECT");
            var own = AddOwnPanel("Tools", "Align");

            Reload(scanner => { });

            Assert.That(SharedTab.IsVisible && SharedTab.IsEnabled, Is.True);
            Assert.That(IsShown(native), Is.True);
            Assert.That(own.IsVisible, Is.False);
        }

        [Test]
        public void Reload_HidesARemovedButton_WhenItsExtensionComesBackWithoutIt()
        {
            AddPanel("select_shr", "Select", "ID_BUTTON_SELECT");
            var own = AddOwnPanel("Tools", "Align", "Distribute");
            Reload(scanner => { });

            Reload(scanner =>
            {
                own.IsVisible = own.IsEnabled = true;
                scanner.MarkElementTouched("tab", TabName);
                scanner.MarkElementTouched("panel", "Tools", TabName);
                scanner.MarkElementTouched("button", "Align", "Tools");
            });

            Assert.That(own.Source.Items.Select(item => item.IsVisible), Is.EqualTo(new[] { true, false }));
        }

        [Test]
        public void Reload_HidesTheWholeTab_WhenEveryPanelIsItsOwn()
        {
            AddOwnPanel("Tools", "Align");

            Reload(scanner => { });

            Assert.That(SharedTab.IsVisible, Is.False);
        }

        [Test]
        public void Reload_HidesItsOwnPanelsAndButtons_ThatAreNotBuiltAgain()
        {
            var removed = AddOwnPanel("Old", "Run");
            var kept = AddOwnPanel("Tools", "Align", "Distribute");

            Reload(scanner =>
            {
                scanner.MarkElementTouched("tab", TabName);
                scanner.MarkElementTouched("panel", "Tools", TabName);
                scanner.MarkElementTouched("button", "Align", "Tools");
            });

            Assert.That(removed.IsVisible, Is.False);
            Assert.That(kept.IsVisible, Is.True);
            Assert.That(kept.Source.Items.Select(item => item.IsVisible), Is.EqualTo(new[] { true, false }));
        }

        [Test]
        public void Reload_ClearsTheColors_OfItsOwnPanelsOnly()
        {
            var vendor = AddPanel($"CustomCtrl_%{TabName}%Vendor", "Vendor");
            var own = AddOwnPanel("Tools");
            vendor.CustomPanelBackground = own.CustomPanelBackground = Brushes.Red;

            new RibbonScanner(new MockLogger()).ResetPanelBackgrounds();

            Assert.That(vendor.CustomPanelBackground, Is.SameAs(Brushes.Red));
            Assert.That(own.CustomPanelBackground, Is.Null);
        }

        [Test]
        public void FindTab_PrefersTheId_OverAnEarlierTabWithThatTitle()
        {
            var titled = new RibbonTab { Id = "Vendor", Title = TabName };

            Assert.That(PanelStyleManager.FindTab(new[] { titled, SharedTab }, TabName), Is.SameAs(SharedTab));
            Assert.That(PanelStyleManager.FindTab(new[] { titled }, TabName.ToLowerInvariant()), Is.SameAs(titled));
        }

        private static void Reload(System.Action<RibbonScanner> build)
        {
            var scanner = new RibbonScanner(new MockLogger());
            scanner.ResetDirtyFlags();
            build(scanner);
            scanner.CleanupOrphanedElements();
        }

        private RibbonPanel AddOwnPanel(string name, params string[] buttons)
        {
            var id = $"CustomCtrl_%{TabName}%{name}";
            PyRevitPanels.Add(id);
            return AddPanel(id, name, buttons.Select(button => $"CustomCtrl_%CustomCtrl_%{TabName}%{name}%{button}").ToArray());
        }

        private RibbonPanel AddPanel(string id, string title, params string[] buttonIds)
        {
            var panel = new RibbonPanel { Source = new RibbonPanelSource { Id = id, Title = title } };
            foreach (var buttonId in buttonIds)
                panel.Source.Items.Add(new RibbonButton { Id = buttonId });
            SharedTab.Panels.Add(panel);
            return panel;
        }

        private static bool IsShown(RibbonPanel panel)
        {
            return panel.IsVisible && panel.IsEnabled && panel.Source.Items.All(item => item.IsVisible && item.IsEnabled);
        }
    }
}
