using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Xml.Linq;

using pyRevitLabs.Json.Linq;

using static PyRevitLabs.PyRevit.Runtime.Agent.Tests.AgentPanelRendering;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    /// <summary>
    /// Renders the shipped agent panel at the size Revit docks it and checks that no text is cut
    /// off sideways (pyrevitlabs/pyRevit#4432).
    /// </summary>
    /// <remarks>
    /// The view and the en_us strings are the files that ship; the panel's own view model drives
    /// them through a backend stand-in, with document titles, reasons and log entries longer than
    /// the pane is wide. The pane is short enough for the vertical scroll bar to take its width,
    /// as it does in Revit. Text counts as cut off when the layout clip of the text block or of
    /// any element above it hides part of its width; vertical clipping is the scroll viewer's job
    /// and is not checked.
    /// Invariant: at <see cref="DockedWidth"/>, no visible text block is cut off sideways in the
    /// states <see cref="NoTextIsCutOffAtTheDockedWidth"/> renders.
    /// </remarks>
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    [Trait("Purpose", "Regression")]
    public sealed class AgentPanelLayoutTests {
        /// <summary>The width, in device-independent pixels, Revit 2026 gave the docked pane.</summary>
        private const double DockedWidth = 196;

        /// <summary>Short enough that the vertical scroll bar takes its width, as in a real pane.</summary>
        private const double DockedHeight = 300;

        private const double Slack = 0.5;

        private const string LongTitle = "Snowdon Towers Sample Architectural.rvt";
        private const string OtherTitle = "Snowdon Towers Sample Structural Coordination.rvt";
        private static readonly DateTime Started = new DateTime(2026, 10, 5, 14, 2, 0, DateTimeKind.Utc);

        /// <summary>
        /// In each panel state, the docked panel wraps its text instead of cutting it off: no
        /// layout clip hides part of a visible text block's width. Vertical clipping is the scroll
        /// viewer's and is not checked. The document checkbox and the Start and Accept labels were
        /// cut off before #4432 was fixed.
        /// </summary>
        [Theory]
        [InlineData("host off")]
        [InlineData("no session, with a session and a recording request")]
        [InlineData("active, with documents to add and activity")]
        [InlineData("active, with every kind of log row")]
        [InlineData("paused by pyRevit")]
        [InlineData("recording")]
        [InlineData("changes tab")]
        public void NoTextIsCutOffAtTheDockedWidth(string state) {
            RenderState(state, view => {
                var cut = Descendants(view)
                    .OfType<TextBlock>()
                    .Where(text => !string.IsNullOrEmpty(Content(text)) && IsShown(text, view))
                    .Select(text => (Text: Content(text), Hidden: HiddenWidth(text, view)))
                    .Where(text => text.Hidden > Slack)
                    .Select(text => $"'{text.Text}' loses {text.Hidden:0} px")
                    .ToList();

                Assert.True(cut.Count == 0, $"Text cut off at {DockedWidth} px ({state}):\n" + string.Join("\n", cut));
            });
        }

        /// <summary>
        /// Each state shows the controls whose text <see cref="NoTextIsCutOffAtTheDockedWidth"/>
        /// checks, each with a label beside its icon, so a control or a label that stops rendering
        /// can't pass that test by being absent.
        /// </summary>
        [Theory]
        [InlineData("host off")]
        [InlineData("no session, with a session and a recording request")]
        [InlineData("active, with documents to add and activity")]
        [InlineData("active, with every kind of log row")]
        [InlineData("paused by pyRevit")]
        [InlineData("recording")]
        [InlineData("changes tab")]
        public void EachStateShowsTheControlsItChecks(string state) {
            RenderState(state, view => {
                var shown = Descendants(view)
                    .OfType<ButtonBase>()
                    .Where(control => IsShown(control, view) && HasShownLabel(control))
                    .Select(control => AutomationProperties.GetAutomationId(control) ?? string.Empty)
                    .ToList();
                var missing = ControlsShown[state]
                    .Where(id => !shown.Any(shownId => Matches(shownId, id)))
                    .ToList();

                Assert.True(missing.Count == 0, $"Not shown with a label ({state}): {string.Join(", ", missing)}\nShown: {string.Join(", ", shown)}");
            });
        }

        /// <summary>
        /// Every button and checkbox of the panel has to be listed for a state, so a new one is
        /// checked too.
        /// </summary>
        [Fact]
        public void EveryControlOfThePanelIsCheckedInSomeState() {
            var view = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Sources", "AgentPanel.View.xaml"));
            var listed = ControlsShown.Values.SelectMany(ids => ids).ToList();
            var notListed = view.Descendants()
                .Where(element => element.Name.LocalName == "Button" || element.Name.LocalName == "CheckBox")
                .Select(AutomationIdOf)
                .Where(id => !listed.Any(listedId => listedId.StartsWith(id, StringComparison.Ordinal) && (id.EndsWith(".", StringComparison.Ordinal) || listedId == id)))
                .ToList();

            Assert.True(notListed.Count == 0, "Add to ControlsShown: " + string.Join(", ", notListed));
        }

        /// <summary>The automation id of a control in the view's XAML, up to where a binding fills it in.</summary>
        private static string AutomationIdOf(XElement control) {
            var id = control.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "AutomationProperties.AutomationId")?.Value
                ?? control.Elements().FirstOrDefault(element => element.Name.LocalName == "AutomationProperties.AutomationId")?.ToString()
                ?? string.Empty;
            var name = Regex.Match(id, @"AgentPanel(\.[A-Za-z]+)+\.?");
            Assert.True(name.Success, "A control has no automation id: " + control);
            return name.Value;
        }

        /// <summary>
        /// A label is a text that is part of the control's accessible name. An icon isn't, and neither
        /// are the summary and flags of a log entry, so they don't stand in for a missing title.
        /// </summary>
        private static bool HasShownLabel(DependencyObject control) {
            var name = AutomationProperties.GetName(control) ?? string.Empty;
            return Descendants(control)
                .OfType<TextBlock>()
                .Any(text => !string.IsNullOrWhiteSpace(Content(text))
                    && name.Contains(Content(text).Trim())
                    && IsShown(text, control));
        }

        /// <summary>
        /// The automation ids each state has to show. One that ends in a dot stands for the id of
        /// any repeated item with that stem.
        /// </summary>
        private static readonly Dictionary<string, string[]> ControlsShown = new Dictionary<string, string[]> {
            ["host off"] = new[] {
                "AgentPanel.Log.ShowLookups",
            },
            ["no session, with a session and a recording request"] = new[] {
                "AgentPanel.Documents.Choose.doc-main",
                "AgentPanel.Session.Start",
                "AgentPanel.Request.Accept",
                "AgentPanel.Request.Decline",
                "AgentPanel.RecordingRequest.Record",
                "AgentPanel.RecordingRequest.Decline",
            },
            ["active, with documents to add and activity"] = new[] {
                "AgentPanel.Documents.Remove.doc-main",
                "AgentPanel.Documents.Close.doc-agent",
                "AgentPanel.Documents.Add.doc-other",
                "AgentPanel.Session.Pause",
                "AgentPanel.Session.End",
                "AgentPanel.Recording.Record",
                "AgentPanel.Log.Entry.",
                "AgentPanel.Log.Element.",
            },
            ["active, with every kind of log row"] = new[] {
                "AgentPanel.Log.ShowLookups",
                "AgentPanel.Log.Entry.",
                "AgentPanel.Log.Element.",
                "AgentPanel.Log.Capture.",
            },
            ["paused by pyRevit"] = new[] {
                "AgentPanel.Session.Resume",
                "AgentPanel.Session.End",
            },
            ["recording"] = new[] {
                "AgentPanel.Recording.Stop",
            },
            ["changes tab"] = new[] {
                "AgentPanel.Changes.Group.",
                "AgentPanel.Changes.Element.",
            },
        };

        private static bool Matches(string shownId, string expectedId) {
            return expectedId.EndsWith(".", StringComparison.Ordinal)
                ? shownId.StartsWith(expectedId, StringComparison.Ordinal)
                : shownId == expectedId;
        }

        private static void RenderState(string state, Action<FrameworkElement> check) {
            RunOnStaThread(() => {
                var strings = (ResourceDictionary)LoadXaml("AgentPanel.Strings_en_us.xaml");
                var panel = new AgentPanelViewModel(Backend(state), key => strings[key] as string);
                panel.Log.ShowLookups = true;
                foreach (var entry in panel.Log.Groups.SelectMany(group => group.Entries))
                    entry.IsExpanded = true;
                panel.IsChangesShown = state == "changes tab";

                check(Render(strings, panel, new Size(DockedWidth, DockedHeight)));
            });
        }

        private static StateBackend Backend(string state) {
            var backend = new StateBackend();
            switch (state) {
                case "host off":
                    backend.HostRunning = false;
                    backend.Session = Session("inactive", null);
                    break;
                case "no session, with a session and a recording request":
                    backend.Session = Session("inactive", new JObject {
                        ["reason"] = "Check the wall types on the second floor before the coordination meeting",
                        ["requested"] = Started.ToString("o"),
                    });
                    backend.Recording = new JObject {
                        ["recording"] = false,
                        ["start"] = "user",
                        ["pending_request"] = new JObject {
                            ["reason"] = "Reproduce the crash when placing doors in a curtain wall",
                            ["requested"] = Started.ToString("o"),
                            ["options"] = new JObject { ["screenshots"] = true, ["max_duration_s"] = 1800 },
                        },
                    };
                    break;
                case "active, with documents to add and activity":
                    backend.Documents.Add(new AgentPanelOpenDocument("doc-other", OtherTitle, false, false));
                    backend.Session = Session("active", null);
                    LogAChange(backend.Activity);
                    break;
                case "active, with every kind of log row":
                    backend.Session = Session("active", null);
                    LogAChange(backend.Activity);
                    LogAFailedQuery(backend.Activity);
                    LogACapture(backend.Activity);
                    LogAWaitingRun(backend.Activity);
                    break;
                case "paused by pyRevit":
                    backend.Session = Session("paused", null);
                    backend.Session["paused_reason"] = "a modal dialog is open in Revit";
                    break;
                case "recording":
                    backend.Session = Session("active", null);
                    backend.Recording = new JObject {
                        ["recording"] = true,
                        ["start"] = "user",
                        ["started"] = Started.ToString("o"),
                        ["options"] = new JObject { ["screenshots"] = true, ["max_duration_s"] = 1800 },
                    };
                    break;
                case "changes tab":
                    backend.Session = Session("active", null);
                    ListAChange(backend.Changes);
                    break;
                default:
                    throw new ArgumentException($"Unknown panel state '{state}'.", nameof(state));
            }
            return backend;
        }

        private static JObject Session(string state, JObject request) {
            var open = state != "inactive";
            return new JObject {
                ["start"] = "user",
                ["state"] = state,
                ["automatic"] = false,
                ["documents"] = open
                    ? new JArray(
                        new JObject { ["key"] = "doc-main", ["title"] = LongTitle, ["opened_by_agent"] = false },
                        new JObject { ["key"] = "doc-agent", ["title"] = "Snowdon Towers Sample MEP Linked Model.rvt", ["opened_by_agent"] = true })
                    : null,
                ["started"] = open ? Started.ToString("o") : null,
                ["pending_request"] = request,
            };
        }

        private static void ListAChange(IList<AgentDocumentChanges> changes) {
            changes.Add(new AgentDocumentChanges("doc-main", LongTitle, AgentBaselineCause.Joined, Started, new[] {
                new AgentChangedElement(
                    1234567, AgentChangeStatus.Modified, AgentChangeSource.Agent | AgentChangeSource.User, false,
                    new AgentElementInfo(AgentElementKind.Element, "Structural Framing Systems and Assemblies", "UB-Universal Beams 305x165x40 cambered")),
            }));
        }

        private static void LogAChange(AgentActivity activity) {
            var record = activity.Arrive("modify", "Renumber every door on the second floor by room and swing", "Doors on level 2 were numbered by hand", ("s1", LongTitle), Started);
            activity.Start(record, Started);
            activity.Finish(record, "committed", Started.AddSeconds(2), new JObject {
                ["document"] = LongTitle,
                ["modified"] = 48,
                ["elements"] = new JArray(
                    new JObject { ["id"] = 1234567, ["category"] = "Structural Framing" },
                    new JObject { ["id"] = 7654321, ["category"] = "Specialty Equipment" }),
            });
        }

        private static void LogAFailedQuery(AgentActivity activity) {
            var record = activity.Arrive("query", "Count the doors on every level of the tower", null, ("s1", LongTitle), Started);
            activity.Start(record, Started);
            activity.Finish(record, "error", Started.AddSeconds(1), new JObject {
                ["document"] = LongTitle,
                ["mode"] = "query",
                ["engine"] = "IronPython 2.7.12",
                ["run_dir"] = @"C:\Users\someone\AppData\Roaming\pyRevit\agent\runs\2026-10-05T14-02-00Z-count-doors",
                ["script"] = "doors = FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Doors).WhereElementIsNotElementType().ToElements()",
                ["output"] = "Counting doors on Level 1, Level 2, Level 3, Level 4, Level 5 and the roof",
                ["exports"] = new JArray(@"C:\Users\someone\AppData\Roaming\pyRevit\agent\runs\2026-10-05T14-02-00Z-count-doors\doors-by-level.csv"),
                ["warnings"] = new JArray("The script read 2 documents that are not in the session"),
                ["other_documents"] = 2,
                ["error"] = new JObject {
                    ["type"] = "InvalidOperationException",
                    ["message"] = "The document is currently modifiable, so the collector can not be iterated",
                    ["traceback"] = "Traceback (most recent call last):\n  File \"<agent-script>\", line 1, in <module>",
                },
            });
        }

        private static void LogACapture(AgentActivity activity) {
            var record = activity.Arrive("capture", "Capture the level 2 floor plan after renumbering", null, ("s1", LongTitle), Started);
            activity.Start(record, Started);
            activity.Finish(record, "ok", Started.AddSeconds(1), new JObject {
                ["document"] = LongTitle,
                ["image"] = @"C:\captures\level-2.png",
                ["view"] = "Level 2 - Floor Plan - Doors and Hardware",
                ["width"] = 1280,
                ["height"] = 960,
            });
        }

        private static void LogAWaitingRun(AgentActivity activity) {
            var record = activity.Arrive("modify", "Move every door tag onto the door it labels", null, ("s1", LongTitle), Started);
            activity.Start(record, Started);
        }

        private static string Content(TextBlock text) {
            return text.Inlines.Count == 0
                ? text.Text
                : string.Concat(text.Inlines.OfType<Run>().Select(run => run.Text));
        }

        /// <summary>
        /// How much of <paramref name="text"/>'s width the layout clips of it and of its ancestors
        /// up to and including <paramref name="view"/> hide.
        /// </summary>
        private static double HiddenWidth(TextBlock text, FrameworkElement view) {
            var bounds = text.TransformToAncestor(view).TransformBounds(new Rect(text.RenderSize));
            var left = bounds.Left;
            var right = bounds.Right;
            for (var element = (UIElement)text; element != null; element = element == view ? null : System.Windows.Media.VisualTreeHelper.GetParent(element) as UIElement) {
                var clip = LayoutInformation.GetLayoutClip(element as FrameworkElement);
                if (clip == null)
                    continue;
                var visible = element == view ? clip.Bounds : element.TransformToAncestor(view).TransformBounds(clip.Bounds);
                left = Math.Max(left, visible.Left);
                right = Math.Min(right, visible.Right);
            }
            return bounds.Width - Math.Max(0, right - left);
        }

        private static bool IsShown(DependencyObject element, DependencyObject root) {
            for (var current = element; current != null; current = current == root ? null : System.Windows.Media.VisualTreeHelper.GetParent(current))
                if (current is UIElement shown && shown.Visibility != Visibility.Visible)
                    return false;
            return true;
        }

        private sealed class StateBackend : IAgentPanelBackend {
            public bool HostRunning { get; set; } = true;
            public string Policy => "ask";
            public List<AgentPanelOpenDocument> Documents { get; } = new List<AgentPanelOpenDocument> {
                new AgentPanelOpenDocument("doc-main", LongTitle, true, false),
            };
            public IList<AgentPanelOpenDocument> OpenDocuments => Documents;
            public JObject Session { get; set; }
            public AgentActivity Activity { get; } = new AgentActivity();
            public JObject Recording { get; set; } = new JObject { ["recording"] = false, ["start"] = "user" };

            public IList<string> OpenDialogs() {
                return new List<string>();
            }

            public void Start(IList<string> keys, Action<string> onError) {
            }

            public void Add(string key, Action<string> onError) {
            }

            public void Remove(string key) {
            }

            public void Close(string key, Action<string> onError) {
            }

            public void ShowElements(IList<long> ids, string document, string documentPath, Action<string> onError) {
            }

            public object LoadThumbnail(string path) {
                return null;
            }

            public void OpenImage(string path, Action<string> onError) {
            }

            public void Pause() {
            }

            public void Resume() {
            }

            public void End(Action<string> onError) {
            }

            public void Decline() {
            }

            public void StartRecording(Action<string> onError) {
            }

            public void StopRecording(Action<string> onError) {
            }

            public void DeclineRecording() {
            }

            public IList<AgentDocumentChanges> Changes { get; } = new List<AgentDocumentChanges>();

            public void OpenChangedElement(string documentKey, long id, Action<string> onError) {
            }
        }
    }
}
