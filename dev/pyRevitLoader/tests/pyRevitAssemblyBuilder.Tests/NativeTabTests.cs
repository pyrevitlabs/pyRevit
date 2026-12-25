using System.Collections.Generic;
using NUnit.Framework;
using pyRevitAssemblyBuilder.UIManager;

namespace pyRevitAssemblyBuilder.Tests
{
    /// <summary>
    /// Selection-only panels on native Revit tabs (#4308): visibility rule, panel ids and insert position.
    /// </summary>
    [TestFixture]
    [Category("HostFree")]
    [Category("Unit")]
    public class NativeTabTests
    {
        private static readonly string[] None = new string[0];

        [Test]
        public void ShouldShowPanel_NotContextualTab_IsHidden()
        {
            Assert.That(NativeTabVisibilityHelper.ShouldShowPanel(false, "Modify | Walls", new[] { "Walls" }, new[] { "Walls" }), Is.False);
            Assert.That(NativeTabVisibilityHelper.ShouldShowPanel(false, "Modify", null, None), Is.False);
        }

        [Test]
        public void ShouldShowPanel_ContextualWithoutFilter_IsShown()
        {
            Assert.That(NativeTabVisibilityHelper.ShouldShowPanel(true, "Modify", null, None), Is.True);
            Assert.That(NativeTabVisibilityHelper.ShouldShowPanel(true, "Modify", None, new[] { "Walls" }), Is.True);
        }

        [Test]
        public void ShouldShowPanel_EmptySelectionWithFilter_FallsBackToTitleSuffix()
        {
            Assert.That(NativeTabVisibilityHelper.ShouldShowPanel(true, "Modify | Walls", new[] { "Walls" }, None), Is.True);
            Assert.That(NativeTabVisibilityHelper.ShouldShowPanel(true, "Modify | Floors", new[] { "Walls" }, None), Is.False);
            Assert.That(NativeTabVisibilityHelper.ShouldShowPanel(true, "Modify", new[] { "Walls" }, None), Is.False);
            Assert.That(NativeTabVisibilityHelper.ShouldShowPanel(true, "Modify", new[] { "Walls" }, null), Is.False);
        }

        [Test]
        public void ShouldShowPanel_FilterMatchesSelectedCategory_CaseInsensitive()
        {
            Assert.That(NativeTabVisibilityHelper.ShouldShowPanel(true, "Modify", new[] { "walls" }, new[] { "Walls" }), Is.True);
        }

        [Test]
        public void ShouldShowPanel_OstPrefixIsIgnoredOnBothSides()
        {
            Assert.That(NativeTabVisibilityHelper.ShouldShowPanel(true, "Modify", new[] { "OST_Walls" }, new[] { "Walls" }), Is.True);
            Assert.That(NativeTabVisibilityHelper.ShouldShowPanel(true, "Modify", new[] { "Walls" }, new[] { "OST_Walls" }), Is.True);
            Assert.That(NativeTabVisibilityHelper.ShouldShowPanel(true, "Modify | OST_Walls", new[] { "Walls" }, None), Is.True);
        }

        [Test]
        public void ShouldShowPanel_LocalizedNameWithBuiltInName_MatchesBuiltInName()
        {
            Assert.That(
                NativeTabVisibilityHelper.ShouldShowPanel(true, "Modify", new[] { "Walls" }, new[] { "Murs", "Walls" }),
                Is.True);
        }

        [Test]
        public void ShouldShowPanel_MultiSelect_MatchesAnySelectedCategory()
        {
            Assert.That(
                NativeTabVisibilityHelper.ShouldShowPanel(true, "Modify | Multi-Select", new[] { "Floors" }, new[] { "Walls", "Floors" }),
                Is.True);
        }

        [Test]
        public void ShouldShowPanel_NoMatch_IsHidden()
        {
            Assert.That(
                NativeTabVisibilityHelper.ShouldShowPanel(true, "Modify | Doors", new[] { "Walls", "Floors" }, new[] { "Doors" }),
                Is.False);
        }

        [Test]
        public void ShouldShowPanel_BlankFilterEntries_AreIgnored()
        {
            Assert.That(NativeTabVisibilityHelper.ShouldShowPanel(true, "Modify", new[] { " ", "" }, None), Is.True);
        }

        [Test]
        public void BuildPanelId_UsesPyrevPrefixAndSanitizes()
        {
            Assert.That(NativeTabPanelNaming.BuildPanelId("My Ext.extension", "Selection.panel"), Is.EqualTo("pyrev_my_ext_selection"));
            Assert.That(NativeTabPanelNaming.BuildPanelId("Tools-2", "Wall Tools"), Is.EqualTo("pyrev_tools-2_wall_tools"));
        }

        [Test]
        public void BuildPanelId_SamePanelNameInTwoExtensions_DiffersById()
        {
            var first = NativeTabPanelNaming.BuildPanelId("ExtA.extension", "Selection.panel");
            var second = NativeTabPanelNaming.BuildPanelId("ExtB.extension", "Selection.panel");

            Assert.That(first, Is.Not.EqualTo(second));
            Assert.That(first, Does.StartWith("pyrev_"));
        }

        [Test]
        public void BuildPanelId_HyphenAndUnderscoreNames_DifferById()
        {
            Assert.That(
                NativeTabPanelNaming.BuildPanelId("Tools-2", "Selection"),
                Is.Not.EqualTo(NativeTabPanelNaming.BuildPanelId("Tools_2", "Selection")));
        }

        /// <summary>
        /// Panels with non-Latin names of equal length get different ids.
        /// </summary>
        [Test]
        public void BuildPanelId_NonLatinNamesOfEqualLength_DifferById()
        {
            Assert.That(
                NativeTabPanelNaming.BuildPanelId("Tools", "Окна"),
                Is.Not.EqualTo(NativeTabPanelNaming.BuildPanelId("Tools", "Полы")));
        }

        private static readonly IReadOnlyList<(string Id, string Title)> Native = new List<(string, string)>
        {
            ("Modify_Select", "Select"),
            ("Modify_Properties", "Properties"),
            ("Modify_Clipboard", "Clipboard")
        };

        [Test]
        public void ComputeInsertIndex_NoDirective_Appends()
        {
            Assert.That(NativeTabPanelNaming.ComputeInsertIndex(Native, null, null), Is.EqualTo(3));
        }

        [Test]
        public void ComputeInsertIndex_Before_ReturnsTargetIndex()
        {
            Assert.That(NativeTabPanelNaming.ComputeInsertIndex(Native, "Properties", null), Is.EqualTo(1));
        }

        [Test]
        public void ComputeInsertIndex_After_ReturnsIndexPastTarget()
        {
            Assert.That(NativeTabPanelNaming.ComputeInsertIndex(Native, null, "Properties"), Is.EqualTo(2));
            Assert.That(NativeTabPanelNaming.ComputeInsertIndex(Native, null, "Clipboard"), Is.EqualTo(3));
        }

        [Test]
        public void ComputeInsertIndex_MatchesIdOrTitleCaseInsensitive()
        {
            Assert.That(NativeTabPanelNaming.ComputeInsertIndex(Native, "modify_properties", null), Is.EqualTo(1));
            Assert.That(NativeTabPanelNaming.ComputeInsertIndex(Native, null, "SELECT"), Is.EqualTo(1));
        }

        [Test]
        public void ComputeInsertIndex_UnknownTarget_Appends()
        {
            Assert.That(NativeTabPanelNaming.ComputeInsertIndex(Native, "Nope", null), Is.EqualTo(3));
            Assert.That(NativeTabPanelNaming.ComputeInsertIndex(Native, null, "Nope"), Is.EqualTo(3));
        }

        [Test]
        public void ComputeInsertIndex_EmptyPanels_ReturnsZero()
        {
            Assert.That(NativeTabPanelNaming.ComputeInsertIndex(new List<(string, string)>(), "X", null), Is.EqualTo(0));
        }

        private static readonly string[] NativePanels = { "Modify", "Properties", "Clipboard" };

        private static List<string> Place(params (string Name, string? Before, string? After)[] panels)
        {
            var ordered = NativeTabPanelNaming.OrderByDirectiveTargets(
                panels,
                p => new[] { p.Name },
                p => p.Before ?? p.After);

            var layout = new List<(string Id, string Title)>();
            foreach (var n in NativePanels)
                layout.Add((n, n));

            foreach (var panel in ordered)
            {
                var index = NativeTabPanelNaming.ComputeInsertIndex(layout, panel.Before, panel.After);
                layout.Insert(index, (panel.Name, panel.Name));
            }

            return layout.ConvertAll(p => p.Id);
        }

        /// <summary>
        /// A panel placed before a sibling stands directly before it, even when declared ahead of that sibling.
        /// </summary>
        [Test]
        public void Chain_BeforeSiblingThatIsBeforeNative_ListedFirst()
        {
            Assert.That(
                Place(("A", "B", null), ("B", "Properties", null)),
                Is.EqualTo(new[] { "Modify", "A", "B", "Properties", "Clipboard" }));
        }

        /// <summary>
        /// A panel placed after a sibling stands between that sibling and the native panel the sibling precedes.
        /// </summary>
        [Test]
        public void Chain_AfterSiblingThatIsBeforeNative()
        {
            Assert.That(
                Place(("A", null, "B"), ("B", "Properties", null)),
                Is.EqualTo(new[] { "Modify", "B", "A", "Properties", "Clipboard" }));
        }

        /// <summary>
        /// A chain of three directives gives the same layout for any declaration order.
        /// </summary>
        [Test]
        public void Chain_ThreeSteps_AnyDeclarationOrder()
        {
            var expected = new[] { "Modify", "A", "B", "C", "Properties", "Clipboard" };

            Assert.That(Place(("A", "B", null), ("B", "C", null), ("C", "Properties", null)), Is.EqualTo(expected));
            Assert.That(Place(("C", "Properties", null), ("B", "C", null), ("A", "B", null)), Is.EqualTo(expected));
        }

        /// <summary>
        /// A chain whose last panel is placed after a native panel stands as a whole after that native panel.
        /// </summary>
        [Test]
        public void Chain_EndingInAfterNative()
        {
            Assert.That(
                Place(("A", "B", null), ("B", "C", null), ("C", null, "Modify")),
                Is.EqualTo(new[] { "Modify", "A", "B", "C", "Properties", "Clipboard" }));
        }

        /// <summary>
        /// Panels that target each other are both placed exactly once.
        /// </summary>
        [Test]
        public void Chain_Cycle_PlacesBothPanelsWithoutThrowing()
        {
            var layout = Place(("A", "B", null), ("B", "A", null));

            Assert.That(layout, Has.Count.EqualTo(5));
            Assert.That(layout, Is.SupersetOf(new[] { "A", "B" }));
        }

        private static readonly (string Name, string Title, string? Before, string? After)[] TitledSiblings =
        {
            ("A", "A", "B", null),
            ("B", "Custom", "Properties", null)
        };

        private static string TitledPanelId((string Name, string Title, string? Before, string? After) panel)
        {
            return NativeTabPanelNaming.BuildPanelId("MyExt.extension", panel.Name);
        }

        private static string[] TitledPanelKeys((string Name, string Title, string? Before, string? After) panel)
        {
            return new[] { panel.Name, panel.Title, TitledPanelId(panel) };
        }

        private static List<string> PlaceTitled(params (string Name, string Title, string? Before, string? After)[] panels)
        {
            var ordered = NativeTabPanelNaming.OrderByDirectiveTargets(panels, TitledPanelKeys, p => p.Before ?? p.After);

            var layout = new List<(string Id, string Title)>(Native);
            foreach (var panel in ordered)
            {
                var target = NativeTabPanelNaming.ResolveDirectiveTarget(
                    panels,
                    TitledPanelKeys,
                    TitledPanelId,
                    System.Array.IndexOf(panels, panel),
                    panel.Before ?? panel.After);
                var index = panel.Before != null
                    ? NativeTabPanelNaming.ComputeInsertIndex(layout, target, null)
                    : NativeTabPanelNaming.ComputeInsertIndex(layout, null, target);
                layout.Insert(index, (TitledPanelId(panel), panel.Title));
            }

            return layout.ConvertAll(p => p.Title);
        }

        /// <summary>
        /// A panel placed before a sibling by bundle name stands before it when the sibling's title and ribbon id differ
        /// from that name.
        /// </summary>
        [Test]
        public void Chain_BeforeSiblingWithCustomTitle()
        {
            Assert.That(
                PlaceTitled(TitledSiblings),
                Is.EqualTo(new[] { "Select", "A", "Custom", "Properties", "Clipboard" }));
        }

        /// <summary>
        /// A panel placed after a sibling by bundle name stands after it when the sibling's title and ribbon id differ
        /// from that name.
        /// </summary>
        [Test]
        public void Chain_AfterSiblingWithCustomTitle()
        {
            Assert.That(
                PlaceTitled(("A", "A", null, "B"), ("B", "Custom", "Properties", null)),
                Is.EqualTo(new[] { "Select", "Custom", "A", "Properties", "Clipboard" }));
        }

        /// <summary>
        /// A target that names no sibling (a native panel, the panel itself or null) is returned unchanged.
        /// </summary>
        [TestCase("Properties")]
        [TestCase("A")]
        [TestCase(null)]
        public void ResolveDirectiveTarget_NotASibling_ReturnsTargetUnchanged(string? target)
        {
            Assert.That(
                NativeTabPanelNaming.ResolveDirectiveTarget(TitledSiblings, TitledPanelKeys, TitledPanelId, 0, target),
                Is.EqualTo(target));
        }

        /// <summary>
        /// Only ids the Revit API generates for regular pyRevit panels are classified as regular; ids of panels on
        /// native tabs and null are not.
        /// </summary>
        [Test]
        public void IsRegularPanelId_DistinguishesApiPanelsFromNative()
        {
            Assert.That(NativeTabPanelNaming.IsRegularPanelId("CustomCtrl_%Modify%Tools"), Is.True);
            Assert.That(NativeTabPanelNaming.IsRegularPanelId("pyrev_ext_selection"), Is.False);
            Assert.That(NativeTabPanelNaming.IsRegularPanelId(null), Is.False);
        }
    }
}
