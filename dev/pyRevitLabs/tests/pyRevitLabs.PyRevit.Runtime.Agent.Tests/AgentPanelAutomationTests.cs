using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml;
using System.Xml.Linq;
using pyRevitLabs.Json.Linq;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    /// <summary>
    /// Regression for pyrevitlabs/pyRevit#4433: pins the UI Automation names and ids of the agent
    /// panel's controls, so screen readers can announce them and UI Automation tests can find them.
    /// </summary>
    /// <remarks>
    /// The panel's XAML is loaded with <c>XamlReader</c> at runtime, so a control without a name or
    /// a name that points at a missing string only shows up in Revit. These tests read the file
    /// that ships.
    /// Invariant: a control repeated by an item template takes its id from its item. Revit 2021 to
    /// 2024 run WPF in legacy accessibility mode, where an <c>ItemsControl</c> adds no element per
    /// item, so the repeated controls are siblings and a fixed id would not tell them apart.
    /// </remarks>
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    [Trait("Purpose", "Regression")]
    public sealed class AgentPanelAutomationTests {
        private const string NameProperty = "AutomationProperties.Name";
        private const string IdProperty = "AutomationProperties.AutomationId";

        private static readonly HashSet<string> ActionableControls = new HashSet<string> {
            "Button", "CheckBox", "ToggleButton", "RadioButton", "ComboBox",
        };

        private static readonly Dictionary<string, string> NamesOtherThanTheVisibleText = new Dictionary<string, string> {
            ["AgentPanel.Documents.Choose"] = "joins the document title and note, which the checkbox shows as two runs of one TextBlock",
            ["AgentPanel.Log.Entry"] = "adds the row's expanded or collapsed state to its title",
            ["AgentPanel.Changes.Group"] = "adds the group's expanded or collapsed state to its header",
        };

        private static readonly Regex MarkupName = new Regex(@"^\{(DynamicResource|Binding)\s+[^\s{}]+\s*\}$");
        private static readonly Regex DynamicResourceKey = new Regex(@"^\{DynamicResource\s+([^\s}]+)\s*\}$");
        private static readonly Regex IdStemPattern = new Regex(@"AgentPanel(\.[A-Za-z]+)+");

        [Fact]
        public void EveryActionableControlHasAnAutomationNameAndId() {
            var unnamed = Controls()
                .Where(control => IsBlank(control.Attribute(NameProperty)) || IdMarkup(control).Length == 0)
                .Select(Describe)
                .ToList();

            Assert.True(unnamed.Count == 0, "Controls without an automation name or id: " + string.Join(", ", unnamed));
        }

        [Fact]
        public void AutomationIdsAreUnique() {
            var repeated = Controls()
                .Select(IdStem)
                .Where(stem => stem.Length > 0)
                .GroupBy(stem => stem)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .ToList();

            Assert.True(repeated.Count == 0, "Repeated automation ids: " + string.Join(", ", repeated));
        }

        [Fact]
        public void RepeatedControlsTakeTheirIdFromTheirItem() {
            var wrong = Controls()
                .Where(control => IsRepeated(control) ? !IsBound(control) : IdMarkup(control) != IdStem(control))
                .Select(Describe)
                .ToList();

            Assert.True(wrong.Count == 0, "Ids that are bound outside an item template, or fixed inside one: " + string.Join(", ", wrong));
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
                .Where(control => !NamesOtherThanTheVisibleText.ContainsKey(IdStem(control)))
                .Where(control => !ShowsItsName(control))
                .Select(Describe)
                .ToList();

            Assert.True(mismatched.Count == 0, "Automation names that differ from the control's visible text: " + string.Join(", ", mismatched));
        }

        [Fact]
        public void NamesOtherThanTheVisibleTextBelongToControlsThatStillExist() {
            var stems = new HashSet<string>(Controls().Select(IdStem));

            Assert.Empty(NamesOtherThanTheVisibleText.Keys.Where(stem => !stems.Contains(stem)));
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

        [Fact]
        public void RenderedRowsResolveTheirNamesAndIdsFromTheirOwnItem() {
            RunOnStaThread(() => {
                var strings = (ResourceDictionary)LoadXaml("AgentPanel.Strings_en_us.xaml");
                var log = RenderedLog(strings, out var first, out var second);
                var data = new RenderedPanelData {
                    ChoiceDocuments = { new AgentPanelDocumentRow("doc-a", "Tower.rvt", "(active)"), new AgentPanelDocumentRow("doc-b", "Annex.rvt", null) },
                    SessionDocuments = { new AgentPanelDocumentRow("doc-a", "Tower.rvt", null), new AgentPanelDocumentRow("doc-b", "Annex.rvt", null) },
                    Log = log,
                    Changes = RenderedChanges(strings),
                };

                var controls = Render(strings, data);

                Assert.Equal(
                    new[] { ("AgentPanel.Documents.Choose.doc-a", "Tower.rvt (active)"), ("AgentPanel.Documents.Choose.doc-b", "Annex.rvt") },
                    controls.Where(control => control.Id.StartsWith("AgentPanel.Documents.Choose.", StringComparison.Ordinal)));
                Assert.Equal(
                    new[] { ("AgentPanel.Documents.Remove.doc-a", "Remove"), ("AgentPanel.Documents.Remove.doc-b", "Remove") },
                    controls.Where(control => control.Id.StartsWith("AgentPanel.Documents.Remove.", StringComparison.Ordinal)));
                Assert.Equal(
                    new[] { ("AgentPanel.Log.Entry." + second.Id, second.Title + " (expanded)"), ("AgentPanel.Log.Entry." + first.Id, first.Title + " (expanded)") },
                    controls.Where(control => control.Id.StartsWith("AgentPanel.Log.Entry.", StringComparison.Ordinal)));
                Assert.Equal(
                    new[] { ("AgentPanel.Log.Element." + second.Id + ".101", "Walls 101"), ("AgentPanel.Log.Element." + first.Id + ".101", "Walls 101") },
                    controls.Where(control => control.Id.StartsWith("AgentPanel.Log.Element.", StringComparison.Ordinal)));
                Assert.Equal(
                    new[] { ("AgentPanel.Changes.Group.doc-a.Walls", "Walls (1) (expanded)"), ("AgentPanel.Changes.Group.doc-b.Walls", "Walls (1) (expanded)") },
                    controls.Where(control => control.Id.StartsWith("AgentPanel.Changes.Group.", StringComparison.Ordinal)));
                Assert.Equal(
                    new[] { ("AgentPanel.Changes.Element.doc-a.101", "Basic Wall"), ("AgentPanel.Changes.Element.doc-b.101", "Basic Wall") },
                    controls.Where(control => control.Id.StartsWith("AgentPanel.Changes.Element.", StringComparison.Ordinal)));
                Assert.Empty(controls.Where(control => control.Id.Length > 0).GroupBy(control => control.Id).Where(group => group.Count() > 1));
            });
        }

        private static AgentChangesViewModel RenderedChanges(ResourceDictionary strings) {
            var changes = new AgentChangesViewModel(key => strings[key] as string, (_, _) => { });
            changes.Update(new[] { "doc-a", "doc-b" }.Select(key => new AgentDocumentChanges(
                key, key + ".rvt", AgentBaselineCause.Joined, new DateTime(2026, 10, 5, 14, 5, 30, DateTimeKind.Utc),
                new[] {
                    new AgentChangedElement(
                        101, AgentChangeStatus.Added, AgentChangeSource.Agent, false,
                        new AgentElementInfo(AgentElementKind.Element, "Walls", "Basic Wall")),
                })).ToList());
            return changes;
        }

        private static AgentLogViewModel RenderedLog(ResourceDictionary strings, out AgentLogEntryViewModel first, out AgentLogEntryViewModel second) {
            var activity = new AgentActivity();
            var now = new DateTime(2026, 10, 5, 14, 5, 30, DateTimeKind.Utc);
            foreach (var title in new[] { "Add walls", "Move walls" }) {
                var record = activity.Arrive("modify", title, null, ("s1", "Tower.rvt"), now);
                activity.Start(record, now);
                activity.Finish(record, "committed", now.AddSeconds(1), new JObject {
                    ["document"] = "Tower.rvt",
                    ["elements"] = new JArray(new JObject { ["id"] = 101, ["category"] = "Walls" }),
                });
            }
            var log = new AgentLogViewModel(key => strings[key] as string, _ => { }, new AgentLogImages(_ => null, _ => { }));
            log.Update(activity.History);
            var entries = log.Groups.Single().Entries;
            foreach (var entry in entries)
                entry.IsExpanded = true;
            second = entries[0];
            first = entries[1];
            return log;
        }

        private static List<(string Id, string Name)> Render(ResourceDictionary strings, RenderedPanelData data) {
            var view = (FrameworkElement)LoadXaml("AgentPanel.View.xaml");
            view.Resources.MergedDictionaries.Add(strings);
            view.DataContext = data;
            view.Measure(new Size(480, 4000));
            view.Arrange(new Rect(0, 0, 480, 4000));
            view.UpdateLayout();
            var idle = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => idle.Continue = false));
            Dispatcher.PushFrame(idle);
            return Descendants(view)
                .Where(element => element is ButtonBase)
                .Select(element => (AutomationProperties.GetAutomationId(element) ?? string.Empty, AutomationProperties.GetName(element) ?? string.Empty))
                .ToList();
        }

        private static IEnumerable<DependencyObject> Descendants(DependencyObject parent) {
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++) {
                var child = VisualTreeHelper.GetChild(parent, index);
                yield return child;
                foreach (var descendant in Descendants(child))
                    yield return descendant;
            }
        }

        private static void RunOnStaThread(Action test) {
            Exception failure = null;
            var thread = new Thread(() => {
                try {
                    test();
                }
                catch (Exception exception) {
                    failure = exception;
                }
                finally {
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null)
                ExceptionDispatchInfo.Capture(failure).Throw();
        }

        /// <summary>The parts of the panel's view model that its repeated rows bind to.</summary>
        internal sealed class RenderedPanelData {
            public List<AgentPanelDocumentRow> ChoiceDocuments { get; } = new List<AgentPanelDocumentRow>();
            public List<AgentPanelDocumentRow> SessionDocuments { get; } = new List<AgentPanelDocumentRow>();
            public AgentLogViewModel Log { get; set; }
            public AgentChangesViewModel Changes { get; set; }
        }

        private static IEnumerable<XElement> Controls() {
            return Load("AgentPanel.View.xaml").Descendants().Where(element => ActionableControls.Contains(element.Name.LocalName));
        }

        private static XDocument Load(string fileName) {
            return XDocument.Load(SourcePath(fileName), LoadOptions.SetLineInfo);
        }

        private static object LoadXaml(string fileName) {
            using (var stream = File.OpenRead(SourcePath(fileName)))
                return XamlReader.Load(stream);
        }

        private static string SourcePath(string fileName) {
            return Path.Combine(AppContext.BaseDirectory, "Sources", fileName);
        }

        private static string IdMarkup(XElement control) {
            var attribute = control.Attribute(IdProperty);
            if (!IsBlank(attribute))
                return attribute.Value.Trim();
            var element = control.Elements().FirstOrDefault(child => child.Name.LocalName == IdProperty);
            return element == null ? string.Empty : string.Concat(element.Nodes()).Trim();
        }

        private static string IdStem(XElement control) {
            var match = IdStemPattern.Match(IdMarkup(control));
            return match.Success ? match.Value : string.Empty;
        }

        private static bool IsBound(XElement control) {
            var markup = IdMarkup(control);
            return markup.StartsWith("{Binding", StringComparison.Ordinal)
                || markup.Contains("MultiBinding");
        }

        private static bool IsRepeated(XElement control) {
            return control.Ancestors().Any(ancestor => ancestor.Name.LocalName == "DataTemplate");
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
