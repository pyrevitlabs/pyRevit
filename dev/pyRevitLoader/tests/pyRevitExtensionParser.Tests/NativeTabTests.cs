using pyRevitExtensionParser;
using pyRevitLoader.Tests.TestSupport;
using static pyRevitExtensionParser.ExtensionParser;

namespace pyRevitExtensionParser.Tests
{
    [TestFixture]
    [Category("HostFree")]
    [Category("Integration")]
    public class NativeTabTests : TempFileTestBase
    {
        private static ParsedComponent? FindComponentRecursively(ParsedExtension extension, string name)
        {
            return FindComponentRecursively(extension.Children, name);
        }

        private static ParsedComponent? FindComponentRecursively(List<ParsedComponent>? components, string name)
        {
            if (components == null) return null;

            foreach (var component in components)
            {
                if (component.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    return component;

                var found = FindComponentRecursively(component.Children, name);
                if (found != null)
                    return found;
            }

            return null;
        }

        private ParsedComponent ParseTab(string tabName, string? bundleYaml = "native: true")
        {
            var builder = new TestExtensionBuilder(TestTempDir, "NativeTabExt");
            var tabBuilder = builder.Create().AddTab(tabName);
            tabBuilder.AddPanel("Selection").AddPushButton("Tool", "pass");
            if (bundleYaml != null)
                TestExtensionBuilder.WriteBundleYaml(tabBuilder.TabPath, bundleYaml);

            var extension = ParseInstalledExtensions(new[] { builder.ExtensionPath }).First();
            var tab = FindComponentRecursively(extension, tabName.Replace(" ", string.Empty));
            Assert.IsNotNull(tab, "Tab should be found");
            return tab!;
        }

        private ParsedComponent ParsePanelWithBundle(string yaml)
        {
            var builder = new TestExtensionBuilder(TestTempDir, "NativeTabExt");
            var panelBuilder = builder.Create().AddTab("Modify").AddPanel("Selection");
            panelBuilder.AddPushButton("Tool", "pass");
            TestExtensionBuilder.WriteBundleYaml(panelBuilder.PanelPath, yaml);

            var extension = ParseInstalledExtensions(new[] { builder.ExtensionPath }).First();
            var panel = FindComponentRecursively(extension, "Selection");
            Assert.IsNotNull(panel, "Panel should be found");
            return panel!;
        }

        [Test]
        public void ModifyTab_IsNativeTab()
        {
            var tab = ParseTab("Modify");

            Assert.AreEqual(CommandComponentType.Tab, tab.Type);
            Assert.IsTrue(tab.IsNativeTab);
        }

        [Test]
        public void RegularTab_IsNotNativeTab()
        {
            var tab = ParseTab("MyTab");

            Assert.IsFalse(tab.IsNativeTab);
        }

        [Test]
        public void ModifyTab_WithoutNativeKey_IsNotNativeTab()
        {
            Assert.IsFalse(ParseTab("Modify", null).IsNativeTab);
        }

        /// <summary>
        /// A <c>Modify.tab</c> whose bundle sets only a title is classified as a regular tab and keeps that title.
        /// </summary>
        [Test]
        public void ModifyTab_WithTitleOnlyBundle_IsNotNativeTab()
        {
            var tab = ParseTab("Modify", "title: Custom");

            Assert.IsFalse(tab.IsNativeTab);
            Assert.AreEqual("Custom", tab.Title);
        }

        [Test]
        public void ModifyTab_WithNativeFalse_IsNotNativeTab()
        {
            Assert.IsFalse(ParseTab("Modify", "native: false").IsNativeTab);
        }

        [Test]
        public void ModifyTab_LowercaseFolderName_IsNativeTab()
        {
            var tab = ParseTab("modify");

            Assert.IsTrue(tab.IsNativeTab);
        }

        [Test]
        public void ModifyTab_WithInnerSpace_IsNotNativeTab()
        {
            var tab = ParseTab("Mod ify");

            Assert.AreEqual("Mod ify", tab.DisplayName);
            Assert.IsFalse(tab.IsNativeTab);
        }

        [Test]
        public void Registry_ModifyTargetsBothModifyTabs_CaseInsensitive()
        {
            CollectionAssert.AreEqual(new[] { "Modify", "Second_Modify" }, NativeTabRegistry.GetTargetTabIds("Modify"));
            CollectionAssert.AreEqual(new[] { "Modify", "Second_Modify" }, NativeTabRegistry.GetTargetTabIds("modify"));
            Assert.IsTrue(NativeTabRegistry.IsReservedTab("MODIFY"));
            Assert.IsFalse(NativeTabRegistry.IsReservedTab("MyTab"));
            Assert.IsFalse(NativeTabRegistry.IsReservedTab(null));
            Assert.IsEmpty(NativeTabRegistry.GetTargetTabIds("MyTab"));
        }

        [Test]
        public void Panel_InlineCategories_Parsed()
        {
            var panel = ParsePanelWithBundle("categories: [Walls, Floors]");

            CollectionAssert.AreEqual(new[] { "Walls", "Floors" }, panel.Categories);
        }

        [Test]
        public void Panel_BlockListCategories_Parsed()
        {
            var panel = ParsePanelWithBundle("categories:\n  - Walls\n  - Floors");

            CollectionAssert.AreEqual(new[] { "Walls", "Floors" }, panel.Categories);
        }

        [Test]
        public void Panel_WithoutCategories_IsEmpty()
        {
            var panel = ParsePanelWithBundle("title: Selection");

            Assert.IsEmpty(panel.Categories);
        }
    }
}
