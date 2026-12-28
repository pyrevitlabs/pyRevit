using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using PyRevitLabs.PyRevit.Runtime.Agent;
using pyRevitLabs.Json.Linq;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    public sealed class AgentSessionTests {
        private static readonly DateTime Now = new DateTime(2026, 10, 5, 12, 0, 0, DateTimeKind.Utc);
        private readonly object document = new object();
        private readonly object annex = new object();
        private readonly AgentSessionTracker tracker = new AgentSessionTracker();

        private static AgentSessionDocument Doc(object reference, string key, string title) {
            return new AgentSessionDocument(reference, key, title);
        }

        private AgentSessionDocument Tower => Doc(document, "doc-1", "Tower.rvt");
        private AgentSessionDocument Annex => Doc(annex, "doc-2", "Annex.rvt");

        private string StartOnDocument() {
            return tracker.Start(new[] { Tower }, Now);
        }

        private bool StartAutomatically() {
            tracker.SetStartMode(AgentSessionStart.Auto, Now);
            return tracker.StartAutomatically(new[] { Tower, Annex }, Now);
        }

        private void Arrive() {
            tracker.CheckOnArrival();
        }

        private void Dequeue(Func<object, bool> isTarget, string targetTitle) {
            tracker.CheckOnDequeue(isTarget, targetTitle);
        }

        private static Func<object, bool> Is(object reference) {
            return candidate => ReferenceEquals(candidate, reference);
        }

        private static string[] Titles(JObject status) {
            return status["documents"].Select(entry => entry.Value<string>("title")).ToArray();
        }

        private static string CodeOf(Action action) {
            return Assert.Throws<AgentException>(action).Code;
        }

        private static string MessageOf(Action action) {
            return Assert.Throws<AgentException>(action).Message;
        }

        private static bool IsNull(JToken token) {
            return token == null || token.Type == JTokenType.Null;
        }

        [Fact]
        public void StartingOpensAnActiveSessionOnTheChosenDocuments() {
            var id = tracker.Start(new[] { Tower, Annex }, Now);

            var status = tracker.Describe();
            Assert.Equal(AgentSessionState.Active, tracker.State);
            Assert.Equal("active", status.Value<string>("state"));
            Assert.Equal("user", status.Value<string>("start"));
            Assert.False(status.Value<bool>("automatic"));
            Assert.Equal(id, status.Value<string>("id"));
            Assert.Equal(new[] { "doc-1", "doc-2" }, status["documents"].Select(entry => entry.Value<string>("key")));
            Assert.Equal(new[] { "Tower.rvt", "Annex.rvt" }, Titles(status));
            Assert.Equal(Now.ToString("o"), status.Value<string>("started"));
            Assert.Equal((id, "Tower.rvt, Annex.rvt"), tracker.CurrentSession);
        }

        [Fact]
        public void ASessionNeedsADocument() {
            Assert.Throws<ArgumentException>(() => tracker.Start(new AgentSessionDocument[0], Now));
            Assert.Equal(AgentSessionState.Inactive, tracker.State);
        }

        [Fact]
        public void AnInactiveSessionDescribesNoDocument() {
            var status = tracker.Describe();

            Assert.Equal("inactive", status.Value<string>("state"));
            Assert.Equal("user", status.Value<string>("start"));
            Assert.False(status.Value<bool>("automatic"));
            Assert.Null(status.Value<string>("id"));
            Assert.True(IsNull(status["documents"]));
            Assert.Null(status.Value<string>("started"));
            Assert.Empty(tracker.Documents);
        }

        [Fact]
        public void ASecondSessionCanNotStartWhileOneIsActiveOrPaused() {
            StartOnDocument();
            Assert.Equal("session_active", CodeOf(() => tracker.Start(new[] { Annex }, Now)));

            tracker.Pause();
            Assert.Equal("session_active", CodeOf(() => tracker.Start(new[] { Annex }, Now)));
        }

        [Fact]
        public void PauseAndResumeMoveBetweenActiveAndPaused() {
            StartOnDocument();

            tracker.Pause();
            Assert.Equal(AgentSessionState.Paused, tracker.State);
            tracker.Resume();
            Assert.Equal(AgentSessionState.Active, tracker.State);
        }

        [Fact]
        public void PausingOrResumingWithoutASessionIsRefused() {
            Assert.Equal("session_inactive", CodeOf(tracker.Pause));
            Assert.Equal("session_inactive", CodeOf(() => tracker.Resume()));
        }

        [Fact]
        public void EndingRemembersWhyAndReturnsToInactive() {
            var id = StartOnDocument();

            Assert.True(tracker.End(AgentSessionEndReasons.EndedByClient, Now));

            var ended = tracker.Describe()["last_ended"];
            Assert.Equal(AgentSessionState.Inactive, tracker.State);
            Assert.Empty(tracker.Documents);
            Assert.Equal(id, ended.Value<string>("id"));
            Assert.Equal("Tower.rvt", ended.Value<string>("document"));
            Assert.Equal(AgentSessionEndReasons.EndedByClient, ended.Value<string>("reason"));
            Assert.False(tracker.End(AgentSessionEndReasons.EndedByClient, Now));
        }

        [Fact]
        public void NothingLoosensTheGateWhileARunExecutes() {
            StartOnDocument();
            tracker.Pause();

            using (tracker.BeginRun()) {
                Assert.Equal("session_locked", CodeOf(() => tracker.Resume()));
                Assert.Equal("session_locked", CodeOf(() => tracker.SetStartMode(AgentSessionStart.Auto, Now)));
                Assert.Equal("session_locked", CodeOf(() => tracker.AddDocument(Annex, byUser: true)));
                Assert.True(tracker.EndInRevit(Now));
                Assert.Equal("session_locked", CodeOf(() => StartOnDocument()));
            }

            Assert.Equal(AgentSessionStart.User, tracker.StartMode);
            Assert.Equal(AgentSessionState.Inactive, tracker.State);
        }

        [Fact]
        public void PausingAndTighteningStillWorkWhileARunExecutes() {
            tracker.SetStartMode(AgentSessionStart.Auto, Now);
            StartOnDocument();

            using (tracker.BeginRun()) {
                Assert.True(tracker.AddDocument(Annex, byUser: false));
                tracker.Pause();
                tracker.SetStartMode(AgentSessionStart.User, Now);
            }

            Assert.Equal(AgentSessionState.Paused, tracker.State);
            Assert.Equal(AgentSessionStart.User, tracker.StartMode);
        }

        [Fact]
        public void GoingBackToStartingWithTheUserEndsASessionThatStartedAutomatically() {
            StartAutomatically();
            tracker.Pause();

            tracker.SetStartMode(AgentSessionStart.User, Now);

            var ended = tracker.Describe()["last_ended"];
            Assert.Equal(AgentSessionState.Inactive, tracker.State);
            Assert.False(tracker.StartedAutomatically);
            Assert.Equal(AgentSessionEndReasons.StartChanged, ended.Value<string>("reason"));
            Assert.Equal("Tower.rvt, Annex.rvt", ended.Value<string>("document"));
            Assert.Contains("no longer start automatically", MessageOf(Arrive));
        }

        [Fact]
        public void GoingBackToStartingWithTheUserKeepsASessionTheUserStarted() {
            tracker.SetStartMode(AgentSessionStart.Auto, Now);
            StartOnDocument();

            tracker.SetStartMode(AgentSessionStart.User, Now);

            Assert.Equal(AgentSessionState.Active, tracker.State);
            Assert.Equal(new[] { "Tower.rvt" }, Titles(tracker.Describe()));
        }

        [Fact]
        public void AnAdminPinEndsAnAutomaticSessionWithoutAsking() {
            var answers = new Queue<bool>(new[] { true });
            var pinned = new AgentSessionTracker(null, () => answers.Dequeue());
            pinned.SetStartMode(AgentSessionStart.Auto, Now);
            pinned.StartAutomatically(new[] { Tower }, Now);

            pinned.TightenStartModeToUser(Now);

            Assert.Equal(AgentSessionStart.User, pinned.StartMode);
            Assert.Equal(AgentSessionState.Inactive, pinned.State);
            Assert.Equal(AgentSessionEndReasons.StartChanged, pinned.Describe()["last_ended"].Value<string>("reason"));
        }

        [Fact]
        public void AnAdminPinKeepsASessionTheUserStarted() {
            tracker.SetStartMode(AgentSessionStart.Auto, Now);
            StartOnDocument();

            tracker.TightenStartModeToUser(Now);

            Assert.Equal(AgentSessionStart.User, tracker.StartMode);
            Assert.Equal(AgentSessionState.Active, tracker.State);
        }

        [Fact]
        public void AnAdminPinAppliesWhileARunExecutes() {
            tracker.SetStartMode(AgentSessionStart.Auto, Now);

            using (tracker.BeginRun())
                tracker.TightenStartModeToUser(Now);

            Assert.Equal(AgentSessionStart.User, tracker.StartMode);
        }

        [Fact]
        public void AfterAnAdminPinAutoNeedsTheConfirmationAgain() {
            var answers = new Queue<bool>(new[] { true, false });
            var asked = 0;
            var confirmed = new AgentSessionTracker(null, () => {
                asked++;
                return answers.Dequeue();
            });
            confirmed.SetStartMode(AgentSessionStart.Auto, Now);

            confirmed.TightenStartModeToUser(Now);
            confirmed.SetStartMode(AgentSessionStart.Auto, Now);

            Assert.Equal(2, asked);
            Assert.Equal(AgentSessionStart.User, confirmed.StartMode);
        }

        [Fact]
        public void ATrackerWithAGrantIssuerRefusesCallersWithoutTheUsersGrant() {
            var issuer = new AgentUserGrant.Issuer();
            var grant = issuer.IssueOnce();
            var stolenElsewhere = new AgentUserGrant.Issuer().IssueOnce();
            var guarded = new AgentSessionTracker(issuer);
            var refused = new List<string>();
            guarded.GrantRefused += refused.Add;

            Assert.Equal("session_locked", CodeOf(() => guarded.Start(new[] { Tower }, Now)));
            Assert.Equal(AgentSessionState.Inactive, guarded.State);
            guarded.Start(new[] { Tower }, Now, grant);
            Assert.Equal("session_locked", CodeOf(() => guarded.AddDocument(Annex, byUser: true, stolenElsewhere)));
            Assert.True(guarded.AddDocument(Annex, byUser: true, grant));
            guarded.Pause();
            Assert.Equal("session_locked", CodeOf(() => guarded.Resume()));
            Assert.Equal(AgentSessionState.Paused, guarded.State);
            guarded.Resume(grant);

            Assert.Equal(AgentSessionState.Active, guarded.State);
            Assert.Equal(
                new[] { AgentGrantActions.Start, AgentGrantActions.Add, AgentGrantActions.Resume }, refused);
        }

        [Fact]
        public void TheRefusalWithoutAGrantNamesWhatOnlyTheUserCanDo() {
            var guarded = new AgentSessionTracker(new AgentUserGrant.Issuer());

            Assert.Contains("Only the user can resume the agent session", MessageOf(() => guarded.Resume()));
        }

        [Fact]
        public void TheHostsOwnAddAndAnAutomaticStartNeedNoGrant() {
            var issuer = new AgentUserGrant.Issuer();
            var guarded = new AgentSessionTracker(issuer);
            var refused = new List<string>();
            guarded.GrantRefused += refused.Add;
            guarded.SetStartMode(AgentSessionStart.Auto, Now);

            Assert.True(guarded.StartAutomatically(new[] { Tower }, Now));
            Assert.True(guarded.AddDocument(Annex, byUser: false));
            Assert.Empty(refused);
        }

        [Fact]
        public void ResumedIsRaisedOnlyWhenAPausedSessionGoesBackToActive() {
            var resumed = 0;
            tracker.Resumed += () => resumed++;
            StartOnDocument();

            tracker.Resume();
            Assert.Equal(0, resumed);
            tracker.Pause();
            tracker.Resume();

            Assert.Equal(1, resumed);
        }

        /// <summary>Regression for #4517: a looser value found on the first read was trusted.</summary>
        [Fact]
        [Trait("Purpose", "Regression")]
        public void AnAutomaticStartModeOnTheFirstReadNeedsTheConfirmation() {
            var asked = 0;
            var first = new AgentSessionTracker(null, () => {
                asked++;
                return false;
            });

            first.SetStartMode(AgentSessionStart.Auto, Now);

            Assert.Equal(1, asked);
            Assert.Equal(AgentSessionStart.User, first.StartMode);
        }

        [Fact]
        public void StartingAutomaticallyLaterNeedsTheConfirmationAndANoIsAskedOnce() {
            var answers = new Queue<bool>(new[] { false, true });
            var asked = 0;
            var confirmed = new AgentSessionTracker(null, () => {
                asked++;
                return answers.Dequeue();
            });
            confirmed.SetStartMode(AgentSessionStart.User, Now);

            confirmed.SetStartMode(AgentSessionStart.Auto, Now);
            Assert.Equal(AgentSessionStart.User, confirmed.StartMode);
            confirmed.SetStartMode(AgentSessionStart.Auto, Now);
            Assert.Equal(1, asked);

            confirmed.SetStartMode(AgentSessionStart.User, Now);
            confirmed.SetStartMode(AgentSessionStart.Auto, Now);
            Assert.Equal(AgentSessionStart.Auto, confirmed.StartMode);
            Assert.Equal(2, asked);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ARequestDuringTheAutomaticStartPromptIsToldThatItWaits(bool answer) {
            const string prompt = "Revit is asking the user";
            AgentSessionTracker asking = null;
            string refusal = null;
            asking = new AgentSessionTracker(null, () => {
                var pipeThread = new Thread(() => refusal = Record.Exception(() => asking.CheckOnArrival())?.Message) { IsBackground = true };
                pipeThread.Start();
                Assert.True(pipeThread.Join(TimeSpan.FromSeconds(10)), "The prompt holds the tracker's lock.");
                return answer;
            });
            Assert.DoesNotContain(prompt, MessageOf(() => asking.CheckOnArrival()));

            asking.SetStartMode(AgentSessionStart.Auto, Now);

            Assert.Contains(prompt, refusal);
            if (answer)
                asking.CheckOnArrival();
            else
                Assert.DoesNotContain(prompt, MessageOf(() => asking.CheckOnArrival()));
        }

        /// <summary>Regression for #4517: the request stayed in the agent panel with nothing to click.</summary>
        [Theory]
        [Trait("Purpose", "Regression")]
        [InlineData(true)]
        [InlineData(false)]
        public void ARequestMadeDuringTheAutomaticStartPromptIsForgottenOnceAYesIsSettled(bool answer) {
            AgentSessionTracker asking = null;
            asking = new AgentSessionTracker(null, () => {
                Assert.True(asking.Request("Check the doors", Now));
                return answer;
            });

            asking.SetStartMode(AgentSessionStart.Auto, Now);
            asking.ForgetAnsweredRequest();

            Assert.Equal(answer ? JTokenType.Null : JTokenType.Object, asking.Describe()["pending_request"].Type);
        }

        [Fact]
        public void ARequestOutlivesAYesThatTheConfigTookBackDuringThePrompt() {
            tracker.Request("Check the doors", Now);

            tracker.SetStartMode(AgentSessionStart.Auto, Now);
            tracker.TightenStartModeToUser(Now);
            tracker.ForgetAnsweredRequest();

            Assert.Equal("Check the doors", tracker.Describe()["pending_request"].Value<string>("reason"));
        }

        [Fact]
        public void AnEarlierDeclineIsForgottenWhenSessionsStartAutomatically() {
            tracker.Request("Check the doors", Now);
            tracker.Decline(Now);

            tracker.SetStartMode(AgentSessionStart.Auto, Now);
            tracker.ForgetAnsweredRequest();

            Assert.Equal(JTokenType.Null, tracker.Describe()["declined_request"].Type);
        }

        [Fact]
        public void ARequestToResumeAPausedSessionOutlivesTheSwitchToAutoButNotTheSession() {
            tracker.Start(new[] { Tower }, Now);
            tracker.Pause();
            tracker.Request("Carry on", Now);

            tracker.SetStartMode(AgentSessionStart.Auto, Now);
            tracker.ForgetAnsweredRequest();
            Assert.Equal(JTokenType.Object, tracker.Describe()["pending_request"].Type);

            tracker.End(AgentSessionEndReasons.DocumentClosed, Now);
            Assert.Equal(JTokenType.Null, tracker.Describe()["pending_request"].Type);
        }

        [Fact]
        public void ARunIsRefusedBeforeTheUserIsAskedToLetSessionsStartAutomatically() {
            var asked = 0;
            var confirmed = new AgentSessionTracker(null, () => {
                asked++;
                return true;
            });
            confirmed.SetStartMode(AgentSessionStart.User, Now);

            using (confirmed.BeginRun())
                Assert.Equal("session_locked", CodeOf(() => confirmed.SetStartMode(AgentSessionStart.Auto, Now)));

            Assert.Equal(0, asked);
            Assert.Equal(AgentSessionStart.User, confirmed.StartMode);
        }

        [Fact]
        public void ARequestsReasonLosesControlAndFormatCharacters() {
            tracker.Request("  Renumber‮the doors\r\nin⁦Tower⁩  ", Now);

            Assert.Equal("Renumber the doors in Tower", tracker.Describe()["pending_request"].Value<string>("reason"));
        }

        [Fact]
        public void DisposingARunScopeTwiceCountsTheRunOnce() {
            var outer = tracker.BeginRun();
            var inner = tracker.BeginRun();
            inner.Dispose();
            inner.Dispose();

            Assert.Equal("session_locked", CodeOf(() => StartOnDocument()));
            outer.Dispose();
            StartOnDocument();
        }

        [Fact]
        public void WithoutASessionModelRequestsPassOnlyWhileSessionsStartAutomatically() {
            Assert.Equal("session_inactive", CodeOf(Arrive));
            Assert.Equal("session_inactive", CodeOf(() => Dequeue(_ => true, "Tower.rvt")));

            tracker.SetStartMode(AgentSessionStart.Auto, Now);

            Arrive();
            Dequeue(_ => throw new InvalidOperationException("No session, so no document to compare."), "Tower.rvt");
        }

        [Fact]
        public void ARequestThatNeedsNoSessionPassesWithoutOne() {
            tracker.CheckOnArrival(sessionNotNeeded: true);
            tracker.CheckOnDequeue(_ => throw new InvalidOperationException("No session."), null, sessionNotNeeded: true);
        }

        [Fact]
        public void ARequestThatNeedsNoSessionStillStopsAtAPause() {
            StartOnDocument();
            tracker.Pause();

            Assert.Equal("paused_by_user", CodeOf(() => tracker.CheckOnArrival(sessionNotNeeded: true)));
            Assert.Equal("paused_by_user", CodeOf(() => tracker.CheckOnDequeue(_ => true, null, sessionNotNeeded: true)));
        }

        [Fact]
        public void APausedSessionRefusesModelRequests() {
            StartOnDocument();
            tracker.Pause();

            Assert.Equal("paused_by_user", CodeOf(Arrive));
            Assert.Equal("paused_by_user", CodeOf(() => Dequeue(_ => true, "Tower.rvt")));
        }

        [Fact]
        public void AnActiveSessionPassesOnlyRequestsForItsDocuments() {
            tracker.Start(new[] { Tower, Annex }, Now);

            Dequeue(Is(annex), "Annex.rvt");
            var other = Assert.Throws<AgentException>(() => Dequeue(_ => false, "Site.rvt"));

            Assert.Equal("document_not_in_session", other.Code);
            Assert.Contains("covers 'Tower.rvt', 'Annex.rvt'", other.Message);
            Assert.Contains("'Site.rvt' isn't part of it", other.Message);
            Assert.Contains("add 'Site.rvt'", other.Message);
        }

        [Fact]
        public void ARequestThatNamesNoDocumentPassesAnActiveSession() {
            StartOnDocument();

            Dequeue(_ => throw new InvalidOperationException("A request that names no document compares nothing."), null);
        }

        [Fact]
        public void TheSessionContainsOnlyItsDocumentsUnlessItStartedAutomatically() {
            Assert.False(tracker.Contains(_ => true));
            StartOnDocument();
            Assert.True(tracker.Contains(Is(document)));
            Assert.False(tracker.Contains(Is(annex)));

            tracker.End(AgentSessionEndReasons.EndedInRevit, Now);
            StartAutomatically();
            Assert.True(tracker.Contains(_ => false));
        }

        [Fact]
        public void AnAutomaticSessionCoversEveryOpenDocumentAndPassesAnyOfThem() {
            Assert.True(StartAutomatically());

            var status = tracker.Describe();
            Assert.Equal("auto", status.Value<string>("start"));
            Assert.True(status.Value<bool>("automatic"));
            Assert.True(tracker.StartedAutomatically);
            Assert.Equal(new[] { "Tower.rvt", "Annex.rvt" }, Titles(status));
            Dequeue(_ => false, "Site.rvt");
        }

        [Fact]
        public void SessionsStartAutomaticallyOnlyWhenSetToAndNoneIsOpen() {
            Assert.False(tracker.StartAutomatically(new[] { Tower }, Now));
            Assert.Equal(AgentSessionState.Inactive, tracker.State);

            Assert.True(StartAutomatically());
            var id = tracker.SessionId;
            Assert.False(tracker.StartAutomatically(new[] { Tower }, Now));
            Assert.Equal(id, tracker.SessionId);
        }

        [Fact]
        public void AnAutomaticSessionStartsWithNoDocumentOpenAndEndsWithTheLastOneThatJoined() {
            tracker.SetStartMode(AgentSessionStart.Auto, Now);
            Assert.True(tracker.StartAutomatically(new AgentSessionDocument[0], Now));
            Dequeue(_ => false, null);

            Assert.True(tracker.AddDocument(Tower, byUser: false));
            Assert.NotNull(tracker.RemoveDocument(Is(document), AgentSessionEndReasons.DocumentClosed, Now));

            Assert.Equal(AgentSessionState.Inactive, tracker.State);
            Assert.Equal("document_closed", tracker.Describe()["last_ended"].Value<string>("reason"));
        }

        [Fact]
        public void APausedAutomaticSessionCanNotBeBypassedByStartingAnother() {
            StartAutomatically();
            tracker.Pause();

            Assert.False(tracker.StartAutomatically(new[] { Tower }, Now));
            Assert.Equal("session_locked", CodeOf(() => tracker.EndForAgent(Now)));
            Assert.Equal("session_locked", CodeOf(() => tracker.EndInRevit(Now)));
            Assert.Equal(AgentSessionState.Paused, tracker.State);
            Assert.Equal("paused_by_user", CodeOf(Arrive));
        }

        [Fact]
        public void WhileSessionsStartAutomaticallyOnlyTheHostEndsOne() {
            StartAutomatically();

            Assert.Contains("Pause it", MessageOf(() => tracker.EndInRevit(Now)));
            Assert.Equal(AgentSessionState.Active, tracker.State);
            Assert.True(tracker.End(AgentSessionEndReasons.HostStopped, Now));
        }

        [Fact]
        public void AnAgentCanEndASessionTheUserStarted() {
            Assert.False(tracker.EndForAgent(Now));
            StartOnDocument();

            Assert.True(tracker.EndForAgent(Now));
            Assert.Equal(AgentSessionEndReasons.EndedByClient, tracker.Describe()["last_ended"].Value<string>("reason"));
        }

        [Fact]
        public void AddingADocumentJoinsTheOpenSession() {
            StartOnDocument();

            Assert.True(tracker.AddDocument(Annex, byUser: true));

            Assert.Equal(new[] { "Tower.rvt", "Annex.rvt" }, Titles(tracker.Describe()));
            Dequeue(Is(annex), "Annex.rvt");
            Assert.False(tracker.AddDocument(Doc(new object(), "doc-2", "Annex copy.rvt"), byUser: true));
            Assert.Equal(2, tracker.Documents.Count);
        }

        [Fact]
        public void AddingADocumentWithoutASessionIsRefused() {
            Assert.Equal("session_inactive", CodeOf(() => tracker.AddDocument(Annex, byUser: false)));
        }

        [Fact]
        public void RemovingADocumentKeepsTheSessionUntilItsLastOne() {
            tracker.Start(new[] { Tower, Annex }, Now);

            var removed = tracker.RemoveDocument(Is(annex), AgentSessionEndReasons.DocumentClosed, Now);

            Assert.Equal("doc-2", removed.Key);
            Assert.Equal(AgentSessionState.Active, tracker.State);
            Assert.Equal(new[] { "Tower.rvt" }, Titles(tracker.Describe()));
            Assert.Null(tracker.RemoveDocument(Is(annex), AgentSessionEndReasons.DocumentClosed, Now));

            Assert.NotNull(tracker.RemoveDocument(Is(document), AgentSessionEndReasons.DocumentClosed, Now));
            Assert.Equal(AgentSessionState.Inactive, tracker.State);
            Assert.Equal(AgentSessionEndReasons.DocumentClosed, tracker.Describe()["last_ended"].Value<string>("reason"));
        }

        [Fact]
        public void ALateCloseNoticeCanNotEndANewerSession() {
            StartOnDocument();
            tracker.End(AgentSessionEndReasons.EndedInRevit, Now);
            tracker.Start(new[] { Annex }, Now);

            Assert.Null(tracker.RemoveDocument(Is(document), AgentSessionEndReasons.DocumentClosed, Now));
            Assert.Equal(AgentSessionState.Active, tracker.State);
        }

        [Fact]
        public void TheRefusalAfterTheLastDocumentClosedSaysSo() {
            StartOnDocument();
            tracker.RemoveDocument(Is(document), AgentSessionEndReasons.DocumentClosed, Now);

            var refused = Assert.Throws<AgentException>(Arrive);

            Assert.Equal("session_inactive", refused.Code);
            Assert.Contains("last document 'Tower.rvt' was closed", refused.Message);
            Assert.Contains("request_session", refused.Message);
        }

        [Fact]
        public void SavingADocumentUnderAnotherNameRetitlesIt() {
            tracker.Start(new[] { Tower, Annex }, Now);

            Assert.True(tracker.Retitle(Is(annex), "Annex v2.rvt"));

            Assert.Equal(new[] { "Tower.rvt", "Annex v2.rvt" }, Titles(tracker.Describe()));
            Assert.Contains("'Annex v2.rvt'", MessageOf(() => Dequeue(_ => false, "Site.rvt")));
            Assert.False(tracker.Retitle(Is(annex), "Annex v2.rvt"));
            Assert.False(tracker.Retitle(Is(annex), null));
            Assert.False(tracker.Retitle(_ => false, "Site.rvt"));
        }

        [Fact]
        public void ADocumentARunOpenedJoinsTheSessionAsTheAgents() {
            StartOnDocument();

            Assert.True(tracker.AdoptOpenedDocument(Annex));

            var documents = tracker.Describe()["documents"];
            Assert.False(documents[0].Value<bool>("opened_by_agent"));
            Assert.Equal("doc-2", documents[1].Value<string>("key"));
            Assert.True(documents[1].Value<bool>("opened_by_agent"));
            Dequeue(Is(annex), "Annex.rvt");
        }

        [Fact]
        public void AdoptingADocumentAlreadyInTheSessionMarksIt() {
            StartAutomatically();

            Assert.True(tracker.AdoptOpenedDocument(Annex));

            Assert.Equal(new[] { "Tower.rvt", "Annex.rvt" }, Titles(tracker.Describe()));
            Assert.True(tracker.Documents.Single(entry => entry.Key == "doc-2").OpenedByAgent);
        }

        [Fact]
        public void NothingIsAdoptedWithoutASession() {
            Assert.False(tracker.AdoptOpenedDocument(Annex));
            Assert.Empty(tracker.Documents);
        }

        [Fact]
        public void EndingASessionReleasesTheDocumentsAgentsOpenedOnce() {
            var released = new List<string>();
            tracker.EndedWithOpenedDocuments += documents => released.AddRange(documents.Select(entry => entry.Title));
            StartOnDocument();
            tracker.AdoptOpenedDocument(Annex);

            tracker.EndInRevit(Now);
            tracker.EndInRevit(Now);

            Assert.Equal(new[] { "Annex.rvt" }, released);
        }

        [Fact]
        public void AnAgentsDocumentShownToTheUserIsNotReleasedWhenTheSessionEnds() {
            var released = new List<string>();
            tracker.EndedWithOpenedDocuments += documents => released.AddRange(documents.Select(entry => entry.Title));
            StartOnDocument();
            tracker.AdoptOpenedDocument(Annex);

            Assert.True(tracker.KeepOpen("doc-2"));
            Assert.False(tracker.KeepOpen("doc-2"));
            Assert.Equal(new[] { "Tower.rvt", "Annex.rvt" }, Titles(tracker.Describe()));
            tracker.EndInRevit(Now);

            Assert.Empty(released);
        }

        [Fact]
        public void AnAgentsDocumentKeepsTheSessionGoingAfterTheUsersLastOneCloses() {
            var released = new List<string>();
            tracker.EndedWithOpenedDocuments += documents => released.AddRange(documents.Select(entry => entry.Title));
            StartOnDocument();
            tracker.AdoptOpenedDocument(Annex);

            tracker.RemoveDocument(Is(document), AgentSessionEndReasons.DocumentClosed, Now);
            Assert.Equal(AgentSessionState.Active, tracker.State);
            Assert.Empty(released);

            tracker.RemoveDocument(Is(annex), AgentSessionEndReasons.DocumentClosed, Now);
            Assert.Equal(AgentSessionState.Inactive, tracker.State);
            Assert.Equal(new[] { "Annex.rvt" }, released);
        }

        [Fact]
        public void ASessionWithoutAgentDocumentsReleasesNothing() {
            var raised = 0;
            tracker.EndedWithOpenedDocuments += _ => raised++;
            StartOnDocument();

            tracker.EndInRevit(Now);

            Assert.Equal(0, raised);
        }

        [Fact]
        public void TheUserCanTakeOutADocumentButNotTheLastOne() {
            tracker.Start(new[] { Tower, Annex }, Now);

            Assert.Equal("Annex.rvt", tracker.RemoveDocumentByUser("doc-2").Title);
            Assert.Equal(new[] { "Tower.rvt" }, Titles(tracker.Describe()));
            Assert.Equal("last_document", CodeOf(() => tracker.RemoveDocumentByUser("doc-1")));
            Assert.Equal(AgentSessionState.Active, tracker.State);
        }

        [Fact]
        public void AKeyTheSessionDoesNotHaveTakesNothingOut() {
            tracker.Start(new[] { Tower, Annex }, Now);

            Assert.Null(tracker.RemoveDocumentByUser("doc-9"));
            Assert.Equal(2, tracker.Documents.Count);
        }

        [Fact]
        public void TakingOutIsRefusedWithoutASessionInAnAutomaticOneAndDuringARun() {
            Assert.Equal("session_inactive", CodeOf(() => tracker.RemoveDocumentByUser("doc-2")));

            tracker.Start(new[] { Tower, Annex }, Now);
            using (tracker.BeginRun())
                Assert.Equal("session_locked", CodeOf(() => tracker.RemoveDocumentByUser("doc-2")));
            tracker.EndInRevit(Now);

            StartAutomatically();
            Assert.Equal("session_locked", CodeOf(() => tracker.RemoveDocumentByUser("doc-2")));
        }

        [Fact]
        public void ADocumentAnAgentOpenedClosesInsteadOfBeingTakenOut() {
            StartOnDocument();
            tracker.AdoptOpenedDocument(Annex);

            Assert.Equal("opened_by_agent", CodeOf(() => tracker.RemoveDocumentByUser("doc-2")));
            Assert.Equal(2, tracker.Documents.Count);
        }

        [Fact]
        public void RetitlingKeepsTheAgentsMark() {
            StartOnDocument();
            tracker.AdoptOpenedDocument(Annex);

            tracker.Retitle(Is(annex), "Annex v2.rvt");

            Assert.True(tracker.Documents.Single(entry => entry.Key == "doc-2").OpenedByAgent);
        }

        [Fact]
        public void RetitlingWithoutASessionDoesNothing() {
            Assert.False(tracker.Retitle(_ => true, "Annex.rvt"));
        }

        [Fact]
        public void ARequestIsRecordedUntilASessionStarts() {
            Assert.True(tracker.Request("  Renumber the doors on Level 2  ", Now));

            var pending = tracker.Describe()["pending_request"];
            Assert.Equal("Renumber the doors on Level 2", pending.Value<string>("reason"));
            Assert.Equal(Now.ToString("o"), pending.Value<string>("requested"));

            StartOnDocument();
            Assert.True(IsNull(tracker.Describe()["pending_request"]));
            Assert.False(tracker.Request("Again", Now));
        }

        [Fact]
        public void NothingIsRequestedWhileTheNextRequestWouldStartASession() {
            tracker.SetStartMode(AgentSessionStart.Auto, Now);

            Assert.False(tracker.Request("Renumber the doors", Now));
            Assert.True(IsNull(tracker.Describe()["pending_request"]));
        }

        [Fact]
        public void ARequestWhilePausedIsClearedByResuming() {
            StartOnDocument();
            tracker.Pause();

            Assert.True(tracker.Request("   ", Now));
            Assert.True(IsNull(tracker.Describe()["pending_request"]["reason"]));
            tracker.Resume();
            Assert.True(IsNull(tracker.Describe()["pending_request"]));
        }

        [Fact]
        public void ARequestReasonOverTheLimitIsRefused() {
            var reason = new string('x', AgentSessionTracker.MaxReasonLength + 1);

            Assert.Equal("invalid_params", CodeOf(() => tracker.Request(reason, Now)));
            Assert.True(tracker.Request(new string('x', AgentSessionTracker.MaxReasonLength), Now));
        }

        [Fact]
        public void ADeclinedRequestTellsTheAgentTheUserSaidNo() {
            tracker.Request("Renumber the doors", Now);

            Assert.True(tracker.Decline(Now));

            var status = tracker.Describe();
            Assert.True(IsNull(status["pending_request"]));
            Assert.Equal("Renumber the doors", status["declined_request"].Value<string>("reason"));
            var refused = Assert.Throws<AgentException>(Arrive);
            Assert.Equal("session_inactive", refused.Code);
            Assert.Contains("declined", refused.Message);
            Assert.False(tracker.Decline(Now));
        }

        [Fact]
        public void ANewRequestOrSessionClearsTheDecline() {
            tracker.Request("First", Now);
            tracker.Decline(Now);
            tracker.Request("Second", Now);
            Assert.True(IsNull(tracker.Describe()["declined_request"]));

            tracker.Decline(Now);
            StartOnDocument();
            Assert.True(IsNull(tracker.Describe()["declined_request"]));
        }

        [Fact]
        public void ResumingClearsADeclineTheUserMadeWhileTheSessionWasPaused() {
            StartOnDocument();
            tracker.Pause();
            tracker.Request("Carry on with the doors", Now);
            tracker.Decline(Now);

            tracker.Resume();

            Assert.True(IsNull(tracker.Describe()["declined_request"]));
            tracker.EndInRevit(Now);
            Assert.DoesNotContain("declined", MessageOf(Arrive));
        }

        [Fact]
        public void ChangedIsRaisedForEveryChangeAndNotForNoOps() {
            var raised = 0;
            tracker.Changed += () => raised++;

            tracker.SetStartMode(AgentSessionStart.User, Now);
            tracker.End(AgentSessionEndReasons.EndedInRevit, Now);
            tracker.Decline(Now);
            Assert.Null(tracker.RemoveDocument(_ => true, AgentSessionEndReasons.DocumentClosed, Now));
            Assert.Equal(0, raised);

            StartOnDocument();
            tracker.AddDocument(Annex, byUser: true);
            tracker.AddDocument(Annex, byUser: true);
            tracker.Retitle(Is(annex), "Annex v2.rvt");
            tracker.RemoveDocument(Is(annex), AgentSessionEndReasons.DocumentClosed, Now);
            tracker.Pause();
            tracker.Resume();
            tracker.End(AgentSessionEndReasons.HostStopped, Now);
            tracker.Request(null, Now);
            tracker.Decline(Now);
            tracker.SetStartMode(AgentSessionStart.Auto, Now);
            Assert.Equal(10, raised);
        }

        [Fact]
        public void APauseAnAgentAskedForIsReportedAsTheAgents() {
            StartOnDocument();

            tracker.PauseForAgent();

            var refused = Assert.Throws<AgentException>(Arrive);
            Assert.Equal("paused_by_agent", refused.Code);
            Assert.Contains("an agent paused it", refused.Message);
            Assert.Equal(AgentSessionPauseCauses.Agent, tracker.Describe().Value<string>("paused_cause"));
            tracker.Resume();
            Arrive();
            Assert.Equal("session_inactive", CodeOf(new AgentSessionTracker().PauseForAgent));
        }

        [Fact]
        public void APauseByRunCodeIsTheAgentsAndOneOutsideARunIsTheUsers() {
            StartOnDocument();

            using (tracker.BeginRun())
            using (tracker.BeginScript())
                tracker.Pause();

            var refused = Assert.Throws<AgentException>(Arrive);
            Assert.Equal("paused_by_agent", refused.Code);
            Assert.Contains("code in an agent run", refused.Message);
            tracker.Resume();
            tracker.Pause();
            Assert.Equal("paused_by_user", CodeOf(Arrive));
        }

        /// <summary>Regression for #4643: a pause during a run's prompt was reported as the agent's.</summary>
        [Fact]
        [Trait("Purpose", "Regression")]
        public void APauseDuringARunsPromptIsTheUsersAndTheRunStillLocksTheSession() {
            StartOnDocument();

            using (tracker.BeginRun()) {
                tracker.BeginScript().Dispose();
                tracker.Pause();
                Assert.Equal("session_locked", CodeOf(() => tracker.Resume()));
            }

            Assert.Equal("paused_by_user", CodeOf(Arrive));
        }

        [Fact]
        public void APauseKeepsWhoseItWasWhenAnotherPauseFollows() {
            StartOnDocument();
            tracker.Pause();
            tracker.PauseForAgent();
            Assert.Equal("paused_by_user", CodeOf(Arrive));

            tracker.Resume();
            tracker.PauseByHost(AgentSessionPauseCauses.PanelHidden, "the agent panel in Revit was closed or hidden.");
            tracker.PauseForAgent();
            Assert.Equal("paused_by_host", CodeOf(Arrive));

            tracker.Resume();
            tracker.PauseForAgent();
            Assert.False(tracker.PauseByHost(AgentSessionPauseCauses.PanelHidden, "the agent panel in Revit was closed or hidden."));
            Assert.Equal("paused_by_agent", CodeOf(Arrive));
        }

        [Fact]
        public void AHostPauseRefusesWithItsOwnCodeAndReasonUntilTheUserResumes() {
            StartOnDocument();

            Assert.True(tracker.PauseByHost(AgentSessionPauseCauses.OtherDocument, "the last run changed another open document ('Annex.rvt')."));

            var refused = Assert.Throws<AgentException>(Arrive);
            Assert.Equal("paused_by_host", refused.Code);
            Assert.Contains("'Annex.rvt'", refused.Message);
            Assert.Contains("only they can resume", refused.Message);
            Assert.Contains("Annex.rvt", tracker.Describe().Value<string>("paused_reason"));
            Assert.Equal("other_document", tracker.Describe().Value<string>("paused_cause"));

            tracker.Resume();
            Arrive();
            Assert.Null(tracker.Describe().Value<string>("paused_reason"));
            Assert.Null(tracker.Describe().Value<string>("paused_cause"));
        }

        [Fact]
        public void PausingAgainKeepsTheHostsReason() {
            StartOnDocument();
            tracker.PauseByHost(AgentSessionPauseCauses.OtherDocument, "of something.");
            var raised = 0;
            tracker.Changed += () => raised++;

            tracker.Pause();

            Assert.Equal("paused_by_host", CodeOf(Arrive));
            Assert.Equal(0, raised);
        }

        [Fact]
        public void TheFirstHostPauseKeepsItsReasonAndReplacesAUserPause() {
            StartOnDocument();
            tracker.Pause();

            Assert.True(tracker.PauseByHost(AgentSessionPauseCauses.OtherDocument, "the run changed 'Annex.rvt'."));
            Assert.False(tracker.PauseByHost(AgentSessionPauseCauses.PanelHidden, "the panel was hidden."));

            Assert.Equal("paused_by_host", CodeOf(Arrive));
            Assert.Equal("other_document", tracker.Describe().Value<string>("paused_cause"));
        }

        [Fact]
        public void AHostPauseWithoutASessionDoesNothing() {
            Assert.False(tracker.PauseByHost(AgentSessionPauseCauses.PanelHidden, "of something."));
            Assert.Equal(AgentSessionState.Inactive, tracker.State);
        }

        [Fact]
        public void RunsTheConfigPolicyAllowsPassThePermissionCheck() {
            AgentPermissions.CheckRun(AgentRunMode.Modify, AgentPolicy.Ask);
            AgentPermissions.CheckRun(AgentRunMode.Modify, AgentPolicy.Auto);
            AgentPermissions.CheckRun(AgentRunMode.Query, AgentPolicy.ReadOnly);
            AgentPermissions.CheckRun(AgentRunMode.DryRun, AgentPolicy.ReadOnly);
        }

        [Fact]
        public void AModifyRunUnderReadOnlyFailsThePermissionCheck() {
            Assert.Equal("policy_readonly", CodeOf(() => AgentPermissions.CheckRun(AgentRunMode.Modify, AgentPolicy.ReadOnly)));
            Assert.DoesNotContain("administrator", MessageOf(() => AgentPermissions.CheckRun(AgentRunMode.Modify, AgentPolicy.ReadOnly)));
        }

        [Fact]
        public void AReadOnlyCeilingFromTheAdministratorIsNamedInTheRefusal() {
            var message = MessageOf(() => AgentPermissions.CheckRun(AgentRunMode.Modify, AgentPolicy.ReadOnly, readOnlySetByAdministrator: true));

            Assert.Contains("(set by your administrator)", message);
        }

        [Fact]
        public void DocumentCreationNeedsNoSessionOnlyUnderAsk() {
            foreach (var kind in new[] { "create_project", "create_family", "open_document" }) {
                Assert.True(AgentPermissions.OpensDocuments(kind));
                Assert.True(AgentPermissions.NeedsNoSession(kind, AgentPolicy.Ask));
                Assert.False(AgentPermissions.NeedsNoSession(kind, AgentPolicy.Auto));
                Assert.False(AgentPermissions.NeedsNoSession(kind, AgentPolicy.ReadOnly));
            }
            foreach (var kind in new[] { "run", "context", "capture", "inspect", "show" }) {
                Assert.False(AgentPermissions.OpensDocuments(kind));
                Assert.False(AgentPermissions.NeedsNoSession(kind, AgentPolicy.Ask));
            }
        }

        [Fact]
        public void ADocumentRequestWhosePolicyPromptWasAnsweredNeedsNoSession() {
            foreach (var policy in new[] { AgentPolicy.ReadOnly, AgentPolicy.Ask, AgentPolicy.Auto })
                Assert.True(AgentPermissions.NeedsNoSession("open_document", policy, policyPromptAnswered: true));
            Assert.False(AgentPermissions.NeedsNoSession("run", AgentPolicy.Auto, policyPromptAnswered: true));
        }

        [Fact]
        public void AutoAsksAboutADocumentThatNoSessionCovers() {
            Assert.Equal(AgentPolicy.Ask, AgentPermissions.ForDocumentRequest(AgentPolicy.Auto, sessionIsOpen: false));
            Assert.Equal(AgentPolicy.Auto, AgentPermissions.ForDocumentRequest(AgentPolicy.Auto, sessionIsOpen: true));
            Assert.Equal(AgentPolicy.Ask, AgentPermissions.ForDocumentRequest(AgentPolicy.Ask, sessionIsOpen: true));
            Assert.Equal(AgentPolicy.ReadOnly, AgentPermissions.ForDocumentRequest(AgentPolicy.ReadOnly, sessionIsOpen: false));
        }

        [Fact]
        public void CreatingAProjectIsOnlyRefusedUnderReadOnly() {
            AgentPermissions.CheckDocumentOperation(AgentPolicy.Ask, "creating a project");
            AgentPermissions.CheckDocumentOperation(AgentPolicy.Auto, "creating a project");
            Assert.Equal("policy_readonly", CodeOf(() => AgentPermissions.CheckDocumentOperation(AgentPolicy.ReadOnly, "creating a project")));
            Assert.Contains("creating a project is disabled", MessageOf(() => AgentPermissions.CheckDocumentOperation(AgentPolicy.ReadOnly, "creating a project")));
            Assert.Contains("(set by your administrator)", MessageOf(() => AgentPermissions.CheckDocumentOperation(AgentPolicy.ReadOnly, "creating a project", readOnlySetByAdministrator: true)));
        }
    }
}
