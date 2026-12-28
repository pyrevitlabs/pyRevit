using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PyRevitLabs.PyRevit.Runtime.Agent;
using pyRevitLabs.Json.Linq;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    public sealed class AgentPanelViewModelTests {
        private static readonly DateTime Started = new DateTime(2026, 10, 5, 14, 2, 0, DateTimeKind.Utc);

        private static readonly Dictionary<string, string> Strings = new Dictionary<string, string> {
            ["AgentPanel.State.Off"] = "AGENT HOST OFF",
            ["AgentPanel.State.Inactive"] = "NO SESSION",
            ["AgentPanel.State.Active"] = "ACTIVE",
            ["AgentPanel.State.Paused"] = "PAUSED",
            ["AgentPanel.Document.HostOff"] = "host off",
            ["AgentPanel.Document.NoDocument"] = "no document",
            ["AgentPanel.Document.Ready"] = "ready",
            ["AgentPanel.Document.Auto"] = "automatic",
            ["AgentPanel.Document.Since"] = "since {0}",
            ["AgentPanel.Documents.Active"] = "(active)",
            ["AgentPanel.Documents.OpenedByAgent"] = "(agent)",
            ["AgentPanel.Start"] = "Start on {0}",
            ["AgentPanel.Start.Many"] = "Start on {0} documents",
            ["AgentPanel.Document.NotInSession"] = "{0} not in session",
            ["AgentPanel.Resume"] = "Resume",
            ["AgentPanel.Paused.ByHost"] = "paused: {0}",
            ["AgentPanel.Paused.PanelHidden"] = "panel hidden",
            ["AgentPanel.Paused.ByAgent"] = "agent paused",
            ["AgentPanel.Request.NoReason"] = "no reason",
            ["AgentPanel.Request.Time"] = "asked {0}",
            ["AgentPanel.Policy.Ask"] = "ask",
            ["AgentPanel.Policy.Readonly"] = "read-only",
            ["AgentPanel.Client.Unknown"] = "unknown client",
            ["AgentPanel.Last"] = "{0} | {1} | {2}",
            ["AgentPanel.Waiting.Approval"] = "{0} approval",
            ["AgentPanel.Waiting.Running"] = "{0} running",
            ["AgentPanel.Waiting.Dialog"] = "{0} blocked by {1}",
            ["AgentPanel.Waiting.Revit"] = "{0} waiting",
            ["AgentPanel.Kind.modify"] = "Change",
            ["AgentPanel.Kind.query"] = "Query",
            ["AgentPanel.Recording.Off"] = "not recording",
            ["AgentPanel.Recording.On"] = "recording since {0} for {1} min",
            ["AgentPanel.RecordingRequest.WithScreenshots"] = "{0} min with screenshots",
            ["AgentPanel.RecordingRequest.WithoutScreenshots"] = "{0} min without screenshots",
            ["AgentPanel.Header.Since"] = "{0}, since {1}",
            ["AgentPanel.Header.Documents"] = "{0} documents",
            ["AgentPanel.Terminal.PowerShell"] = "PowerShell",
            ["AgentPanel.Terminal.Folder.Default"] = "Default",
            ["AgentPanel.Terminal.InFolder"] = "{0} in {1}",
            ["AgentPanel.Drawer.NoRequests"] = "no requests",
            ["AgentPanel.Drawer.Changes"] = "{0} added, {1} modified, {2} deleted",
        };

        private readonly FakeBackend backend = new FakeBackend();

        private AgentPanelViewModel Panel() {
            return new AgentPanelViewModel(backend, key => Strings.TryGetValue(key, out var value) ? value : null);
        }

        private static string Local(DateTime utc) {
            return utc.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture);
        }

        private static string Key(string title) {
            return "doc-" + title;
        }

        private static AgentPanelOpenDocument Open(string title, bool active = false, bool background = false) {
            return new AgentPanelOpenDocument(Key(title), title, active, background);
        }

        private void OpenOnly(params AgentPanelOpenDocument[] documents) {
            backend.Documents.Clear();
            backend.Documents.AddRange(documents);
        }

        private static JObject Session(string state, string start = "user", JObject request = null, params string[] documents) {
            var open = state != "inactive";
            var titles = documents.Length == 0 ? new[] { "Tower.rvt" } : documents;
            return new JObject {
                ["start"] = start,
                ["state"] = state,
                ["automatic"] = open && start == "auto",
                ["documents"] = open
                    ? new JArray(titles.Select(title => new JObject { ["key"] = Key(title), ["title"] = title, ["opened_by_agent"] = false }))
                    : null,
                ["started"] = open ? Started.ToString("o") : null,
                ["pending_request"] = request,
            };
        }

        private static JObject OpenedByAgent(JObject session, string title) {
            foreach (var entry in session["documents"].OfType<JObject>().Where(entry => entry.Value<string>("title") == title))
                entry["opened_by_agent"] = true;
            return session;
        }

        [Fact]
        public void WhileTheHostIsOffNothingCanBeDone() {
            backend.HostRunning = false;
            backend.Session = Session("active", request: new JObject { ["reason"] = "x" });

            var panel = Panel();

            Assert.Equal("off", panel.StateKind);
            Assert.Equal("AGENT HOST OFF", panel.StateLabel);
            Assert.Equal("host off", panel.DocumentLine);
            Assert.False(panel.CanStart || panel.CanPause || panel.CanResume || panel.CanEnd || panel.HasRequest || panel.IsChoosing);
        }

        [Fact]
        public void WithoutASessionTheActiveDocumentIsTickedToStartOn() {
            var panel = Panel();

            Assert.Equal("NO SESSION", panel.StateLabel);
            Assert.True(panel.IsChoosing);
            var row = Assert.Single(panel.ChoiceDocuments);
            Assert.True(row.IsChosen);
            Assert.Equal("(active)", row.Note);
            Assert.True(panel.CanStart);
            Assert.Equal("Start on Tower.rvt", panel.StartLabel);
            Assert.Equal("ready", panel.DocumentLine);
            Assert.True(panel.ShowsDocumentLine);
            Assert.False(panel.CanPause || panel.CanResume || panel.CanEnd || panel.HasChooseHint);
        }

        /// <summary>
        /// Regression for pyrevitlabs/pyRevit#4433: the document checkbox's UI Automation name
        /// keeps the note it shows, such as which document is the active one.
        /// </summary>
        [Fact]
        [Trait("Purpose", "Regression")]
        public void TheChoiceCheckboxIsNamedWithTheTitleAndTheNoteItShows() {
            var panel = Panel();

            Assert.Equal("Tower.rvt (active)", Assert.Single(panel.ChoiceDocuments).AutomationName);
            Assert.Equal("Annex.rvt", new AgentPanelDocumentRow("annex", "Annex.rvt", null).AutomationName);
        }

        [Fact]
        public void WithoutADocumentNothingCanBeStarted() {
            OpenOnly();

            var panel = Panel();

            Assert.False(panel.CanStart || panel.IsChoosing);
            Assert.Equal("no document", panel.DocumentLine);
        }

        [Fact]
        public void TickingMoreDocumentsStartsOnAllOfThem() {
            OpenOnly(Open("Tower.rvt", active: true), Open("Annex.rvt"));
            var panel = Panel();

            panel.ChoiceDocuments[1].IsChosen = true;
            panel.StartCommand.Execute(null);

            Assert.Equal("Start on 2 documents", panel.StartLabel);
            Assert.Equal(new[] { Key("Tower.rvt"), Key("Annex.rvt") }, Assert.Single(backend.Starts));
        }

        [Fact]
        public void UntickingEveryDocumentLeavesNothingToStartOn() {
            var panel = Panel();

            panel.ChoiceDocuments[0].IsChosen = false;

            Assert.False(panel.CanStart);
            Assert.True(panel.HasChooseHint);
            Assert.Equal(string.Empty, panel.StartLabel);
        }

        [Fact]
        public void TheUsersChoiceStandsWhenAnotherDocumentBecomesActive() {
            OpenOnly(Open("Tower.rvt", active: true), Open("Annex.rvt"));
            var panel = Panel();
            panel.ChoiceDocuments[1].IsChosen = true;
            panel.ChoiceDocuments[0].IsChosen = false;

            OpenOnly(Open("Tower.rvt"), Open("Annex.rvt", active: true));
            panel.Refresh();

            Assert.Equal(new[] { false, true }, panel.ChoiceDocuments.Select(row => row.IsChosen));
            Assert.Equal("Start on Annex.rvt", panel.StartLabel);
        }

        [Fact]
        public void UntouchedTheTickFollowsTheActiveDocument() {
            OpenOnly(Open("Tower.rvt", active: true), Open("Annex.rvt"));
            var panel = Panel();

            OpenOnly(Open("Tower.rvt"), Open("Annex.rvt", active: true));
            panel.Refresh();

            Assert.Equal(new[] { false, true }, panel.ChoiceDocuments.Select(row => row.IsChosen));
        }

        [Fact]
        public void DocumentsWithNoViewAreNotOffered() {
            OpenOnly(Open("Tower.rvt", active: true), Open("Family1", background: true));

            var panel = Panel();

            Assert.Equal(new[] { "Tower.rvt" }, panel.ChoiceDocuments.Select(row => row.Title));
        }

        [Fact]
        public void ARowsTickChangesWithoutTheListBeingRebuilt() {
            OpenOnly(Open("Tower.rvt", active: true), Open("Annex.rvt"));
            var panel = Panel();
            var annex = panel.ChoiceDocuments[1];

            annex.IsChosen = true;

            Assert.Same(annex, panel.ChoiceDocuments[1]);
            Assert.True(annex.IsChosen);
        }

        [Fact]
        public void WhenSessionsStartAutomaticallyThePanelSaysSoAndOffersNoStart() {
            backend.Session = Session("inactive", start: "auto");

            var panel = Panel();

            Assert.Equal("automatic", panel.DocumentLine);
            Assert.False(panel.CanStart || panel.IsChoosing);
        }

        [Fact]
        public void AnAutomaticSessionListsItsDocumentsButCanOnlyBePaused() {
            backend.Session = Session("active", "auto", null, "Tower.rvt", "Annex.rvt");
            OpenOnly(Open("Tower.rvt"), Open("Annex.rvt"), Open("Site.rvt", active: true));

            var panel = Panel();

            Assert.True(panel.CanPause);
            Assert.False(panel.CanEnd || panel.IsActiveOutside || panel.HasOtherDocuments);
            Assert.Equal(new[] { "Tower.rvt", "Annex.rvt" }, panel.SessionDocuments.Select(row => row.Title));
            Assert.DoesNotContain(panel.SessionDocuments, row => row.CanRemove);
            Assert.Equal("since " + Local(Started), panel.DocumentLine);
        }

        [Fact]
        public void AnActiveSessionCanBePausedOrEnded() {
            backend.Session = Session("active");

            var panel = Panel();

            Assert.Equal("ACTIVE", panel.StateLabel);
            Assert.Equal("since " + Local(Started), panel.DocumentLine);
            Assert.True(panel.CanPause && panel.CanEnd);
            Assert.False(panel.CanStart || panel.CanResume || panel.IsChoosing);
        }

        [Fact]
        public void TheSessionsOnlyDocumentCanNotBeTakenOut() {
            backend.Session = Session("active");

            var row = Assert.Single(Panel().SessionDocuments);

            Assert.False(row.CanRemove || row.CanClose);
        }

        [Fact]
        public void TakingADocumentOutCallsTheBackendAndShowsARefusal() {
            backend.Session = Session("active", "user", null, "Tower.rvt", "Annex.rvt");
            var panel = Panel();

            panel.SessionDocuments[1].RemoveCommand.Execute(null);
            backend.Refusal = new AgentException("session_locked", "Not while a run executes.");
            panel.SessionDocuments[1].RemoveCommand.Execute(null);

            Assert.Equal(new[] { "Remove " + Key("Annex.rvt") }, backend.Calls);
            Assert.Equal("Not while a run executes.", panel.ErrorText);
        }

        [Fact]
        public void ADocumentAnAgentOpenedIsMarkedAndClosesInsteadOfLeaving() {
            backend.Session = OpenedByAgent(Session("active", "user", null, "Tower.rvt", "Family1"), "Family1");
            var panel = Panel();

            var family = panel.SessionDocuments[1];
            family.CloseCommand.Execute(null);

            Assert.Equal("(agent)", family.Note);
            Assert.True(family.CanClose);
            Assert.False(family.CanRemove);
            Assert.True(panel.SessionDocuments[0].CanRemove);
            Assert.Equal(new[] { Key("Family1") }, backend.Closes);
        }

        [Fact]
        public void APausedSessionCanBeResumedOrEnded() {
            backend.Session = Session("paused");

            var panel = Panel();

            Assert.Equal("PAUSED", panel.StateLabel);
            Assert.True(panel.CanResume && panel.CanEnd);
            Assert.False(panel.CanStart || panel.CanPause || panel.HasPausedReason);
        }

        [Fact]
        public void APauseByPyRevitSaysWhy() {
            backend.Session = Session("paused");
            backend.Session["paused_reason"] = "it changed Annex.rvt.";

            var panel = Panel();

            Assert.True(panel.HasPausedReason);
            Assert.Equal("paused: it changed Annex.rvt.", panel.PausedReason);
            Assert.True(panel.CanResume);

            backend.Session = Session("active");
            backend.Session["paused_reason"] = "stale";
            panel.Refresh();

            Assert.False(panel.HasPausedReason);
            Assert.Equal(string.Empty, panel.PausedReason);
        }

        [Fact]
        public void APauseWhenThePanelWasHiddenSaysSoInThePanelsOwnWords() {
            backend.Session = Session("paused");
            backend.Session["paused_cause"] = "panel_hidden";
            backend.Session["paused_reason"] = "the agent panel in Revit was closed or hidden.";

            var panel = Panel();

            Assert.True(panel.HasPausedReason);
            Assert.Equal("panel hidden", panel.PausedReason);
        }

        [Fact]
        public void APauseByAnAgentSaysSoInThePanelsOwnWords() {
            backend.Session = Session("paused");
            backend.Session["paused_cause"] = "agent";
            backend.Session["paused_reason"] = "an agent paused it.";

            var panel = Panel();

            Assert.True(panel.HasPausedReason);
            Assert.Equal("agent paused", panel.PausedReason);
        }

        [Fact]
        public void OpeningAChangedElementSendsItsKeyAndIdAndShowsWhyItFailed() {
            var panel = Panel();
            backend.ChangedDocuments.Add(new AgentDocumentChanges(
                "doc-a", "Tower.rvt", AgentBaselineCause.Joined, Started, new[] {
                    new AgentChangedElement(
                        5, AgentChangeStatus.Modified, AgentChangeSource.User, false,
                        new AgentElementInfo(AgentElementKind.Element, "Walls", "Basic Wall")),
                }));
            panel.Refresh();
            Assert.Empty(panel.Changes.Documents);

            panel.IsChangesShown = true;
            panel.Changes.Documents[0].Groups[0].Rows[0].OpenCommand.Execute(null);
            backend.OpenChangeFailure("The element is gone.");

            Assert.Equal(new[] { ("doc-a", 5L) }, backend.OpenedChanges);
            Assert.Equal("The element is gone.", panel.ErrorText);
        }

        [Fact]
        public void APendingRequestShowsItsReasonAndStartsOnTheTickedDocuments() {
            backend.Session = Session("inactive", request: new JObject { ["reason"] = "Renumber doors", ["requested"] = Started.ToString("o") });

            var panel = Panel();
            panel.AcceptCommand.Execute(null);

            Assert.True(panel.HasRequest);
            Assert.Equal("Renumber doors", panel.RequestReason);
            Assert.Equal("asked " + Local(Started), panel.RequestTime);
            Assert.Equal("Start on Tower.rvt", panel.AcceptLabel);
            Assert.Equal(new[] { Key("Tower.rvt") }, Assert.Single(backend.Starts));
        }

        [Fact]
        public void APendingRequestWhilePausedResumesWhenAccepted() {
            backend.Session = Session("paused", request: new JObject { ["reason"] = null });

            var panel = Panel();
            panel.AcceptCommand.Execute(null);

            Assert.Equal("no reason", panel.RequestReason);
            Assert.Equal("Resume", panel.AcceptLabel);
            Assert.Equal(new[] { "Resume" }, backend.Calls);
        }

        [Fact]
        public void OtherOpenDocumentsAreOfferedToAdd() {
            backend.Session = Session("active");
            OpenOnly(Open("Tower.rvt"), Open("Annex.rvt", active: true), Open("Family1", background: true));

            var panel = Panel();
            var annex = Assert.Single(panel.OtherDocuments);
            annex.AddCommand.Execute(null);
            backend.AddFailure("'Annex.rvt' is already part of the agent session.");

            Assert.True(panel.HasOtherDocuments);
            Assert.Equal("Annex.rvt", annex.Title);
            Assert.Equal("(active)", annex.Note);
            Assert.Equal(new[] { Key("Annex.rvt") }, backend.Adds);
            Assert.Equal("'Annex.rvt' is already part of the agent session.", panel.ErrorText);
        }

        [Fact]
        public void AnActiveDocumentOutsideTheSessionIsPointedOutButNothingIsPaused() {
            backend.Session = Session("active");
            OpenOnly(Open("Tower.rvt"), Open("Annex.rvt", active: true));

            var panel = Panel();

            Assert.True(panel.IsActiveOutside);
            Assert.Equal("Annex.rvt not in session", panel.ActiveOutsideText);
            Assert.Equal("ACTIVE", panel.StateLabel);
            Assert.True(panel.CanPause);

            OpenOnly(Open("Tower.rvt"), Open("Annex.rvt"));
            panel.Refresh();
            Assert.False(panel.IsActiveOutside);

            OpenOnly(Open("Tower.rvt", active: true), Open("Annex.rvt"));
            panel.Refresh();
            Assert.False(panel.IsActiveOutside);
            Assert.Equal(string.Empty, panel.ActiveOutsideText);
        }

        [Fact]
        public void ADocumentAlreadyInTheSessionIsNotOfferedAgain() {
            backend.Session = Session("paused", "user", null, "Tower.rvt", "Annex.rvt");
            OpenOnly(Open("Tower.rvt"), Open("Annex.rvt", active: true));

            var panel = Panel();

            Assert.False(panel.HasOtherDocuments || panel.IsActiveOutside);
            Assert.All(panel.SessionDocuments, row => Assert.True(row.CanRemove));
        }

        [Fact]
        public void NothingToAddWithoutASession() {
            backend.Session = Session("inactive");
            OpenOnly(Open("Tower.rvt"), Open("Annex.rvt", active: true));

            var panel = Panel();

            Assert.False(panel.HasOtherDocuments || panel.HasSessionDocuments);
        }

        [Fact]
        public void EachCommandCallsTheBackend() {
            var panel = Panel();

            panel.PauseCommand.Execute(null);
            panel.ResumeCommand.Execute(null);
            panel.EndCommand.Execute(null);
            panel.DeclineCommand.Execute(null);
            panel.StartCommand.Execute(null);

            Assert.Equal(new[] { "Pause", "Resume", "End", "Decline" }, backend.Calls);
            Assert.Single(backend.Starts);
        }

        [Fact]
        public void AnEndThatFailsLaterShowsTheError() {
            backend.Session = Session("active");
            var panel = Panel();

            panel.EndCommand.Execute(null);
            backend.EndFailure("Revit is busy.");

            Assert.Equal("Revit is busy.", panel.ErrorText);
        }

        [Fact]
        public void ARefusedActionShowsItsMessageUntilTheNextAction() {
            backend.Refusal = new AgentException("session_inactive", "There is no agent session to pause.");
            var panel = Panel();

            panel.PauseCommand.Execute(null);
            Assert.True(panel.HasError);
            Assert.Equal("There is no agent session to pause.", panel.ErrorText);

            backend.Refusal = null;
            panel.ResumeCommand.Execute(null);
            Assert.False(panel.HasError);
        }

        [Fact]
        public void AStartThatFailsLaterShowsTheError() {
            var panel = Panel();

            panel.StartCommand.Execute(null);
            backend.ReportStartFailure("Revit is busy.");

            Assert.Equal("Revit is busy.", panel.ErrorText);
        }

        [Fact]
        public void TheLastRequestShowsWhatWhenAndHowItEnded() {
            var record = backend.Activity.Arrive("modify", "Add walls", null, (null, null), Started);
            backend.Activity.Finish(record, "committed", Started);

            var panel = Panel();

            Assert.True(panel.HasLast);
            Assert.Equal("Change: Add walls | " + Local(Started) + " | committed", panel.LastText);
        }

        [Fact]
        public void AWaitingRequestSaysWhatHoldsItUp() {
            var record = backend.Activity.Arrive("query", null, null, (null, null), Started);
            Assert.Equal("Query waiting", Panel().WaitingText);

            backend.Dialogs.Add("'Save reminder' (#32770)");
            Assert.Equal("Query blocked by 'Save reminder' (#32770)", Panel().WaitingText);

            backend.Activity.Start(record, Started);
            Assert.Equal("Query running", Panel().WaitingText);

            backend.Activity.BeginApproval();
            Assert.Equal("Query approval", Panel().WaitingText);
        }

        [Fact]
        public void PolicyAndClientAreShown() {
            backend.Policy = "readonly";
            var panel = Panel();
            Assert.Equal("read-only", panel.PolicyText);
            Assert.Equal("unknown client", panel.ClientText);

            backend.Activity.NoteClient("Claude Code");
            panel.Refresh();
            Assert.Equal("Claude Code", panel.ClientText);
        }

        [Fact]
        public void AMissingStringFallsBackToItsKey() {
            backend.Policy = "auto";

            Assert.Equal("AgentPanel.Policy.Auto", Panel().PolicyText);
        }

        private static JObject RecordingRequest(string reason, bool screenshots, int maxDurationSeconds) {
            return new JObject {
                ["recording"] = false,
                ["start"] = "user",
                ["pending_request"] = new JObject {
                    ["reason"] = reason,
                    ["requested"] = Started.ToString("o"),
                    ["options"] = new JObject { ["screenshots"] = screenshots, ["max_duration_s"] = maxDurationSeconds },
                },
            };
        }

        [Fact]
        public void WhileTheHostIsOffTheRecorderIsHidden() {
            backend.HostRunning = false;
            backend.Recording = RecordingRequest("Reproduce the crash", true, 1800);

            var panel = Panel();

            Assert.False(panel.ShowsRecording || panel.CanRecord || panel.CanStopRecording || panel.HasRecordingRequest || panel.IsRecording);
        }

        [Fact]
        public void WithNothingRecordedTheUserCanRecordWithOrWithoutASession() {
            var withoutSession = Panel();
            backend.Session = Session("active");
            var withSession = Panel();

            foreach (var panel in new[] { withoutSession, withSession }) {
                Assert.True(panel.ShowsRecording);
                Assert.True(panel.CanRecord);
                Assert.False(panel.IsRecording || panel.CanStopRecording || panel.HasRecordingRequest);
                Assert.Equal("not recording", panel.RecordingLine);
            }
        }

        [Fact]
        public void ARunningRecordingSaysSinceWhenAndCanOnlyBeStopped() {
            backend.Recording = new JObject {
                ["recording"] = true,
                ["started"] = Started.ToString("o"),
                ["options"] = new JObject { ["screenshots"] = true, ["max_duration_s"] = 1800 },
                ["pending_request"] = new JObject { ["reason"] = "stale" },
            };

            var panel = Panel();

            Assert.True(panel.IsRecording);
            Assert.True(panel.CanStopRecording);
            Assert.False(panel.CanRecord || panel.HasRecordingRequest);
            Assert.Equal("recording since " + Local(Started) + " for 30 min", panel.RecordingLine);
        }

        [Fact]
        public void ARequestToRecordShowsItsReasonLimitsAndTimeInPlaceOfThePlainButton() {
            backend.Recording = RecordingRequest("Reproduce the crash", false, 90);

            var panel = Panel();

            Assert.True(panel.HasRecordingRequest);
            Assert.False(panel.CanRecord || panel.IsRecording);
            Assert.Equal("Reproduce the crash", panel.RecordingRequestReason);
            Assert.Equal("2 min without screenshots", panel.RecordingRequestLimits);
            Assert.Equal("asked " + Local(Started), panel.RecordingRequestTime);
        }

        [Fact]
        public void ARequestToRecordWithoutAReasonSaysSoAndNamesItsScreenshots() {
            backend.Recording = RecordingRequest(null, true, 1800);

            var panel = Panel();

            Assert.Equal("no reason", panel.RecordingRequestReason);
            Assert.Equal("30 min with screenshots", panel.RecordingRequestLimits);
        }

        [Fact]
        public void TheRecorderButtonsStartStopAndDeclineAndShowWhatWentWrong() {
            var panel = Panel();

            panel.RecordCommand.Execute(null);
            panel.StopRecordingCommand.Execute(null);
            panel.DeclineRecordingCommand.Execute(null);
            backend.RecordingFailure("Revit is busy and could not stop the recording.");

            Assert.Equal(new[] { "StartRecording", "StopRecording", "DeclineRecording" }, backend.Calls);
            Assert.Equal("Revit is busy and could not stop the recording.", panel.ErrorText);
        }

        [Fact]
        public void RefreshTellsTheViewThatEverythingChanged() {
            var panel = Panel();
            string changed = null;
            panel.PropertyChanged += (_, args) => changed = args.PropertyName;

            panel.Refresh();

            Assert.Equal(string.Empty, changed);
        }

        [Fact]
        public void ClickingALoggedElementShowsItOrTheRefusal() {
            var record = backend.Activity.Arrive("modify", "Add walls", null, ("s1", "Tower.rvt"), Started);
            backend.Activity.Finish(record, "committed", Started, new JObject {
                ["document"] = "Tower.rvt",
                ["document_path"] = "C:\\models\\Tower.rvt",
                ["elements"] = new JArray(new JObject { ["id"] = 5, ["name"] = "Wall" }),
            });
            var panel = Panel();

            panel.Log.Groups[0].Entries[0].Elements[0].SelectCommand.Execute(null);
            backend.ShowFailure("The link belongs to a different or closed document.");

            var shown = Assert.Single(backend.Shown);
            Assert.Equal(new long[] { 5 }, shown.Ids);
            Assert.Equal("Tower.rvt", shown.Document);
            Assert.Equal("C:\\models\\Tower.rvt", shown.DocumentPath);
            Assert.Equal("The link belongs to a different or closed document.", panel.ErrorText);
        }

        [Fact]
        public void ALoggedCaptureShowsItsThumbnailAndOpensTheImageOrTheFailure() {
            var record = backend.Activity.Arrive("capture", "Check the plan", null, ("s1", "Tower.rvt"), Started);
            backend.Activity.Finish(record, "ok", Started, new JObject {
                ["view"] = "Level 1",
                ["width"] = 1200,
                ["height"] = 800,
                ["image"] = "C:\\captures\\a.png",
            });
            var panel = Panel();
            var capture = panel.Log.Groups[0].Entries[0].Capture;

            Assert.Equal("thumbnail of C:\\captures\\a.png", capture.Thumbnail);
            capture.OpenCommand.Execute(null);
            backend.OpenFailure("The image is no longer on disk.");

            Assert.Equal(new[] { "C:\\captures\\a.png" }, backend.Opened);
            Assert.Equal("The image is no longer on disk.", panel.ErrorText);
        }

        private void OfferTerminal(params (string Name, string Command)[] commands) {
            backend.Terminal = new AgentTerminalSettings(
                true, commands.ToDictionary(entry => entry.Name, entry => entry.Command),
                new AgentTerminalFolder(null, "C:\\work"));
        }

        private void OfferFolders(params (string Name, string Path)[] folders) {
            backend.Terminal = new AgentTerminalSettings(
                true, new Dictionary<string, string> { ["Claude"] = "claude" }, new AgentTerminalFolder(null, "C:\\work"),
                folders.ToDictionary(entry => entry.Name, entry => entry.Path));
        }

        private static void Pick(AgentPanelViewModel panel, string folder) {
            panel.TerminalFolders.Single(choice => choice.Name == folder).IsChosen = true;
        }

        private static IEnumerable<string> Picked(AgentPanelViewModel panel) {
            return panel.TerminalFolders.Where(choice => choice.IsChosen).Select(choice => choice.Name);
        }

        private static void Click(AgentPanelViewModel panel, string launcher) {
            panel.Launchers.Single(button => button.Name == launcher).LaunchCommand.Execute(null);
        }

        [Fact]
        public void ATerminalStartsOnlyFromItsButtons() {
            OfferTerminal(("Claude", "claude"), ("Blank", " "));

            var panel = Panel();
            panel.Refresh();

            Assert.True(panel.CanLaunch);
            Assert.Equal(new[] { "PowerShell", "Claude" }, panel.Launchers.Select(button => button.Name));
            Assert.Empty(backend.Terminals);
            Assert.Equal("log", panel.Layout);
        }

        [Fact]
        public void AStartedTerminalCollapsesTheLogToASummary() {
            OfferTerminal(("Claude", "claude"));
            var panel = Panel();
            panel.ShowsDetails = true;

            Click(panel, "Claude");

            var terminal = Assert.Single(backend.Terminals);
            Assert.Equal(("claude", "C:\\work"), (terminal.Command, terminal.Folder));
            Assert.Equal("Claude", panel.TerminalName);
            Assert.Equal("terminal", panel.Layout);
            Assert.False(panel.ShowsDrawer);
            Assert.True(panel.IsChangesShown);
            Assert.False(panel.CanLaunch);
            Assert.Equal("no requests", panel.DrawerSummary);

            panel.IsDrawerExpanded = true;

            Assert.Equal("split", panel.Layout);
            Assert.True(panel.ShowsDrawer);
        }

        [Fact]
        public void WithoutNamedFoldersThereIsNothingToPick() {
            OfferFolders(("Blank", " "));

            var panel = Panel();
            Click(panel, "Claude");

            Assert.False(panel.HasTerminalFolders);
            Assert.Equal("C:\\work", Assert.Single(backend.Terminals).Folder);
            Assert.Equal("Claude", panel.TerminalName);
        }

        [Fact]
        public void EveryTerminalStartsInThePickedFolder() {
            OfferFolders(("Families", "C:\\families"), ("Project", "C:\\project"));
            var panel = Panel();

            Assert.Equal(new[] { "Default", "Families", "Project" }, panel.TerminalFolders.Select(choice => choice.Name));
            Assert.Equal(new[] { "Default" }, Picked(panel));

            Pick(panel, "Families");
            Click(panel, "Claude");

            Assert.Equal(new[] { "Families" }, Picked(panel));
            Assert.Equal("Claude in Families", panel.TerminalName);

            panel.CloseTerminalCommand.Execute(null);
            Click(panel, "PowerShell");
            panel.CloseTerminalCommand.Execute(null);
            Pick(panel, "Default");
            Click(panel, "PowerShell");

            Assert.Equal(new[] { "C:\\families", "C:\\families", "C:\\work" }, backend.Terminals.Select(terminal => terminal.Folder));
            Assert.Equal("PowerShell in Default", panel.TerminalName);
        }

        [Fact]
        public void APickedFolderTakenOutOfTheSettingsFallsBackToTheDefault() {
            OfferFolders(("Families", "C:\\families"), ("Project", "C:\\project"));
            var panel = Panel();
            Pick(panel, "Families");

            OfferFolders(("Project", "C:\\project"));
            panel.Refresh();

            Assert.Equal(new[] { "Default" }, Picked(panel));

            OfferFolders(("Families", "C:\\families"));
            Click(panel, "Claude");

            Assert.Equal("C:\\work", Assert.Single(backend.Terminals).Folder);
        }

        [Fact]
        public void ThePickedFolderSurvivesTheHostBeingOff() {
            OfferFolders(("Families", "C:\\families"));
            var panel = Panel();
            Pick(panel, "Families");

            backend.HostRunning = false;
            panel.Refresh();
            Assert.False(panel.HasTerminalFolders);

            backend.HostRunning = true;
            panel.Refresh();
            Assert.Equal(new[] { "Families" }, Picked(panel));
        }

        [Fact]
        public void AnEndedTerminalStaysUntilAnotherStartsOrItIsClosed() {
            OfferTerminal();
            var panel = Panel();
            Click(panel, "PowerShell");

            backend.Terminals[0].End();

            Assert.True(panel.CanLaunch);
            Assert.True(panel.HasTerminal);

            Click(panel, "PowerShell");

            Assert.True(backend.Terminals[0].IsDisposed);
            Assert.False(backend.Terminals[1].IsDisposed);

            panel.CloseTerminalCommand.Execute(null);

            Assert.True(backend.Terminals[1].IsDisposed);
            Assert.False(panel.HasTerminal);
            Assert.Equal("log", panel.Layout);
        }

        [Fact]
        public void TurningTheTerminalOffClosesTheOpenOne() {
            OfferTerminal();
            var panel = Panel();
            Click(panel, "PowerShell");

            backend.Terminal = AgentTerminalSettings.Off;
            panel.Refresh();

            Assert.True(backend.Terminals[0].IsDisposed);
            Assert.False(panel.CanLaunch);
            Assert.Empty(panel.Launchers);
        }

        [Fact]
        public void ATerminalThatCannotOpenShowsWhy() {
            OfferTerminal();
            backend.TerminalFailure = "no such folder";
            var panel = Panel();

            Click(panel, "PowerShell");

            Assert.Equal("no such folder", panel.ErrorText);
            Assert.False(panel.HasTerminal);
        }

        [Fact]
        public void TheCollapsedSummaryCountsWhatTheAgentChanged() {
            OfferTerminal();
            backend.ChangedDocuments.Add(new AgentDocumentChanges(
                "doc-a", "Tower.rvt", AgentBaselineCause.Joined, Started,
                new[] {
                    Changed(1, AgentChangeStatus.Added, AgentChangeSource.Agent),
                    Changed(2, AgentChangeStatus.Modified, AgentChangeSource.Agent | AgentChangeSource.User),
                    Changed(3, AgentChangeStatus.Deleted, AgentChangeSource.User),
                    Changed(4, AgentChangeStatus.Modified, AgentChangeSource.Agent, sideEffect: true),
                }));
            var panel = Panel();

            Click(panel, "PowerShell");

            Assert.Equal("1 added, 1 modified, 0 deleted", panel.ChangeSummary);
        }

        [Fact]
        public void TheHeaderNamesTheSessionsDocuments() {
            backend.Session = Session("active", documents: new[] { "Tower.rvt", "Annex.rvt" });

            var panel = Panel();

            Assert.Equal($"2 documents, since {Local(Started)}", panel.HeaderLine);
            Assert.False(panel.ShowsDocumentLine);
        }

        private static AgentChangedElement Changed(
            long id, AgentChangeStatus status, AgentChangeSource source, bool sideEffect = false) {
            return new AgentChangedElement(
                id, status, source, sideEffect, new AgentElementInfo(AgentElementKind.Element, "Walls", "Basic Wall"));
        }

        private sealed class FakeTerminal : IAgentTerminal {
            public FakeTerminal(string command, string folder) {
                Command = command;
                Folder = folder;
            }

            public string Command { get; }
            public string Folder { get; }
            public object View => this;
            public bool HasEnded { get; private set; }
            public bool IsDisposed { get; private set; }

            public event Action Ended;

            public void End() {
                HasEnded = true;
                Ended?.Invoke();
            }

            public void ApplyTheme(bool dark) {
            }

            public void Dispose() {
                IsDisposed = true;
            }
        }

        private sealed class FakeBackend : IAgentPanelBackend {
            public AgentTerminalSettings Terminal { get; set; } = AgentTerminalSettings.Off;
            public List<FakeTerminal> Terminals { get; } = new List<FakeTerminal>();
            public string TerminalFailure { get; set; }

            public IAgentTerminal OpenTerminal(string command, AgentTerminalFolder folder, Action<string> onError) {
                if (TerminalFailure != null) {
                    onError(TerminalFailure);
                    return null;
                }
                var terminal = new FakeTerminal(command, folder.Path);
                Terminals.Add(terminal);
                return terminal;
            }

            private Action<string> startFailure;

            public bool HostRunning { get; set; } = true;
            public string Policy { get; set; } = "ask";
            public List<AgentPanelOpenDocument> Documents { get; } = new List<AgentPanelOpenDocument> { Open("Tower.rvt", active: true) };
            public IList<AgentPanelOpenDocument> OpenDocuments => Documents;
            public JObject Session { get; set; } = AgentPanelViewModelTests.Session("inactive");
            public AgentActivity Activity { get; } = new AgentActivity();
            public List<string> Dialogs { get; } = new List<string>();
            public List<string> Calls { get; } = new List<string>();
            public List<IList<string>> Starts { get; } = new List<IList<string>>();
            public List<string> Adds { get; } = new List<string>();
            public List<string> Closes { get; } = new List<string>();
            public Action<string> AddFailure { get; private set; }
            public Action<string> EndFailure { get; private set; }
            public AgentException Refusal { get; set; }

            public IList<string> OpenDialogs() {
                return Dialogs;
            }

            public void Start(IList<string> keys, Action<string> onError) {
                Starts.Add(keys);
                startFailure = onError;
            }

            public void Add(string key, Action<string> onError) {
                Adds.Add(key);
                AddFailure = onError;
            }

            public void Remove(string key) {
                Record("Remove " + key);
            }

            public void Close(string key, Action<string> onError) {
                Closes.Add(key);
            }

            public void ReportStartFailure(string message) {
                startFailure(message);
            }

            public List<(IList<long> Ids, string Document, string DocumentPath)> Shown { get; } = new List<(IList<long>, string, string)>();

            public Action<string> ShowFailure { get; private set; }

            public void ShowElements(IList<long> ids, string document, string documentPath, Action<string> onError) {
                Shown.Add((ids, document, documentPath));
                ShowFailure = onError;
            }

            public List<string> Opened { get; } = new List<string>();

            public Action<string> OpenFailure { get; private set; }

            public object LoadThumbnail(string path) {
                return "thumbnail of " + path;
            }

            public void OpenImage(string path, Action<string> onError) {
                Opened.Add(path);
                OpenFailure = onError;
            }

            public void Pause() {
                Record("Pause");
            }

            public void Resume() {
                Record("Resume");
            }

            public void End(Action<string> onError) {
                Record("End");
                EndFailure = onError;
            }

            public void Decline() {
                Record("Decline");
            }

            public JObject Recording { get; set; } = new JObject { ["recording"] = false, ["start"] = "user" };

            public Action<string> RecordingFailure { get; private set; }

            public void StartRecording(Action<string> onError) {
                Record("StartRecording");
                RecordingFailure = onError;
            }

            public void StopRecording(Action<string> onError) {
                Record("StopRecording");
                RecordingFailure = onError;
            }

            public void DeclineRecording() {
                Record("DeclineRecording");
            }

            public List<AgentDocumentChanges> ChangedDocuments { get; } = new List<AgentDocumentChanges>();

            public IList<AgentDocumentChanges> Changes => ChangedDocuments;

            public List<(string DocumentKey, long Id)> OpenedChanges { get; } = new List<(string, long)>();

            public Action<string> OpenChangeFailure { get; private set; }

            public void OpenChangedElement(string documentKey, long id, Action<string> onError) {
                OpenedChanges.Add((documentKey, id));
                OpenChangeFailure = onError;
            }

            private void Record(string call) {
                if (Refusal != null)
                    throw Refusal;
                Calls.Add(call);
            }
        }
    }
}
