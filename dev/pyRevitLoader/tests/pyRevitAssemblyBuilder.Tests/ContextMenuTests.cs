using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using pyRevitAssemblyBuilder.SessionManager;
using pyRevitAssemblyBuilder.UIManager;
using pyRevitAssemblyBuilder.UIManager.ContextMenus;
using pyRevitExtensionParser;
using pyRevitLoader.Tests.TestSupport;
using static pyRevitExtensionParser.ExtensionParser;

namespace pyRevitAssemblyBuilder.Tests
{
    /// <summary>
    /// Coverage for #4325: what a <c>.contextmenu</c> bundle and the <c>context_menu</c> key put in
    /// Revit's right-click menu.
    /// </summary>
    [TestFixture]
    [Category("HostFree")]
    [Category("Integration")]
    public class ContextMenuTests : TempFileTestBase
    {
        private const string AssemblyPath = @"C:\cache\pyRevit_2026_hash_Menus.dll";

        [Test]
        public void Build_FollowsTheLayout_WithSeparatorsAndSubmenus()
        {
            var menu = CreateContextMenu("Order", out var builder);
            TestExtensionBuilder.CreatePushButton(menu, "Second");
            TestExtensionBuilder.CreatePushButton(menu, "First");
            var pulldown = TestExtensionBuilder.CreatePulldown(menu, "More");
            TestExtensionBuilder.CreatePushButton(pulldown, "Nested");
            TestExtensionBuilder.WriteBundleYaml(menu, @"layout:
  - First
  - -----
  - Second
  - More");

            var nodes = BuildModel(builder);

            Assert.That(Describe(nodes), Is.EqualTo(new[] { "First", "---", "Second", "More(Nested)" }));
        }

        [Test]
        public void Build_NestsPulldownsInsidePulldowns()
        {
            var menu = CreateContextMenu("Nested", out var builder);
            var outer = TestExtensionBuilder.CreatePulldown(menu, "Outer");
            TestExtensionBuilder.CreatePushButton(outer, "Middle");
            var inner = TestExtensionBuilder.CreatePulldown(outer, "Inner");
            TestExtensionBuilder.CreatePushButton(inner, "Deep");
            TestExtensionBuilder.WriteBundleYaml(outer, @"layout:
  - Inner
  - Middle");

            Assert.That(Describe(BuildModel(builder)), Is.EqualTo(new[] { "Outer(Inner(Deep),Middle)" }));
        }

        [Test]
        public void Build_NamesTheClassesTheCommandAssemblyDeclares()
        {
            var menu = CreateContextMenu("Classes", out var builder);
            TestExtensionBuilder.CreatePushButton(menu, "Plain");
            TestExtensionBuilder.CreatePushButton(menu, "Walls Only", bundleYaml: "context: OST_Walls");

            var commands = BuildModel(builder).Cast<ContextMenuCommandNode>().ToDictionary(node => node.Title);

            Assert.That(commands["Plain"].ClassName, Is.EqualTo("classes_menu_contextmenu_plain"));
            Assert.That(commands["Plain"].AvailabilityClassName, Is.Null);
            Assert.That(commands["Plain"].AssemblyPath, Is.EqualTo(AssemblyPath));
            Assert.That(commands["Walls Only"].ClassName, Is.EqualTo("classes_menu_contextmenu_wallsonly"));
            Assert.That(commands["Walls Only"].AvailabilityClassName, Is.EqualTo("classes_menu_contextmenu_wallsonly_avail"));
        }

        [Test]
        public void Build_MarksAButtonThatHasAConfigScript()
        {
            var menu = CreateContextMenu("Config", out var builder);
            var button = TestExtensionBuilder.CreatePushButton(menu, "Tool");
            File.WriteAllText(Path.Combine(button, "config.py"), "pass");

            var command = (ContextMenuCommandNode)BuildModel(builder).Single();

            Assert.That(command.Title, Is.EqualTo("Tool " + UIManagerConstants.ConfigScriptTitlePostfix));
        }

        [Test]
        public void Build_HidesBundlesTheLayoutDoesNotList()
        {
            var menu = CreateContextMenu("Unlisted", out var builder);
            TestExtensionBuilder.CreatePushButton(menu, "Listed");
            TestExtensionBuilder.CreatePushButton(menu, "Unlisted");
            TestExtensionBuilder.WriteBundleYaml(menu, @"layout:
  - Listed");

            Assert.That(Describe(BuildModel(builder)), Is.EqualTo(new[] { "Listed" }));
        }

        [Test]
        public void Build_SkipsRibbonOnlyBundlesWithAWarning()
        {
            var menu = CreateContextMenu("RibbonOnly", out var builder);
            TestExtensionBuilder.CreatePushButton(menu, "Kept");
            var smartButton = Path.Combine(menu, "Smart.smartbutton");
            Directory.CreateDirectory(smartButton);
            File.WriteAllText(Path.Combine(smartButton, "script.py"), "pass");
            var logger = new RecordingLogger();

            var nodes = BuildModel(builder, logger);

            Assert.That(Describe(nodes), Is.EqualTo(new[] { "Kept" }));
            Assert.That(logger.Warnings, Has.Exactly(1).Contains("Smart"));
        }

        [Test]
        public void Build_DropsAPulldownWithoutCommands()
        {
            var menu = CreateContextMenu("EmptyPulldown", out var builder);
            TestExtensionBuilder.CreatePushButton(menu, "Kept");
            TestExtensionBuilder.CreatePulldown(menu, "Empty");

            Assert.That(Describe(BuildModel(builder)), Is.EqualTo(new[] { "Kept" }));
        }

        [TestCase("Copy & Paste", "Copy && Paste")]
        [TestCase("Two\nLines", "Two Lines")]
        [TestCase("Windows\r\nBreak", "Windows Break")]
        public void MenuText_KeepsTitlesReadableInARevitMenu(string title, string expected)
        {
            Assert.That(ContextMenuModelBuilder.MenuText(title), Is.EqualTo(expected));
        }

        [Test]
        public void Prune_HidesUnavailableCommandsAndWhatTheyLeaveEmpty()
        {
            var nodes = new List<ContextMenuNode>
            {
                Command("hidden first"),
                new ContextMenuSeparatorNode(),
                Command("A"),
                new ContextMenuSeparatorNode(),
                new ContextMenuSubmenuNode("Gone", new ContextMenuNode[] { Command("hidden nested") }),
                new ContextMenuSeparatorNode(),
                new ContextMenuSubmenuNode("Sub", new ContextMenuNode[]
                {
                    Command("hidden"),
                    new ContextMenuSeparatorNode(),
                    Command("B")
                }),
                new ContextMenuSeparatorNode(),
                Command("hidden last")
            };

            var shown = ContextMenuVisibility.Prune(nodes, command => !command.Title.StartsWith("hidden"));

            Assert.That(Describe(shown), Is.EqualTo(new[] { "A", "---", "Sub(B)" }));
        }

        [Test]
        public void Prune_LeavesNothingWhenNoCommandIsAvailable()
        {
            var nodes = new ContextMenuNode[] { Command("A"), new ContextMenuSeparatorNode(), Command("B") };

            Assert.That(ContextMenuVisibility.Prune(nodes, _ => false), Is.Empty);
        }

        [Test]
        public void Catalog_SharesAFlyoutBetweenBundlesWithTheSameTitle()
        {
            var catalog = new ContextMenuCatalog();

            catalog.Add("Tools", new ContextMenuNode[] { Command("A") });
            catalog.Add("Other", new ContextMenuNode[] { Command("B") });
            catalog.Add("Tools", new ContextMenuNode[] { Command("C") });

            Assert.That(catalog.Titles, Is.EqualTo(new[] { "Tools", "Other" }));
            Assert.That(Describe(catalog.NodesOf("Tools")), Is.EqualTo(new[] { "A", "---", "C" }));
            Assert.That(catalog.CommandCount, Is.EqualTo(3));
        }

        [Test]
        public void Catalog_PutsFlaggedButtonsAfterTheBundlesOfLaterExtensions()
        {
            var catalog = new ContextMenuCatalog();

            catalog.AddFlaggedButtons("Tools", new ContextMenuNode[] { Command("Flagged") });
            catalog.Add("Tools", new ContextMenuNode[] { Command("A") });
            catalog.AddFlaggedButtons("Tools", new ContextMenuNode[] { Command("Also Flagged") });
            catalog.Add("Tools", new ContextMenuNode[] { Command("B") });

            Assert.That(catalog.Titles, Is.EqualTo(new[] { "Tools" }));
            Assert.That(
                Describe(catalog.NodesOf("Tools")),
                Is.EqualTo(new[] { "A", "---", "B", "---", "Flagged", "---", "Also Flagged" }));
            Assert.That(catalog.CommandCount, Is.EqualTo(4));
        }

        [Test]
        public void Catalog_HasNoFlyoutForABundleWithoutCommands()
        {
            var catalog = new ContextMenuCatalog();

            catalog.Add("Empty", Array.Empty<ContextMenuNode>());

            Assert.That(catalog.Titles, Is.Empty);
            Assert.That(catalog.NodesOf("Empty"), Is.Empty);
        }

        [Test]
        public void Catalog_RegistersEachTitleOnceAcrossReloads()
        {
            var registered = new HashSet<string>();
            var calls = new List<string>();
            var firstLoad = new ContextMenuCatalog();
            firstLoad.Add("Tools", new ContextMenuNode[] { Command("A") });
            var reload = new ContextMenuCatalog();
            reload.Add("Tools", new ContextMenuNode[] { Command("A") });
            reload.Add("Added", new ContextMenuNode[] { Command("B") });

            firstLoad.RegisterNewTitles(registered, calls.Add, new RecordingLogger());
            reload.RegisterNewTitles(registered, calls.Add, new RecordingLogger());

            Assert.That(calls, Is.EqualTo(new[] { "Tools", "Added" }));
        }

        [Test]
        public void Catalog_RetriesATitleWhoseRegistrationFailed()
        {
            var registered = new HashSet<string>();
            var logger = new RecordingLogger();
            var catalog = new ContextMenuCatalog();
            catalog.Add("Tools", new ContextMenuNode[] { Command("A") });

            catalog.RegisterNewTitles(registered, _ => throw new InvalidOperationException("refused"), logger);
            var retried = new List<string>();
            catalog.RegisterNewTitles(registered, retried.Add, logger);

            Assert.That(logger.Errors, Has.Exactly(1).Contains("refused"));
            Assert.That(retried, Is.EqualTo(new[] { "Tools" }));
        }

        [Test]
        public void CollectFlaggedButtons_GroupsThemUnderTheTabTitleInRibbonOrder()
        {
            var builder = CreateExtension("Ribbon");
            var tab = builder.AddTab("Tools");
            TestExtensionBuilder.WriteBundleYaml(tab.TabPath, "title: My Tools");
            var panel = tab.AddPanel("Run");
            panel.AddPushButton("A", bundleYaml: "context_menu: true");
            panel.AddPushButton("Not Flagged");
            panel.AddPulldown("More")
                .AddPushButton("B", bundleYaml: "context_menu: true")
                .AddPushButton("C");
            var stack = Path.Combine(panel.PanelPath, "Pair.stack");
            Directory.CreateDirectory(stack);
            TestExtensionBuilder.CreatePushButton(stack, "D", bundleYaml: "context_menu: yes");
            TestExtensionBuilder.CreatePushButton(stack, "E");

            Assert.That(DescribeGroups(CollectFlagged(builder)), Is.EqualTo(new[] { "My Tools: A,B,D" }));
        }

        [Test]
        public void CollectFlaggedButtons_UsesTheNamedFlyoutAndTheRibbonCommandClass()
        {
            var builder = CreateExtension("Classes");
            var panel = builder.AddTab("Tools").AddPanel("Run");
            panel.AddPushButton("Go", bundleYaml: "context_menu: Walls & Floors\ncontext: OST_Walls");
            panel.AddPushButton("Stay", bundleYaml: "context_menu: true");

            var groups = CollectFlagged(builder);
            var command = (ContextMenuCommandNode)groups.Single(group => group.Title == "Walls && Floors").Nodes.Single();

            Assert.That(DescribeGroups(groups), Is.EqualTo(new[] { "Walls && Floors: Go", "Tools: Stay" }));
            Assert.That(command.ClassName, Is.EqualTo("classes_tools_run_go"));
            Assert.That(command.AvailabilityClassName, Is.EqualTo("classes_tools_run_go_avail"));
            Assert.That(command.AssemblyPath, Is.EqualTo(AssemblyPath));
        }

        [Test]
        public void CollectFlaggedButtons_SkipsButtonsTheRibbonDoesNotShow()
        {
            var builder = CreateExtension("Hidden");
            var panel = builder.AddTab("Tools").AddPanel("Run");
            panel.AddPushButton("Shown", bundleYaml: "context_menu: true");
            panel.AddPushButton("Unlisted", bundleYaml: "context_menu: true");
            panel.AddPushButton("Beta", bundleYaml: "context_menu: true\nis_beta: true");
            panel.AddPushButton("Old", bundleYaml: "context_menu: true\nmax_revit_version: 2024");
            panel.AddPulldown("Beta Group", bundleYaml: "is_beta: true")
                .AddPushButton("Inside Beta Group", bundleYaml: "context_menu: true");
            panel.WithBundleYaml(@"layout:
  - Shown
  - Beta
  - Old
  - Beta Group");

            Assert.That(DescribeGroups(CollectFlagged(builder)), Is.EqualTo(new[] { "Tools: Shown" }));
        }

        [Test]
        public void CollectFlaggedButtons_WarnsAboutBundlesThatCannotBeMenuItems()
        {
            var builder = CreateExtension("Unsupported");
            var tab = builder.AddTab("Tools");
            TestExtensionBuilder.WriteBundleYaml(tab.TabPath, "context_menu: true");
            var panel = tab.AddPanel("Run");
            panel.AddPulldown("Group", bundleYaml: "context_menu: true")
                .AddPushButton("Inside", bundleYaml: "context_menu: true");
            var smartButton = Path.Combine(panel.PanelPath, "Smart.smartbutton");
            Directory.CreateDirectory(smartButton);
            File.WriteAllText(Path.Combine(smartButton, "script.py"), "pass");
            TestExtensionBuilder.WriteBundleYaml(smartButton, "context_menu: true");
            var logger = new RecordingLogger();

            var groups = CollectFlagged(builder, logger);

            Assert.That(DescribeGroups(groups), Is.EqualTo(new[] { "Tools: Inside" }));
            Assert.That(logger.Warnings, Has.Exactly(1).Contains("'Tools'"));
            Assert.That(logger.Warnings, Has.Exactly(1).Contains("'Group'"));
            Assert.That(logger.Warnings, Has.Exactly(1).Contains("'Smart'"));
        }

        [Test]
        public void CollectFlaggedButtons_LeavesContextMenuBundlesAlone()
        {
            var menu = CreateContextMenu("InMenu", out var builder);
            TestExtensionBuilder.CreatePushButton(menu, "Already There", bundleYaml: "context_menu: true");

            Assert.That(CollectFlagged(builder), Is.Empty);
        }

        [Test]
        public void CollectFlaggedButtons_SkipsAContextMenuBundleTheRibbonRejects()
        {
            var builder = CreateExtension("Misplaced");
            var panel = builder.AddTab("Tools").AddPanel("Run");
            panel.AddPushButton("Kept", bundleYaml: "context_menu: true");
            var misplacedMenu = Path.Combine(panel.PanelPath, "Nested.contextmenu");
            Directory.CreateDirectory(misplacedMenu);
            TestExtensionBuilder.CreatePushButton(misplacedMenu, "Inside", bundleYaml: "context_menu: true");

            Assert.That(DescribeGroups(CollectFlagged(builder)), Is.EqualTo(new[] { "Tools: Kept" }));
        }

        private TestExtensionBuilder CreateExtension(string extensionName)
        {
            return new TestExtensionBuilder(TestTempDir, extensionName).Create();
        }

        private static List<(string Title, List<ContextMenuNode> Nodes)> CollectFlagged(
            TestExtensionBuilder builder,
            ILogger logger = null)
        {
            var extension = ParseInstalledExtensions(new[] { builder.ExtensionPath }).Single();

            return ContextMenuModelBuilder.CollectFlaggedButtons(
                extension.Children, new BuildSettings("2026", false), AssemblyPath, logger);
        }

        private static IEnumerable<string> DescribeGroups(IEnumerable<(string Title, List<ContextMenuNode> Nodes)> groups)
        {
            return groups.Select(group => $"{group.Title}: {string.Join(",", Describe(group.Nodes))}").ToList();
        }

        private string CreateContextMenu(string extensionName, out TestExtensionBuilder builder)
        {
            builder = new TestExtensionBuilder(TestTempDir, extensionName);
            builder.Create();
            var menu = Path.Combine(builder.ExtensionPath, "Menu.contextmenu");
            Directory.CreateDirectory(menu);
            return menu;
        }

        private static List<ContextMenuNode> BuildModel(TestExtensionBuilder builder, ILogger logger = null)
        {
            var extension = ParseInstalledExtensions(new[] { builder.ExtensionPath }).Single();
            var container = extension.Children.Single(child => child.Type == CommandComponentType.ContextMenu);

            return ContextMenuModelBuilder.Build(container, new BuildSettings("2026", false), AssemblyPath, logger);
        }

        private static ContextMenuCommandNode Command(string title)
        {
            return new ContextMenuCommandNode(title, title, AssemblyPath, null, string.Empty);
        }

        private static IEnumerable<string> Describe(IEnumerable<ContextMenuNode> nodes)
        {
            return nodes.Select(node => node switch
            {
                ContextMenuCommandNode command => command.Title,
                ContextMenuSubmenuNode submenu => $"{submenu.Title}({string.Join(",", Describe(submenu.Children))})",
                _ => "---"
            }).ToList();
        }

        private sealed class RecordingLogger : ILogger
        {
            public List<string> Warnings { get; } = new List<string>();
            public List<string> Errors { get; } = new List<string>();

            public void Info(string message) { }
            public void Debug(string message) { }
            public void Warning(string message) => Warnings.Add(message);
            public void Error(string message) => Errors.Add(message);
        }
    }
}
