using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    /// <summary>
    /// Pins the UI Automation names and ids of the agent panel's controls, so screen readers can
    /// announce them and UI Automation tests can find them.
    /// </summary>
    /// <remarks>
    /// The panel's XAML is loaded with <c>XamlReader</c> at runtime, so a control without a name or
    /// a name that points at a missing string only shows up in Revit. These tests read the file
    /// that ships.
    /// </remarks>
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    public sealed class AgentPanelAutomationTests {
        private const string NameProperty = "AutomationProperties.Name";
        private const string IdProperty = "AutomationProperties.AutomationId";

        private static readonly HashSet<string> ActionableControls = new HashSet<string> {
            "Button", "CheckBox", "ToggleButton", "RadioButton", "ComboBox",
        };

        private static readonly Dictionary<string, string> NamesOtherThanTheVisibleText = new Dictionary<string, string> {
            ["AgentPanel.Documents.Choose"] = "joins the document title and note, which the checkbox shows as two runs of one TextBlock",
            ["AgentPanel.Log.Entry"] = "adds the row's expanded or collapsed state to its title",
        };

        private static readonly Regex MarkupName = new Regex(@"^\{(DynamicResource|Binding)\s+[^\s{}]+\s*\}$");
        private static readonly Regex DynamicResourceKey = new Regex(@"^\{DynamicResource\s+([^\s}]+)\s*\}$");

        [Fact]
        public void EveryActionableControlHasAnAutomationNameAndId() {
            var unnamed = Controls()
                .Where(control => IsBlank(control.Attribute(NameProperty)) || IsBlank(control.Attribute(IdProperty)))
                .Select(Describe)
                .ToList();

            Assert.True(unnamed.Count == 0, "Controls without an automation name or id: " + string.Join(", ", unnamed));
        }

        [Fact]
        public void AutomationIdsAreUnique() {
            var repeated = Controls()
                .Select(control => (string)control.Attribute(IdProperty))
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .GroupBy(id => id)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .ToList();

            Assert.True(repeated.Count == 0, "Repeated automation ids: " + string.Join(", ", repeated));
        }

        [Fact]
        public void AutomationNamesAreLocalizedOrBound() {
            var literal = Controls()
                .Where(control => control.Attribute(NameProperty) != null && !MarkupName.IsMatch(control.Attribute(NameProperty).Value.Trim()))
                .Select(Describe)
                .ToList();

            Assert.True(literal.Count == 0, "Automation names that are neither a DynamicResource string nor a binding: " + string.Join(", ", literal));
        }

        [Fact]
        public void AutomationNamesMatchTheVisibleText() {
            var mismatched = Controls()
                .Where(control => !NamesOtherThanTheVisibleText.ContainsKey((string)control.Attribute(IdProperty) ?? string.Empty))
                .Where(control => !ShowsItsName(control))
                .Select(Describe)
                .ToList();

            Assert.True(mismatched.Count == 0, "Automation names that differ from the control's visible text: " + string.Join(", ", mismatched));
        }

        [Fact]
        public void NamesOtherThanTheVisibleTextBelongToControlsThatStillExist() {
            var ids = new HashSet<string>(Controls().Select(control => (string)control.Attribute(IdProperty) ?? string.Empty));

            Assert.Empty(NamesOtherThanTheVisibleText.Keys.Where(id => !ids.Contains(id)));
        }

        [Fact]
        public void AutomationNamesUseStringsThePanelDefines() {
            var defined = new HashSet<string>(
                Load("AgentPanel.Strings_en_us.xaml").Root.Elements()
                    .Select(element => (string)element.Attribute(XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml"))));

            var missing = Controls()
                .Select(control => DynamicResourceKey.Match((string)control.Attribute(NameProperty) ?? string.Empty))
                .Where(match => match.Success && !defined.Contains(match.Groups[1].Value))
                .Select(match => match.Groups[1].Value)
                .ToList();

            Assert.True(missing.Count == 0, "Automation names use undefined strings: " + string.Join(", ", missing));
        }

        private static IEnumerable<XElement> Controls() {
            return Load("AgentPanel.View.xaml").Descendants().Where(element => ActionableControls.Contains(element.Name.LocalName));
        }

        private static XDocument Load(string fileName) {
            return XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Sources", fileName), LoadOptions.SetLineInfo);
        }

        private static bool ShowsItsName(XElement control) {
            var name = Normalize((string)control.Attribute(NameProperty));
            return name.Length > 0
                && control.Descendants()
                    .Where(element => element.Name.LocalName == "TextBlock")
                    .Any(text => Normalize((string)text.Attribute("Text")) == name);
        }

        private static string Normalize(string markup) {
            return markup == null ? string.Empty : Regex.Replace(markup.Trim(), @"\s+", " ");
        }

        private static bool IsBlank(XAttribute attribute) {
            return attribute == null || string.IsNullOrWhiteSpace(attribute.Value);
        }

        private static string Describe(XElement control) {
            return control.Name.LocalName + " at line " + ((IXmlLineInfo)control).LineNumber;
        }
    }
}
