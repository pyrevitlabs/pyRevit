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
    }
}
