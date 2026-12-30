using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PyRevitLabs.PyRevit.Runtime.Agent;
using pyRevitLabs.Json.Linq;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    public sealed class AgentLogViewModelTests {
        private static readonly DateTime Now = new DateTime(2026, 10, 5, 14, 5, 30, DateTimeKind.Utc);

        private static readonly Dictionary<string, string> Strings = new Dictionary<string, string> {
            ["AgentPanel.Kind.query"] = "Query",
            ["AgentPanel.Kind.modify"] = "Change",
            ["AgentPanel.Kind.context"] = "Read context",
            ["AgentPanel.Log.NoSession"] = "Without a session",
            ["AgentPanel.Log.Session"] = "{0} from {1}",
            ["AgentPanel.Log.Summary"] = "{0} | {1} | {2} | {3}",
            ["AgentPanel.Log.Duration"] = "{0:0.0}s",
            ["AgentPanel.Log.WithApproval"] = "{0} | {1}",
            ["AgentPanel.Log.Approval.user"] = "you decided",
            ["AgentPanel.Log.Reason"] = "Why: {0}",
            ["AgentPanel.Log.Entry.Expanded"] = "{0} (expanded)",
            ["AgentPanel.Log.Entry.Collapsed"] = "{0} (collapsed)",
            ["AgentPanel.Log.Added"] = "added {0}",
            ["AgentPanel.Log.Removed"] = "removed {0}",
            ["AgentPanel.Log.LeftOpen"] = "left open {0}",
            ["AgentPanel.Log.Resumed"] = "resumed",
            ["AgentPanel.Log.Refused.resume"] = "refused a resume",
            ["AgentPanel.Log.Changes"] = "+{0} ~{1} -{2}",
            ["AgentPanel.Log.AlsoChanged"] = "also {0}",
            ["AgentPanel.Log.Flag.OtherDocument"] = "other document",
            ["AgentPanel.Log.Flag.CloseWithoutSaving"] = "close {0} unsaved",
            ["AgentPanel.Log.Flag.RollbackFailed"] = "not undone in {0}: {1}",
            ["AgentPanel.Log.Flag.CallerGone"] = "caller gone",
            ["AgentPanel.Log.Flag.NoChanges"] = "no changes",
            ["AgentPanel.Log.Flag.Warning"] = "warned: {0}",
            ["AgentPanel.Log.Engine"] = "engine {0}",
            ["AgentPanel.Log.RunFolder"] = "folder {0}",
            ["AgentPanel.Log.File"] = "file {0}",
            ["AgentPanel.Log.Capture"] = "{0} at {1}x{2}",
        };

        private readonly AgentActivity activity = new AgentActivity();
        private readonly List<AgentLogElement> selected = new List<AgentLogElement>();
        private readonly List<string> thumbnailsLoaded = new List<string>();
        private readonly List<string> opened = new List<string>();
        private readonly AgentLogViewModel log;

        public AgentLogViewModelTests() {
            var images = new AgentLogImages(
                path => {
                    thumbnailsLoaded.Add(path);
                    return "thumbnail of " + path;
                },
                opened.Add);
            log = new AgentLogViewModel(key => Strings.TryGetValue(key, out var value) ? value : null, selected.Add, images);
        }

        private static string Local(DateTime utc, string format) {
            return utc.ToLocalTime().ToString(format, CultureInfo.CurrentCulture);
        }

        private AgentRequestRecord Finish(string kind, string title, string session, string outcome = "ok", JObject details = null, string reason = null) {
            var record = activity.Arrive(kind, title, reason, (session, session == null ? null : "Tower.rvt"), Now);
            activity.Start(record, Now);
            activity.Finish(record, outcome, Now.AddSeconds(2), details);
            return activity.Last;
        }

        private static JObject Run(JObject extra = null) {
            var details = new JObject {
                ["mode"] = "modify",
                ["decision"] = "committed",
                ["approval"] = "user",
                ["elapsed_ms"] = 1500,
                ["document"] = "Tower.rvt",
                ["document_path"] = "C:\\models\\Tower.rvt",
                ["run_dir"] = "C:\\runs\\abc",
                ["added"] = 1,
                ["modified"] = 2,
                ["deleted"] = 0,
                ["by_category"] = new JObject { ["Walls"] = 2, ["Doors"] = 1 },
                ["elements"] = new JArray(
                    new JObject { ["id"] = 101, ["category"] = "Walls", ["name"] = "Basic Wall" },
                    new JObject { ["id"] = 102, ["category"] = "Doors" }),
                ["other_documents"] = 0,
                ["warnings"] = new JArray(),
                ["output"] = "done",
                ["error"] = null,
                ["engine"] = "ironpython 2.7.12",
                ["script"] = "x = 1",
            };
            if (extra != null)
                details.Merge(extra);
            return details;
        }

        [Fact]
        public void RequestsAreGroupedBySessionWithTheLatestFirst() {
            Finish("query", "Count walls", "s1");
            Finish("query", "Without", null);
            Finish("modify", "Add walls", "s1");

            log.Update(activity.History);

            Assert.Equal(new[] { "s1", "" }, log.Groups.Select(group => group.Key));
            Assert.Equal("Tower.rvt from " + Local(Now, "HH:mm"), log.Groups[0].Header);
            Assert.Equal("Without a session", log.Groups[1].Header);
            Assert.Equal(new[] { "Add walls", "Count walls" }, log.Groups[0].Entries.Select(entry => entry.Title));
            Assert.False(log.IsEmpty);
        }

        [Fact]
        public void AnAddedDocumentShowsAsAMarkerAndTheHeaderNamesTheSessionsDocuments() {
            Finish("query", "Before", "s1");
            log.Update(activity.History);
            var group = Assert.Single(log.Groups);
            Assert.Equal("Tower.rvt from " + Local(Now, "HH:mm"), group.Header);

            activity.RecordAdded("Annex.rvt", ("s1", "Tower.rvt, Annex.rvt"), Now.AddMinutes(5));
            var after = activity.Arrive("query", "After", null, ("s1", "Tower.rvt, Annex.rvt"), Now.AddMinutes(6));
            activity.Finish(after, "ok", Now.AddMinutes(6));
            log.Update(activity.History);

            Assert.Same(group, Assert.Single(log.Groups));
            Assert.Equal("Tower.rvt, Annex.rvt from " + Local(Now, "HH:mm"), group.Header);
            Assert.Equal(new[] { "After", "added Annex.rvt", "Before" }, group.Entries.Select(entry => entry.Title));
            var marker = group.Entries[1];
            Assert.Equal("added", marker.StatusKind);
            Assert.Equal(Local(Now.AddMinutes(5), "HH:mm:ss"), marker.Summary);
            Assert.True(marker.IsVisible);
        }

        [Fact]
        public void ARemovedDocumentShowsAsAMarker() {
            activity.RecordRemoved("Annex.rvt", ("s1", "Tower.rvt"), Now);
            log.Update(activity.History);

            var marker = Assert.Single(Assert.Single(log.Groups).Entries);
            Assert.Equal("removed Annex.rvt", marker.Title);
            Assert.Equal("removed", marker.StatusKind);
        }

        [Fact]
        public void AResumeAndARefusedAttemptShowAsMarkers() {
            activity.RecordResumed(("s1", "Tower.rvt"), Now);
            activity.RecordRefused(AgentGrantActions.Resume, ("s1", "Tower.rvt"), Now.AddSeconds(1));
            log.Update(activity.History);

            var entries = Assert.Single(log.Groups).Entries;
            Assert.Equal(new[] { "refused a resume", "resumed" }, entries.Select(entry => entry.Title));
            Assert.Equal(new[] { "error", "resumed" }, entries.Select(entry => entry.StatusKind));
        }

        [Fact]
        public void ADocumentLeftOpenShowsAsAnErrorMarker() {
            activity.RecordLeftOpen("Door.rfa", ("s1", "Tower.rvt, Door.rfa"), Now);
            log.Update(activity.History);

            var marker = Assert.Single(Assert.Single(log.Groups).Entries);
            Assert.Equal("left open Door.rfa", marker.Title);
            Assert.Equal("error", marker.StatusKind);
            Assert.Equal(Local(Now, "HH:mm:ss"), marker.Summary);
        }

        [Fact]
        public void AnUpdateKeepsExpandedRowsAndAddsNewOnesOnTop() {
            Finish("query", "First", "s1");
            log.Update(activity.History);
            var first = log.Groups[0].Entries[0];
            first.IsExpanded = true;

            Finish("query", "Second", "s1");
            log.Update(activity.History);

            Assert.Same(first, log.Groups[0].Entries[1]);
            Assert.True(first.IsExpanded);
            Assert.Equal("Second", log.Groups[0].Entries[0].Title);
        }

        [Fact]
        public void RequestsTheHistoryDroppedLeaveTheLog() {
            for (var index = 0; index < AgentActivity.MaxHistory; index++)
                Finish("query", "Old " + index, null);
            log.Update(activity.History);

            Finish("query", "New", "s2");
            log.Update(activity.History);

            Assert.Equal(AgentActivity.MaxHistory, log.Groups.Sum(group => group.Entries.Count));
            Assert.DoesNotContain(log.Groups.SelectMany(group => group.Entries), entry => entry.Title == "Old 0");
        }

        [Fact]
        public void LookupsAreHiddenUntilTheUserAsksForThem() {
            Finish("context", null, "s1");
            activity.RecordLookup("lookup", "Wall", ("s1", "Tower.rvt"), "ok", Now);
            log.Update(activity.History);

            Assert.True(log.IsEmpty);
            Assert.False(log.Groups[0].IsVisible);

            log.ShowLookups = true;

            Assert.False(log.IsEmpty);
            Assert.True(log.Groups[0].IsVisible);
            Assert.All(log.Groups[0].Entries, entry => Assert.True(entry.IsVisible));
            Assert.Equal("Read context", log.Groups[0].Entries[1].Title);
        }

        [Fact]
        public void ARunEntrySummarizesWhatHappened() {
            Finish("modify", "Add walls", "s1", "committed", Run(), "The plan needs them");
            log.Update(activity.History);

            var entry = log.Groups[0].Entries[0];

            Assert.Equal("committed", entry.StatusKind);
            Assert.Equal("Change | " + Local(Now.AddSeconds(2), "HH:mm:ss") + " | committed | " + 1.5.ToString("0.0", CultureInfo.CurrentCulture) + "s | you decided", entry.Summary);
            Assert.Equal("Why: The plan needs them", entry.Reason);
            Assert.Equal("+1 ~2 -0", entry.Changes);
            Assert.Equal("Walls: 2\nDoors: 1", entry.Categories);
            Assert.Equal(new[] { "Basic Wall 101", "Doors 102" }, entry.Elements.Select(element => element.Label));
            Assert.Equal("x = 1", entry.Script);
            Assert.Equal("done", entry.Output);
            Assert.Equal("engine ironpython 2.7.12", entry.Engine);
            Assert.Equal("folder C:\\runs\\abc", entry.RunFolder);
            Assert.False(entry.HasFlags || entry.HasError || entry.HasExports);
        }

        [Fact]
        public void ARunDiscardedBecauseItsCallerLeftSaysSo() {
            Finish("modify", "Add walls", "s1", "rejected", Run(new JObject {
                ["decision"] = "discarded_caller_gone",
                ["approval"] = null,
            }));
            log.Update(activity.History);

            var entry = log.Groups[0].Entries[0];
            Assert.Equal("rejected", entry.StatusKind);
            Assert.Equal(new[] { "caller gone" }, entry.Flags);
        }

        [Fact]
        public void ADocumentRequestTheUserDeclinedIsNotAnError() {
            Finish("create_project", "Start the house", "s1", "declined");
            log.Update(activity.History);

            Assert.Equal("rejected", log.Groups[0].Entries[0].StatusKind);
        }

        [Fact]
        public void AFailedRollbackIsFlaggedFirstWithItsDocumentAndReason() {
            Finish("modify", "Add walls", "s1", "ZeroDivisionError", Run(new JObject {
                ["decision"] = "rollback_incomplete",
                ["rollback_failure"] = "Revit returned Error.",
                ["warnings"] = new JArray("Guard cleanup failed"),
            }));
            log.Update(activity.History);

            Assert.Equal(
                new[] { "not undone in Tower.rvt: Revit returned Error.", "warned: Guard cleanup failed" },
                log.Groups[0].Entries[0].Flags);
        }

        [Fact]
        public void TheFilesARunExportedAreListedOnePerLine() {
            Finish("modify", "Export sheets", "s1", "committed", Run(new JObject {
                ["exports"] = new JArray("C:\\runs\\abc\\exports\\A101.pdf", "C:\\runs\\abc\\exports\\A102.pdf"),
            }));
            Finish("modify", "Export more", "s1", "committed", Run(new JObject {
                ["exports"] = new JArray("C:\\runs\\def\\exports\\A201.pdf"),
                ["exports_truncated"] = true,
            }));
            log.Update(activity.History);

            Assert.Equal("C:\\runs\\def\\exports\\A201.pdf\n…", log.Groups[0].Entries[0].Exports);
            Assert.Equal("C:\\runs\\abc\\exports\\A101.pdf\nC:\\runs\\abc\\exports\\A102.pdf", log.Groups[0].Entries[1].Exports);
            Assert.All(log.Groups[0].Entries, entry => Assert.True(entry.HasExports));
        }

        [Fact]
        public void TheSessionDocumentsARunAlsoChangedAreNamedWithItsChanges() {
            Finish("modify", "Add walls", "s1", "committed", Run(new JObject { ["kept_documents"] = new JArray("Annex", "Site") }));
            log.Update(activity.History);

            Assert.Equal("+1 ~2 -0 · also Annex, Site", log.Groups[0].Entries[0].Changes);
        }

        [Fact]
        public void ClickingAnElementAsksToSelectItInItsDocument() {
            Finish("modify", "Add walls", "s1", "committed", Run());
            log.Update(activity.History);

            log.Groups[0].Entries[0].Elements[0].SelectCommand.Execute(null);

            var element = Assert.Single(selected);
            Assert.Equal(101, element.Id);
            Assert.Equal("Tower.rvt", element.Document);
            Assert.Equal("C:\\models\\Tower.rvt", element.DocumentPath);
        }

        [Fact]
        public void FlagsCallOutWhatTheUserShouldKnow() {
            Finish("modify", "Nothing", "s1", "ok", Run(new JObject {
                ["decision"] = "no_changes",
                ["other_documents"] = 1,
                ["warnings"] = new JArray("A commit was lost", "Another"),
            }));
            log.Update(activity.History);

            Assert.Equal(new[] { "other document", "no changes", "warned: A commit was lost" }, log.Groups[0].Entries[0].Flags);
        }

        [Fact]
        public void DocumentsARunLeftChangedAreNamedSoTheUserClosesThemUnsaved() {
            Finish("modify", "Reach across", "s1", "OtherDocumentChanged", Run(new JObject {
                ["other_documents"] = 2,
                ["unreverted_documents"] = new JArray("Annex", "Site"),
            }));
            log.Update(activity.History);

            Assert.Equal(new[] { "close Annex, Site unsaved" }, log.Groups[0].Entries[0].Flags);
        }

        [Fact]
        public void AFailedRunShowsItsErrorAndTraceback() {
            Finish("query", "Read", "s1", "ValueError", Run(new JObject {
                ["error"] = new JObject { ["type"] = "ValueError", ["message"] = "bad", ["traceback"] = "line 3" },
            }));
            log.Update(activity.History);

            var entry = log.Groups[0].Entries[0];
            Assert.Equal("error", entry.StatusKind);
            Assert.Equal("ValueError: bad\n\nline 3", entry.Error);
        }

        [Fact]
        public void ARequestWithoutATitleIsNamedByItsKindAndTimedFromItsStart() {
            Finish("query", null, null, "session_inactive");
            log.Update(activity.History);

            var entry = log.Groups[0].Entries[0];
            Assert.Equal("Query", entry.Title);
            Assert.Equal("error", entry.StatusKind);
            Assert.EndsWith(2.0.ToString("0.0", CultureInfo.CurrentCulture) + "s", entry.Summary);
            Assert.False(entry.HasScript || entry.HasElements || entry.HasRunFolder);
        }

        [Fact]
        public void ACaptureShowsItsImageOnceAndOpensItWhenClicked() {
            Finish("capture", "Check the plan", "s1", details: new JObject {
                ["mode"] = "export",
                ["view"] = "Level 1",
                ["width"] = 1200,
                ["height"] = 800,
                ["image"] = "C:\\captures\\a.png",
            });
            log.Update(activity.History);
            var entry = log.Groups[0].Entries[0];

            Assert.True(entry.HasCapture);
            Assert.Equal("Level 1 at 1200x800", entry.Capture.Caption);
            Assert.Equal("thumbnail of C:\\captures\\a.png", entry.Capture.Thumbnail);
            Assert.Equal("thumbnail of C:\\captures\\a.png", entry.Capture.Thumbnail);
            Assert.Single(thumbnailsLoaded);
            entry.Capture.OpenCommand.Execute(null);
            Assert.Equal(new[] { "C:\\captures\\a.png" }, opened);
        }

        [Fact]
        public void ADocumentRequestShowsItsFileWhenExpanded() {
            Finish("open_document", "Open the house", "s1", details: AgentLogDetails.FromDocument("C:\\models\\house.rvt"));
            log.Update(activity.History);
            var entry = log.Groups[0].Entries[0];

            Assert.Equal("file C:\\models\\house.rvt", entry.File);
            Assert.True(entry.HasFile);
            Assert.True(entry.CanExpand);
        }

        [Fact]
        public void ACaptureWithoutAnImageAndOtherRequestsShowNone() {
            Finish("capture", "Check the plan", "s1", details: new JObject { ["view"] = "Level 1", ["image"] = null });
            Finish("modify", "Add walls", "s1", "committed", Run());
            log.Update(activity.History);

            Assert.All(log.Groups[0].Entries, entry => Assert.False(entry.HasCapture));
            Assert.Empty(thumbnailsLoaded);
        }

        [Fact]
        public void TogglingARowExpandsAndCollapsesIt() {
            Finish("query", "Read", "s1", details: Run());
            log.Update(activity.History);
            var entry = log.Groups[0].Entries[0];

            entry.ToggleCommand.Execute(null);
            Assert.True(entry.IsExpanded);
            entry.ToggleCommand.Execute(null);
            Assert.False(entry.IsExpanded);
        }

        /// <summary>
        /// Regression for pyrevitlabs/pyRevit#4433: the row header's UI Automation name says
        /// whether the row is expanded, and changes when it is toggled.
        /// </summary>
        [Fact]
        [Trait("Purpose", "Regression")]
        public void RowHeaderNameAnnouncesTheTitleAndTheExpandedState() {
            Finish("query", "Read", "s1", details: Run());
            log.Update(activity.History);
            var entry = log.Groups[0].Entries[0];
            var changed = new List<string>();
            entry.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

            Assert.Equal("Read (collapsed)", entry.HeaderName);
            entry.ToggleCommand.Execute(null);
            Assert.Equal("Read (expanded)", entry.HeaderName);
            Assert.Contains(nameof(AgentLogEntryViewModel.HeaderName), changed);
        }

        /// <summary>
        /// Regression for pyrevitlabs/pyRevit#4434: a request with something in its expanded
        /// section can be expanded, even when that is only its reason.
        /// </summary>
        [Fact]
        [Trait("Purpose", "Regression")]
        public void ARowWithDetailsOrAReasonCanBeExpanded() {
            Finish("modify", "Add walls", "s1", "committed", Run());
            Finish("query", "Read", "s1", reason: "To count them");
            log.Update(activity.History);

            var entries = log.Groups[0].Entries;
            Assert.All(entries, entry => Assert.True(entry.CanExpand));
            Assert.Equal(new[] { "Read (collapsed)", "Add walls (collapsed)" }, entries.Select(entry => entry.HeaderName));
        }

        /// <summary>
        /// Regression for pyrevitlabs/pyRevit#4434: a request without details, a marker, and a row
        /// whose flags or capture already show while it is collapsed have nothing to expand, so
        /// toggling them does nothing and their names announce no state.
        /// </summary>
        [Fact]
        [Trait("Purpose", "Regression")]
        public void ARowWithNothingMoreToShowStaysCollapsedAndIsNamedByItsTitle() {
            Finish("query", "Read", "s1");
            activity.RecordAdded("Annex.rvt", ("s1", "Tower.rvt, Annex.rvt"), Now);
            Finish("query", "Flagged", "s1", details: new JObject { ["warnings"] = new JArray("A commit was lost") });
            Finish("capture", "Check the plan", "s1", details: new JObject { ["view"] = "Level 1", ["image"] = "C:\\captures\\a.png" });
            log.Update(activity.History);

            var entries = log.Groups[0].Entries;
            Assert.True(entries[0].HasCapture);
            Assert.True(entries[1].HasFlags);
            foreach (var entry in entries)
                entry.ToggleCommand.Execute(null);

            Assert.All(entries, entry => Assert.False(entry.CanExpand || entry.IsExpanded));
            Assert.Equal(new[] { "Check the plan", "Flagged", "added Annex.rvt", "Read" }, entries.Select(entry => entry.HeaderName));
        }
    }
}
