using pyRevitLoader.Tests.TestSupport;
using pyRevitExtensionParser;
using System.IO;
using System.Linq;
using NUnit.Framework;
using static pyRevitExtensionParser.ExtensionParser;

namespace pyRevitLoader.Integration.Tests
{
    [Category("HostFree")]
    [Category("Integration")]
    internal class ParsedBundleTests : pyRevitLoader.Tests.TestSupport.TempFileTestBase
    {
        private IEnumerable<ParsedExtension>? _installedExtensions;

        private static readonly MockLogger _mockLogger = new MockLogger();

        [SetUp]
        public void Setup()
        {
            var testBundlePath = Path.Combine(pyRevit.Tests.TestSupport.RepositoryPaths.Root, "extensions", "pyRevitDevTools.extension");
            _installedExtensions = ParseInstalledExtensions(new[] { testBundlePath });
        }

        [Test]
        public void ParsingBundleFiles()
        {
            if (_installedExtensions != null)
            {
                foreach (var parsedExtension in _installedExtensions)
                {
                    PrintBundleDataRecursively(parsedExtension);
                }
                Assert.Pass("Bundle file parsing completed.");
            }
            else
            {
                Assert.Fail("No installed extensions found.");
            }
        }

        [Test]
        public void ParseBundleLayouts()
        {
            if (_installedExtensions != null)
            {
                foreach (var parsedExtension in _installedExtensions)
                {
                    PrintLayoutRecursively(parsedExtension);
                }
                Assert.Pass("...");
            }
            else
            {
                Assert.Fail("...");
            }
        }
        public void PrintBundleDataRecursively(ParsedComponent parsedComponent, int level = 0)
        {
            // Only print components that have bundle files
            if (!string.IsNullOrEmpty(parsedComponent.BundleFile))
            {
                var indent = new string('-', level * 2);
                TestContext.Out.WriteLine($"{indent}[BUNDLE] {parsedComponent.Name}");
                TestContext.Out.WriteLine($"{indent}  Display Name: {parsedComponent.DisplayName ?? "N/A"}");
                TestContext.Out.WriteLine($"{indent}  Bundle File: {parsedComponent.BundleFile}");

                try
                {
                    var bundleData = BundleParser.BundleYamlParser.Parse(parsedComponent.BundleFile);

                    if (bundleData.Titles?.Count > 0)
                    {
                        TestContext.Out.WriteLine($"{indent}  Bundle Titles:");
                        foreach (var title in bundleData.Titles)
                        {
                            TestContext.Out.WriteLine($"{indent}    {title.Key}: {title.Value}");
                        }
                    }

                    if (bundleData.Tooltips?.Count > 0)
                    {
                        TestContext.Out.WriteLine($"{indent}  Bundle Tooltips:");
                        foreach (var tooltip in bundleData.Tooltips)
                        {
                            // Truncate long tooltips for readability
                            var truncatedTooltip = tooltip.Value.Length > 100
                                ? tooltip.Value.Substring(0, 100) + "..."
                                : tooltip.Value;
                            TestContext.Out.WriteLine($"{indent}    {tooltip.Key}: {truncatedTooltip}");
                        }
                    }

                    if (!string.IsNullOrEmpty(bundleData.Author))
                    {
                        TestContext.Out.WriteLine($"{indent}  Bundle Author: {bundleData.Author}");
                    }

                    if (bundleData.LayoutOrder?.Count > 0)
                    {
                        TestContext.Out.WriteLine($"{indent}  Layout Order: [{string.Join(", ", bundleData.LayoutOrder)}]");
                    }

                    if (!string.IsNullOrEmpty(bundleData.MinRevitVersion))
                    {
                        TestContext.Out.WriteLine($"{indent}  Min Revit Version: {bundleData.MinRevitVersion}");
                    }

                    // Print context information
                    if (!string.IsNullOrEmpty(bundleData.Context))
                    {
                        TestContext.Out.WriteLine($"{indent}  Context (raw): {bundleData.Context}");
                    }
                    if (bundleData.ContextItems?.Count > 0)
                    {
                        TestContext.Out.WriteLine($"{indent}  Context Items: [{string.Join(", ", bundleData.ContextItems)}]");
                    }
                    if (bundleData.ContextRules?.Count > 0)
                    {
                        TestContext.Out.WriteLine($"{indent}  Context Rules:");
                        foreach (var rule in bundleData.ContextRules)
                        {
                            TestContext.Out.WriteLine($"{indent}    {rule.RuleType}: [{string.Join(", ", rule.Items)}]");
                        }
                    }
                    var formattedContext = bundleData.GetFormattedContext();
                    TestContext.Out.WriteLine($"{indent}  Context (formatted): {formattedContext}");
                }
                catch (System.Exception ex)
                {
                    TestContext.Out.WriteLine($"{indent}  [BUNDLE PARSE ERROR]: {ex.Message}");
                }

                TestContext.Out.WriteLine($"{indent}  --------------------------------");
            }

            if (parsedComponent.Children != null)
            {
                foreach (var child in parsedComponent.Children)
                {
                    PrintBundleDataRecursively(child, level + 1);
                }
            }
        }
        public void PrintLayoutRecursively(ParsedComponent parsedComponent)
        {
            TestContext.Out.WriteLine($"{parsedComponent.Name}");
            if (parsedComponent.LayoutOrder == null)
            {
                TestContext.Out.WriteLine($"-- No layout order");
            }
            else
            {
                foreach (var str in parsedComponent.LayoutOrder)
                {
                    TestContext.Out.WriteLine($"-- {str}");
                }
            }

            TestContext.Out.WriteLine($"*******************************");

            if (parsedComponent.Children != null)
            {
                foreach (var child in parsedComponent.Children)
                {
                    PrintLayoutRecursively(child);
                }
            }
        }

        [Test]
        public void TestContextListParsing()
        {
            // Test parsing context as a list (from Test pyRevit Bundle.pushbutton)
            var yamlContent = @"title:
  en_us: Test Context
context:
  - OST_Walls
  - OST_TextNotes
";
            var tempFile = Path.GetTempFileName();
            File.WriteAllText(tempFile, yamlContent);

            try
            {
                var bundle = BundleParser.BundleYamlParser.Parse(tempFile);

                TestContext.Out.WriteLine($"Context (raw): {bundle.Context ?? "null"}");
                TestContext.Out.WriteLine($"Context Items: [{string.Join(", ", bundle.ContextItems)}]");
                TestContext.Out.WriteLine($"Context (formatted): {bundle.GetFormattedContext()}");

                Assert.That(bundle.ContextItems, Has.Count.EqualTo(2));
                Assert.That(bundle.ContextItems, Contains.Item("OST_Walls"));
                Assert.That(bundle.ContextItems, Contains.Item("OST_TextNotes"));
                Assert.That(bundle.GetFormattedContext(), Is.EqualTo("(OST_Walls&OST_TextNotes)"));
            }
            finally
            {
                File.Delete(tempFile);
            }
        }

        [Test]
        public void TestContextSimpleStringParsing()
        {
            // Test parsing context as a simple string
            var yamlContent = @"title:
  en_us: Test Context
context: zero-doc
";
            var tempFile = Path.GetTempFileName();
            File.WriteAllText(tempFile, yamlContent);

            try
            {
                var bundle = BundleParser.BundleYamlParser.Parse(tempFile);

                TestContext.Out.WriteLine($"Context (raw): {bundle.Context ?? "null"}");
                TestContext.Out.WriteLine($"Context (formatted): {bundle.GetFormattedContext()}");

                Assert.That(bundle.Context, Is.EqualTo("zero-doc"));
                Assert.That(bundle.GetFormattedContext(), Is.EqualTo("(zero-doc)"));
            }
            finally
            {
                File.Delete(tempFile);
            }
        }

        [Test]
        public void TestContextRulesParsing()
        {
            // Test parsing context with rules (any:, all:, etc.)
            var yamlContent = @"title:
  en_us: Test Context Rules
context:
  any:
    - OST_Walls
    - OST_Doors
  not_all:
    - OST_TextNotes
";
            var tempFile = Path.GetTempFileName();
            File.WriteAllText(tempFile, yamlContent);

            try
            {
                var bundle = BundleParser.BundleYamlParser.Parse(tempFile);

                TestContext.Out.WriteLine($"Context Rules Count: {bundle.ContextRules?.Count ?? 0}");
                if (bundle.ContextRules != null)
                {
                    foreach (var rule in bundle.ContextRules)
                    {
                        TestContext.Out.WriteLine($"  Rule: {rule.RuleType} -> [{string.Join(", ", rule.Items)}]");
                        TestContext.Out.WriteLine($"  Formatted: {rule.ToFormattedString()}");
                    }
                }
                TestContext.Out.WriteLine($"Context (formatted): {bundle.GetFormattedContext()}");

                Assert.That(bundle.ContextRules, Has.Count.EqualTo(2));

                var anyRule = bundle.ContextRules.FirstOrDefault(r => r.RuleType == "any");
                Assert.That(anyRule, Is.Not.Null);
                Assert.That(anyRule.Items, Contains.Item("OST_Walls"));
                Assert.That(anyRule.Items, Contains.Item("OST_Doors"));
                Assert.That(anyRule.ToFormattedString(), Is.EqualTo("(OST_Walls|OST_Doors)"));

                var notAllRule = bundle.ContextRules.FirstOrDefault(r => r.RuleType == "not_all");
                Assert.That(notAllRule, Is.Not.Null);
                Assert.That(notAllRule.Items, Contains.Item("OST_TextNotes"));
                Assert.That(notAllRule.ToFormattedString(), Is.EqualTo("!(OST_TextNotes)"));
            }
            finally
            {
                File.Delete(tempFile);
            }
        }

        [Test]
        public void TestContextListParsesExactRuleEntries()
        {
            var yamlContent = @"title:
  en_us: Test Exact Context Rule
context:
  - exact:
    - OST_Dimensions
";
            var tempFile = Path.GetTempFileName();
            File.WriteAllText(tempFile, yamlContent);

            try
            {
                var bundle = BundleParser.BundleYamlParser.Parse(tempFile);

                Assert.That(bundle.ContextItems, Is.Empty);
                Assert.That(bundle.ContextRules, Has.Count.EqualTo(1));

                var exactRule = bundle.ContextRules.FirstOrDefault(r => r.RuleType == "exact");
                Assert.That(exactRule, Is.Not.Null);
                Assert.That(exactRule.Items, Is.EqualTo(new[] { "OST_Dimensions" }));
                Assert.That(bundle.GetFormattedContext(), Is.EqualTo("(OST_Dimensions;)"));
            }
            finally
            {
                File.Delete(tempFile);
            }
        }

        [Test]
        public void TestContextListParsesMixedScalarAndRuleEntries()
        {
            var yamlContent = @"title:
  en_us: Test Mixed Context List
context:
  - doc-project
  - exact:
    - OST_Dimensions
";
            var tempFile = Path.GetTempFileName();
            File.WriteAllText(tempFile, yamlContent);

            try
            {
                var bundle = BundleParser.BundleYamlParser.Parse(tempFile);

                Assert.That(bundle.ContextItems, Is.EqualTo(new[] { "doc-project" }));
                Assert.That(bundle.ContextRules, Has.Count.EqualTo(1));
                Assert.That(bundle.GetFormattedContext(), Is.EqualTo("(doc-project)&(OST_Dimensions;)"));
            }
            finally
            {
                File.Delete(tempFile);
            }
        }

        [Test]
        public void TestDefaultContextWhenNotSpecified()
        {
            // Test that context is null when not specified (no availability class will be created)
            var yamlContent = @"title:
  en_us: Test No Context
";
            var tempFile = Path.GetTempFileName();
            File.WriteAllText(tempFile, yamlContent);

            try
            {
                var bundle = BundleParser.BundleYamlParser.Parse(tempFile);

                TestContext.Out.WriteLine($"Context (raw): {bundle.Context ?? "null"}");
                TestContext.Out.WriteLine($"Context (formatted): {bundle.GetFormattedContext() ?? "null"}");

                Assert.That(bundle.Context, Is.Null.Or.Empty);
                Assert.That(bundle.GetFormattedContext(), Is.Null);
            }
            finally
            {
                File.Delete(tempFile);
            }
        }

        [Test]
        public void TestGeneratedCodeContainsContextInAvailabilityClass()
        {
            // Test that the generated C# code includes the context in the availability class constructor
            var testBundlePath = Path.Combine(pyRevit.Tests.TestSupport.RepositoryPaths.Root, "extensions", "pyRevitDevTools.extension");
            var extensions = ParseInstalledExtensions(new[] { testBundlePath });
            var extension = extensions.First();

            // Find the Test pyRevit Bundle component by DisplayName
            var allComponents = GetAllComponentsFlat(extension);
            var testBundleButton = allComponents.FirstOrDefault(c => c.DisplayName == "Test pyRevit Bundle");

            Assert.That(testBundleButton, Is.Not.Null, "Test pyRevit Bundle should be found");
            Assert.That(testBundleButton.Context, Is.Not.Null.And.Not.Empty, "Context should be set on component");

            TestContext.Out.WriteLine($"Component Name: {testBundleButton.Name}");
            TestContext.Out.WriteLine($"Component UniqueId: {testBundleButton.UniqueId}");
            TestContext.Out.WriteLine($"Component Context: {testBundleButton.Context}");

            // Generate code
            var codeGenerator = new pyRevitAssemblyBuilder.AssemblyMaker.RoslynCommandTypeGenerator(_mockLogger);
            var generatedCode = codeGenerator.GenerateExtensionCode(extension, "2024");

            // Sanitize the class name to match what's generated
            var expectedClassName = SanitizeClassName(testBundleButton.UniqueId);
            var expectedAvailClassName = $"{expectedClassName}_avail";

            TestContext.Out.WriteLine($"Expected class name: {expectedClassName}");
            TestContext.Out.WriteLine($"Expected avail class name: {expectedAvailClassName}");

            // Check that the availability class exists with correct context
            Assert.That(generatedCode, Does.Contain($"public class {expectedAvailClassName} : ScriptCommandExtendedAvail"),
                "Generated code should contain availability class");

            // Check that the context is passed correctly (should contain OST_Walls)
            Assert.That(generatedCode, Does.Contain("(OST_Walls&OST_TextNotes)"),
                "Generated code should contain the formatted context string");

            // Print the relevant section of generated code for debugging
            var lines = generatedCode.Split('\n');
            var inAvailClass = false;
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Contains(expectedAvailClassName))
                {
                    inAvailClass = true;
                    TestContext.Out.WriteLine($"=== Found availability class at line {i} ===");
                }
                if (inAvailClass)
                {
                    TestContext.Out.WriteLine(lines[i]);
                    if (lines[i].Trim() == "}")
                    {
                        inAvailClass = false;
                        TestContext.Out.WriteLine($"=== End of availability class ===");
                        break;
                    }
                }
            }
        }

        [Test]
        public void TestContextFromPythonScript()
        {
            // Test that context is parsed correctly from script.py __context__ variable
            // This tests the "Test pyRevit Button.pushbutton" which has __context__ = ['OST_Walls', 'OST_TextNotes']
            var testBundlePath = Path.Combine(pyRevit.Tests.TestSupport.RepositoryPaths.Root, "extensions", "pyRevitDevTools.extension");
            var extensions = ParseInstalledExtensions(new[] { testBundlePath });
            var extension = extensions.First();

            // Find the Test pyRevit Button component by DisplayName
            var allComponents = GetAllComponentsFlat(extension);
            var testButton = allComponents.FirstOrDefault(c => c.DisplayName == "Test pyRevit Button");

            Assert.That(testButton, Is.Not.Null, "Test pyRevit Button should be found");

            TestContext.Out.WriteLine($"Component Name: {testButton.Name}");
            TestContext.Out.WriteLine($"Component DisplayName: {testButton.DisplayName}");
            TestContext.Out.WriteLine($"Script Path: {testButton.ScriptPath}");
            TestContext.Out.WriteLine($"Context: {testButton.Context}");

            // The script.py has __context__ = ['OST_Walls', 'OST_TextNotes']
            // This should be formatted as (OST_Walls&OST_TextNotes)
            Assert.That(testButton.Context, Is.EqualTo("(OST_Walls&OST_TextNotes)"),
                "Context should be parsed from script.py __context__ variable");
        }

        [Test]
        public void TestContextFromPythonScriptOverriddenByBundle()
        {
            // When bundle.yaml has context defined, it should take precedence over script.py
            // The Test pyRevit Bundle.pushbutton has context in bundle.yaml
            var testBundlePath = Path.Combine(pyRevit.Tests.TestSupport.RepositoryPaths.Root, "extensions", "pyRevitDevTools.extension");
            var extensions = ParseInstalledExtensions(new[] { testBundlePath });
            var extension = extensions.First();

            // Find the Test pyRevit Bundle component by DisplayName
            var allComponents = GetAllComponentsFlat(extension);
            var testBundle = allComponents.FirstOrDefault(c => c.DisplayName == "Test pyRevit Bundle");

            Assert.That(testBundle, Is.Not.Null, "Test pyRevit Bundle should be found");

            TestContext.Out.WriteLine($"Component Name: {testBundle.Name}");
            TestContext.Out.WriteLine($"Context: {testBundle.Context}");

            // Bundle.yaml has context: [OST_Walls, OST_TextNotes]
            Assert.That(testBundle.Context, Is.EqualTo("(OST_Walls&OST_TextNotes)"),
                "Context should be from bundle.yaml");
        }

        [Test]
        public void TestLocaleAliasKeysAreParsed()
        {
            var yamlContent = @"title:
  english: English Alias Title
tooltip:
  german: Deutscher Alias Tooltip
";
            var tempFile = Path.GetTempFileName();
            File.WriteAllText(tempFile, yamlContent);

            try
            {
                var bundle = BundleParser.BundleYamlParser.Parse(tempFile);
                Assert.That(bundle.Titles.ContainsKey("en_us"), Is.True);
                Assert.That(bundle.Titles["en_us"], Is.EqualTo("English Alias Title"));
                Assert.That(bundle.Tooltips.ContainsKey("de_de"), Is.True);
                Assert.That(bundle.Tooltips["de_de"], Is.EqualTo("Deutscher Alias Tooltip"));
            }
            finally
            {
                File.Delete(tempFile);
            }
        }

        [Test]
        public void TestIsBetaKeyIsSupported()
        {
            var yamlContent = @"title: Test
is_beta: true
";
            var tempFile = Path.GetTempFileName();
            File.WriteAllText(tempFile, yamlContent);

            try
            {
                var bundle = BundleParser.BundleYamlParser.Parse(tempFile);
                Assert.That(bundle.IsBeta, Is.True);
            }
            finally
            {
                File.Delete(tempFile);
            }
        }

        [Test]
        public void TestInheritIconKeyDefaultsTrueAndSupportsFalse()
        {
            var defaultFile = Path.GetTempFileName();
            var falseFile = Path.GetTempFileName();
            File.WriteAllText(defaultFile, "title: Test\n");
            File.WriteAllText(falseFile, "title: Test\ninherit_icon: false\n");

            try
            {
                var defaultBundle = BundleParser.BundleYamlParser.Parse(defaultFile);
                var falseBundle = BundleParser.BundleYamlParser.Parse(falseFile);

                Assert.That(defaultBundle.InheritIcon, Is.True);
                Assert.That(falseBundle.InheritIcon, Is.False);
            }
            finally
            {
                File.Delete(defaultFile);
                File.Delete(falseFile);
            }
        }

        [Test]
        public void TestLargeIconKeyDefaultsFalseAndSupportsTrue()
        {
            var defaultFile = Path.GetTempFileName();
            var trueFile = Path.GetTempFileName();
            File.WriteAllText(defaultFile, "title: Test\n");
            File.WriteAllText(trueFile, "title: Test\nlarge_icon: true\n");

            try
            {
                var defaultBundle = BundleParser.BundleYamlParser.Parse(defaultFile);
                var trueBundle = BundleParser.BundleYamlParser.Parse(trueFile);

                Assert.That(defaultBundle.LargeIcon, Is.False);
                Assert.That(trueBundle.LargeIcon, Is.True);
            }
            finally
            {
                File.Delete(defaultFile);
                File.Delete(trueFile);
            }
        }

        [Test]
        public void TestShowTextKeyDefaultsTrueAndSupportsFalse()
        {
            var defaultFile = Path.GetTempFileName();
            var falseFile = Path.GetTempFileName();
            File.WriteAllText(defaultFile, "title: Test\n");
            File.WriteAllText(falseFile, "title: Test\nshow_text: false\n");

            try
            {
                var defaultBundle = BundleParser.BundleYamlParser.Parse(defaultFile);
                var falseBundle = BundleParser.BundleYamlParser.Parse(falseFile);

                Assert.That(defaultBundle.ShowText, Is.True);
                Assert.That(falseBundle.ShowText, Is.False);
            }
            finally
            {
                File.Delete(defaultFile);
                File.Delete(falseFile);
            }
        }

        [Test]
        public void TestParsedComponentInheritIconDefaultsAndOverrides()
        {
            var extensionDir = Path.Combine(Path.GetTempPath(), $"InheritIcon_{System.Guid.NewGuid():N}.extension");
            var defaultPulldownDir = Path.Combine(extensionDir, "Test.panel", "Default.pulldown");
            var disabledPulldownDir = Path.Combine(extensionDir, "Test.panel", "Disabled.pulldown");
            Directory.CreateDirectory(defaultPulldownDir);
            Directory.CreateDirectory(disabledPulldownDir);

            try
            {
                File.WriteAllText(Path.Combine(defaultPulldownDir, "bundle.yaml"), "title: Default\n");
                File.WriteAllText(Path.Combine(disabledPulldownDir, "bundle.yaml"), "title: Disabled\ninherit_icon: false\n");

                var parsedExtension = ParseInstalledExtensions(new[] { extensionDir }).First();
                var components = GetAllComponentsFlat(parsedExtension).ToList();
                var defaultPulldown = components.First(c => c.DisplayName == "Default");
                var disabledPulldown = components.First(c => c.DisplayName == "Disabled");

                Assert.That(defaultPulldown.InheritIcon, Is.True);
                Assert.That(disabledPulldown.InheritIcon, Is.False);
            }
            finally
            {
                if (Directory.Exists(extensionDir))
                    Directory.Delete(extensionDir, true);
            }
        }

        [Test]
        public void TestStackShowTextDefaultsTrueAndReachesParsedComponent()
        {
            var extensionDir = Path.Combine(Path.GetTempPath(), $"StackShowText_{System.Guid.NewGuid():N}.extension");
            var plainStackDir = Path.Combine(extensionDir, "Test.panel", "Plain.stack");
            var iconOnlyStackDir = Path.Combine(extensionDir, "Test.panel", "Icons.stack");
            Directory.CreateDirectory(plainStackDir);
            Directory.CreateDirectory(iconOnlyStackDir);

            try
            {
                File.WriteAllText(Path.Combine(plainStackDir, "bundle.yaml"), "title: Plain\n");
                File.WriteAllText(Path.Combine(iconOnlyStackDir, "bundle.yaml"), "title: Icons\nshow_text: false\n");

                var parsedExtension = ParseInstalledExtensions(new[] { extensionDir }).First();
                var components = GetAllComponentsFlat(parsedExtension).ToList();

                Assert.That(components.First(c => c.DisplayName == "Plain").ShowText, Is.True);
                Assert.That(components.First(c => c.DisplayName == "Icons").ShowText, Is.False);
            }
            finally
            {
                if (Directory.Exists(extensionDir))
                    Directory.Delete(extensionDir, true);
            }
        }

        [Test]
        public void TestNestedStackPulldownAndSplitInheritIconParsing()
        {
            var extensionDir = Path.Combine(Path.GetTempPath(), $"NestedInheritIcon_{System.Guid.NewGuid():N}.extension");
            var stackDir = Path.Combine(extensionDir, "Test.panel", "Icon Stack.stack");
            var disabledPulldownDir = Path.Combine(stackDir, "Stack Pulldown.pulldown");
            var disabledSplitDir = Path.Combine(stackDir, "Stack Split.splitbutton");
            var defaultSplitDir = Path.Combine(stackDir, "Default Split.splitbutton");
            Directory.CreateDirectory(disabledPulldownDir);
            Directory.CreateDirectory(disabledSplitDir);
            Directory.CreateDirectory(defaultSplitDir);

            try
            {
                File.WriteAllText(Path.Combine(stackDir, "bundle.yaml"), "title: Icon Stack\ninherit_icon: false\nlarge_icon: true\n");
                File.WriteAllText(Path.Combine(disabledPulldownDir, "bundle.yaml"), "title: Stack Pulldown\ninherit_icon: false\nlarge_icon: true\n");
                File.WriteAllText(Path.Combine(disabledSplitDir, "bundle.yaml"), "title: Stack Split\ninherit_icon: false\nlarge_icon: true\n");
                File.WriteAllText(Path.Combine(defaultSplitDir, "bundle.yaml"), "title: Default Split\n");

                var parsedExtension = ParseInstalledExtensions(new[] { extensionDir }).First();
                var components = GetAllComponentsFlat(parsedExtension).ToList();
                var stack = components.First(c => c.DisplayName == "Icon Stack");
                var disabledPulldown = components.First(c => c.DisplayName == "Stack Pulldown");
                var disabledSplit = components.First(c => c.DisplayName == "Stack Split");
                var defaultSplit = components.First(c => c.DisplayName == "Default Split");

                Assert.That(stack.InheritIcon, Is.False);
                Assert.That(stack.LargeIcon, Is.True);
                Assert.That(disabledPulldown.InheritIcon, Is.False);
                Assert.That(disabledPulldown.LargeIcon, Is.True);
                Assert.That(disabledSplit.InheritIcon, Is.False);
                Assert.That(disabledSplit.LargeIcon, Is.True);
                Assert.That(defaultSplit.InheritIcon, Is.True);
                Assert.That(defaultSplit.LargeIcon, Is.False);
            }
            finally
            {
                if (Directory.Exists(extensionDir))
                    Directory.Delete(extensionDir, true);
            }
        }

        [Test]
        public void TestEngineTypeIsNotEmittedByDefaultForPythonScripts()
        {
            var extensionDir = Path.Combine(Path.GetTempPath(), $"EngineTypeDefault_{System.Guid.NewGuid():N}.extension");
            var bundleDir = Path.Combine(extensionDir, "Test.panel", "Cpy.pushbutton");
            Directory.CreateDirectory(bundleDir);

            try
            {
                File.WriteAllText(Path.Combine(bundleDir, "script.py"), "#! python3\nprint(3/0)\n");

                var parsedExtension = ParseInstalledExtensions(new[] { extensionDir }).First();
                var codeGenerator = new pyRevitAssemblyBuilder.AssemblyMaker.RoslynCommandTypeGenerator(_mockLogger);
                var generatedCode = codeGenerator.GenerateExtensionCode(parsedExtension, "2024");

                Assert.That(generatedCode, Does.Not.Contain("\\\"type\\\":\\\"IronPython\\\""),
                    "Default IronPython engine type should not be emitted into engine configs.");
            }
            finally
            {
                if (Directory.Exists(extensionDir))
                    Directory.Delete(extensionDir, true);
            }
        }

        [Test]
        public void TestEngineTypeIsEmittedWhenExplicitlyConfigured()
        {
            var extensionDir = Path.Combine(Path.GetTempPath(), $"EngineTypeExplicit_{System.Guid.NewGuid():N}.extension");
            var bundleDir = Path.Combine(extensionDir, "Test.panel", "Cmd.pushbutton");
            Directory.CreateDirectory(bundleDir);

            try
            {
                File.WriteAllText(Path.Combine(bundleDir, "script.py"), "print('ok')\n");
                File.WriteAllText(Path.Combine(bundleDir, "bundle.yaml"), "engine:\n  type: IronPython\n");

                var parsedExtension = ParseInstalledExtensions(new[] { extensionDir }).First();
                var codeGenerator = new pyRevitAssemblyBuilder.AssemblyMaker.RoslynCommandTypeGenerator(_mockLogger);
                var generatedCode = codeGenerator.GenerateExtensionCode(parsedExtension, "2024");

                Assert.That(generatedCode, Does.Contain("\\\"type\\\":\\\"IronPython\\\""),
                    "Explicit engine.type from bundle.yaml should be emitted into engine configs.");
                Assert.That(generatedCode, Does.Contain("\\\"type_explicit\\\":true"),
                    "Explicit engine.type should set type_explicit marker in engine configs.");
            }
            finally
            {
                if (Directory.Exists(extensionDir))
                    Directory.Delete(extensionDir, true);
            }
        }

        [Category("HostFree")]
        [Category("Unit")]
        [Test]
        public void TestPaddedEngineTypeIsTrimmed()
        {
            var extensionDir = Path.Combine(Path.GetTempPath(), $"EngineTypePadded_{System.Guid.NewGuid():N}.extension");
            var bundleDir = Path.Combine(extensionDir, "Test.panel", "Cmd.pushbutton");
            Directory.CreateDirectory(bundleDir);

            try
            {
                File.WriteAllText(Path.Combine(bundleDir, "script.py"), "print('ok')\n");
                File.WriteAllText(Path.Combine(bundleDir, "bundle.yaml"), "engine:\n  type: \" CPython \"\n");

                var parsedExtension = ParseInstalledExtensions(new[] { extensionDir }).First();
                var codeGenerator = new pyRevitAssemblyBuilder.AssemblyMaker.RoslynCommandTypeGenerator(_mockLogger);
                var generatedCode = codeGenerator.GenerateExtensionCode(parsedExtension, "2024");

                Assert.That(generatedCode, Does.Contain("\\\"type\\\":\\\"CPython\\\""),
                    "A padded engine.type should be emitted trimmed.");
            }
            finally
            {
                if (Directory.Exists(extensionDir))
                    Directory.Delete(extensionDir, true);
            }
        }

        [Category("HostFree")]
        [Category("Unit")]
        [TestCase("{ \"engine\": \"CPython\" }", "cpython")]
        [TestCase("{ \"engine\": { \"type\": \"cpython\", \"clean\": true } }", "cpython")]
        [TestCase("{ \"engine\": \"IronPython\" }", "ironpython")]
        [TestCase("{ \"engine\": { \"clean\": true } }", null)]
        [TestCase("{ \"engine\": \"python3\" }", null)]
        public void TestExtensionJsonDeclaresPythonEngine(string extensionJson, string? expected)
        {
            var extension = ParseExtensionWithEngine(extensionJson, null, out var extensionDir);
            try
            {
                Assert.That(extension.DeclaredPythonEngine, Is.EqualTo(expected));
            }
            finally
            {
                Directory.Delete(extensionDir, true);
            }
        }

        [Category("HostFree")]
        [Category("Unit")]
        [Test]
        public void TestDeclaredCPythonEngineIsADefaultForPythonCommands()
        {
            var extension = ParseExtensionWithEngine("{ \"engine\": \"cpython\" }", null, out var extensionDir);
            try
            {
                var command = extension.CollectCommandComponents().Single();
                var engineCfgs = pyRevitAssemblyBuilder.AssemblyMaker.CommandGenerationUtilities.BuildEngineConfigs(
                    command, command.ScriptPath, extension);

                Assert.That(engineCfgs, Does.Contain("\"type\":\"CPython\""));
                Assert.That(engineCfgs, Does.Not.Contain("type_explicit"));
            }
            finally
            {
                Directory.Delete(extensionDir, true);
            }
        }

        [Category("HostFree")]
        [Category("Unit")]
        [Test]
        public void TestBundleEngineTypeOverridesExtensionDeclaration()
        {
            var extension = ParseExtensionWithEngine(
                "{ \"engine\": \"cpython\" }", "engine:\n  type: IronPython\n", out var extensionDir);
            try
            {
                var command = extension.CollectCommandComponents().Single();
                var engineCfgs = pyRevitAssemblyBuilder.AssemblyMaker.CommandGenerationUtilities.BuildEngineConfigs(
                    command, command.ScriptPath, extension);

                Assert.That(engineCfgs, Does.Contain("\"type\":\"IronPython\""));
                Assert.That(engineCfgs, Does.Contain("\"type_explicit\":true"));
            }
            finally
            {
                Directory.Delete(extensionDir, true);
            }
        }

        [Category("HostFree")]
        [Category("Unit")]
        [Test]
        public void TestNoExtensionDeclarationLeavesEngineTypeUnset()
        {
            var extension = ParseExtensionWithEngine("{}", null, out var extensionDir);
            try
            {
                var command = extension.CollectCommandComponents().Single();
                var engineCfgs = pyRevitAssemblyBuilder.AssemblyMaker.CommandGenerationUtilities.BuildEngineConfigs(
                    command, command.ScriptPath, extension);

                Assert.That(extension.DeclaresCPython, Is.False);
                Assert.That(engineCfgs, Does.Not.Contain("\"type\""));
                Assert.That(engineCfgs, Does.Not.Contain("type_explicit"));
            }
            finally
            {
                Directory.Delete(extensionDir, true);
            }
        }

        [Category("HostFree")]
        [Category("Unit")]
        [Test]
        [NonParallelizable]
        public void TestUnsupportedExtensionDeclarationWarnsAndIsIgnored()
        {
            var warnings = new WarningCapture();
            ParsedExtension extension;
            string extensionDir;
            SetLogger(warnings);
            try
            {
                extension = ParseExtensionWithEngine("{ \"engine\": \"python3\" }", null, out extensionDir);
            }
            finally
            {
                SetLogger(null);
            }

            try
            {
                var command = extension.CollectCommandComponents().Single();
                var engineCfgs = pyRevitAssemblyBuilder.AssemblyMaker.CommandGenerationUtilities.BuildEngineConfigs(
                    command, command.ScriptPath, extension);

                Assert.That(warnings.Messages,
                    Has.Some.Contains("Ignoring unsupported extension Python engine declaration: python3"));
                Assert.That(extension.DeclaredPythonEngine, Is.Null);
                Assert.That(extension.DeclaresCPython, Is.False);
                Assert.That(engineCfgs, Does.Not.Contain("\"type\""));
            }
            finally
            {
                Directory.Delete(extensionDir, true);
            }
        }

        [Category("HostFree")]
        [Category("Unit")]
        [Category("Regression")]
        [Test]
        public void TestMainThreadOptionIsNotWrittenForPythonCommands()
        {
            var extension = ParseExtensionWithEngine("{}", "engine:\n  mainthread: true\n", out var extensionDir);
            try
            {
                var command = extension.CollectCommandComponents().Single();
                var engineCfgs = pyRevitAssemblyBuilder.AssemblyMaker.CommandGenerationUtilities.BuildEngineConfigs(
                    command, command.ScriptPath, extension);

                Assert.That(command.Engine.MainThread, Is.True);
                Assert.That(engineCfgs, Does.Not.Contain("mainthread"));
            }
            finally
            {
                Directory.Delete(extensionDir, true);
            }
        }

        [Category("HostFree")]
        [Category("Unit")]
        [TestCase(false, null, "{\"clean\":true,\"full_frame\":true,\"persistent\":true}")]
        [TestCase(true, null, "{\"clean\":false,\"full_frame\":true,\"persistent\":true}")]
        [TestCase(false, "CPython", "{\"clean\":true,\"full_frame\":true,\"persistent\":true,\"type\":\"CPython\"}")]
        public void TestStartupEngineConfigs(bool sharedSessionEngine, string? engineType, string expected)
        {
            var configs = pyRevitAssemblyBuilder.SessionManager.SessionManagerService.BuildStartupEngineConfigs(
                sharedSessionEngine, engineType);

            Assert.That(configs, Is.EqualTo(expected));
        }

        private sealed class WarningCapture : IParserLogger
        {
            public List<string> Messages { get; } = new List<string>();
            public void Debug(string message) { }
            public void Info(string message) { }
            public void Warning(string message) => Messages.Add(message);
            public void Error(string message) { }
        }

        private static ParsedExtension ParseExtensionWithEngine(string extensionJson, string? bundleYaml, out string extensionDir)
        {
            extensionDir = Path.Combine(Path.GetTempPath(), $"DeclaredEngine_{System.Guid.NewGuid():N}.extension");
            var bundleDir = Path.Combine(extensionDir, "Test.tab", "Test.panel", "Cmd.pushbutton");
            Directory.CreateDirectory(bundleDir);
            File.WriteAllText(Path.Combine(extensionDir, "extension.json"), extensionJson);
            File.WriteAllText(Path.Combine(bundleDir, "script.py"), "print('ok')\n");
            if (bundleYaml != null)
                File.WriteAllText(Path.Combine(bundleDir, "bundle.yaml"), bundleYaml);
            return ParseInstalledExtensions(new[] { extensionDir }).First();
        }

        [Test]
        public void TestNoButtonCommandsAreEmittedIntoGeneratedAssemblyCode()
        {
            var extensionDir = Path.Combine(Path.GetTempPath(), $"NoButton_{System.Guid.NewGuid():N}.extension");
            var bundleDir = Path.Combine(extensionDir, "Test.tab", "Tools.panel", "Hidden Command.nobutton");
            Directory.CreateDirectory(bundleDir);

            try
            {
                File.WriteAllText(Path.Combine(bundleDir, "script.py"), "print('ok')\n");

                var parsedExtension = ParseInstalledExtensions(new[] { extensionDir }).First();
                var noButtonCommand = parsedExtension.CollectCommandComponents().SingleOrDefault(c => c.Type == CommandComponentType.NoButton);
                var codeGenerator = new pyRevitAssemblyBuilder.AssemblyMaker.RoslynCommandTypeGenerator(_mockLogger);
                var generatedCode = codeGenerator.GenerateExtensionCode(parsedExtension, "2024");
                var expectedClassName = noButtonCommand != null ? SanitizeClassName(noButtonCommand.UniqueId) : string.Empty;

                Assert.That(noButtonCommand, Is.Not.Null, "NoButton commands should be collected for assembly generation.");
                Assert.That(noButtonCommand!.DisplayName, Is.EqualTo("Hidden Command"));
                Assert.That(generatedCode, Does.Contain($"public class {expectedClassName} : ScriptCommand"),
                    "Generated assembly code should include a command class for NoButton bundles.");
                Assert.That(generatedCode, Does.Contain("@\"" + Path.Combine(bundleDir, "script.py").Replace("\"", "\"\"") + "\""),
                    "Generated assembly code should keep the NoButton script path.");
            }
            finally
            {
                if (Directory.Exists(extensionDir))
                    Directory.Delete(extensionDir, true);
            }
        }

        private static IEnumerable<ParsedComponent> GetAllComponentsFlat(ParsedComponent component)
        {
            yield return component;
            if (component.Children != null)
            {
                foreach (var child in component.Children)
                {
                    foreach (var descendant in GetAllComponentsFlat(child))
                    {
                        yield return descendant;
                    }
                }
            }
        }

        private static string SanitizeClassName(string name)
        {
            var sb = new System.Text.StringBuilder();
            foreach (char c in name)
                sb.Append(char.IsLetterOrDigit(c) ? c : '_');

            // Fix for #3107: Match production code — C# class names cannot start with a digit.
            if (sb.Length > 0 && char.IsDigit(sb[0]))
                sb.Insert(0, '_');

            return sb.ToString();
        }

    }
}
