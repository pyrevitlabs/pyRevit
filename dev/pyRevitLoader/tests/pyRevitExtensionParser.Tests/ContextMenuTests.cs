using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using pyRevitLoader.Tests.TestSupport;
using static pyRevitExtensionParser.ExtensionParser;

namespace pyRevitExtensionParser.Tests
{
    /// <summary>Coverage for #4325: how the parser reads a <c>.contextmenu</c> bundle and the <c>context_menu</c> key.</summary>
    [TestFixture]
    [Category("HostFree")]
    [Category("Integration")]
    public class ContextMenuTests : TempFileTestBase
    {
        [Test]
        public void ContextMenuAtTheExtensionRoot_IsParsedWithItsTitleAndCommands()
        {
            var builder = new TestExtensionBuilder(TestTempDir, "Parsed");
            builder.Create();
            var menu = CreateMenu(builder);
            TestExtensionBuilder.WriteBundleYaml(menu, "title: My Menu");
            TestExtensionBuilder.CreatePushButton(menu, "Direct");
            var pulldown = TestExtensionBuilder.CreatePulldown(menu, "More");
            TestExtensionBuilder.CreatePushButton(pulldown, "Nested");

            var extension = ParseInstalledExtensions(new[] { builder.ExtensionPath }).Single();
            var parsedMenu = extension.Children.Single();

            Assert.That(parsedMenu.Type, Is.EqualTo(CommandComponentType.ContextMenu));
            Assert.That(parsedMenu.Title, Is.EqualTo("My Menu"));
            Assert.That(
                extension.CollectCommandComponents().Select(command => command.DisplayName),
                Is.EquivalentTo(new[] { "Direct", "Nested" }));
        }

        [Test]
        public void MenuAndRibbonCommandsWithTheSameFolderNames_GetDifferentIds()
        {
            var builder = new TestExtensionBuilder(TestTempDir, "Clash");
            builder.Create();
            builder.AddTab("Tools").AddPanel("Run").AddPushButton("Go");
            var menu = Path.Combine(builder.ExtensionPath, "Tools.contextmenu");
            Directory.CreateDirectory(menu);
            TestExtensionBuilder.CreatePushButton(TestExtensionBuilder.CreatePulldown(menu, "Run"), "Go");

            var extension = ParseInstalledExtensions(new[] { builder.ExtensionPath }).Single();

            Assert.That(
                extension.CollectCommandComponents().Select(command => command.UniqueId),
                Is.EquivalentTo(new[] { "clash_tools_run_go", "clash_tools_contextmenu_run_go" }));
        }

        [Test]
        public void ContextMenuExtensionMapsBothWays()
        {
            Assert.That(
                CommandComponentTypeExtensions.FromExtension(".ContextMenu"),
                Is.EqualTo(CommandComponentType.ContextMenu));
            Assert.That(CommandComponentType.ContextMenu.ToExtension(), Is.EqualTo(".contextmenu"));
        }

        [Test]
        public void GetHash_ChangesWhenAContextMenuCommandIsEdited()
        {
            var builder = new TestExtensionBuilder(TestTempDir, "Hashed");
            builder.Create();
            var button = TestExtensionBuilder.CreatePushButton(CreateMenu(builder), "Tool");
            var before = HashOf(builder);

            var script = Path.Combine(button, "script.py");
            File.SetLastWriteTimeUtc(script, File.GetLastWriteTimeUtc(script).AddMinutes(1));
            ClearAllCaches();

            Assert.That(HashOf(builder), Is.Not.EqualTo(before));
        }

        [TestCase("context_menu: true", true, null)]
        [TestCase("context_menu: yes", true, null)]
        [TestCase("context_menu: false", false, null)]
        [TestCase("context_menu: Selection Tools", true, "Selection Tools")]
        [TestCase("context_menu: \"Yes\"", true, "Yes")]
        [TestCase("context_menu:", false, null)]
        [TestCase("context_menu: ~", false, null)]
        [TestCase("context_menu: null", false, null)]
        [TestCase("context_menu: NULL", false, null)]
        [TestCase("context_menu: \"null\"", true, "null")]
        [TestCase("title: Not In The Menu", false, null)]
        public void ContextMenuKey_IsReadFromARibbonButton(string yaml, bool inMenu, string? expectedTitle)
        {
            var button = ParseSingleRibbonButton(yaml);

            Assert.That(button.InContextMenu, Is.EqualTo(inMenu));
            Assert.That(button.ContextMenuTitle, Is.EqualTo(expectedTitle));
        }

        [Test]
        [NonParallelizable]
        public void ContextMenuKey_WithAMapping_IsIgnoredWithAWarning()
        {
            var warnings = new RecordingParserLogger();
            ParsedComponent button;
            SetLogger(warnings);
            try
            {
                button = ParseSingleRibbonButton("context_menu:\n  en_us: Tools");
            }
            finally
            {
                SetLogger(null);
            }

            Assert.That(button.InContextMenu, Is.False);
            Assert.That(warnings.Warnings, Has.Exactly(1).Contains("context_menu"));
        }

        [Test]
        public void ContextMenuKey_TitleUsesTheParentTemplates()
        {
            var button = ParseSingleRibbonButton("context_menu: \"{{suite}} Tools\"", panelYaml: "suite: Selection");

            Assert.That(button.ContextMenuTitle, Is.EqualTo("Selection Tools"));
        }

        private ParsedComponent ParseSingleRibbonButton(string bundleYaml, string? panelYaml = null)
        {
            var builder = new TestExtensionBuilder(TestTempDir, "Keyed");
            builder.Create();
            var panel = builder.AddTab("Tools").AddPanel("Run");
            if (panelYaml != null)
                panel.WithBundleYaml(panelYaml);
            panel.AddPushButton("Go", bundleYaml: bundleYaml);

            return ParseInstalledExtensions(new[] { builder.ExtensionPath }).Single().CollectCommandComponents().Single();
        }

        private static string CreateMenu(TestExtensionBuilder builder)
        {
            var menu = Path.Combine(builder.ExtensionPath, "Menu.contextmenu");
            Directory.CreateDirectory(menu);
            return menu;
        }

        private static string HashOf(TestExtensionBuilder builder)
        {
            return ParseInstalledExtensions(new[] { builder.ExtensionPath }).Single().GetHash();
        }
    }
}
