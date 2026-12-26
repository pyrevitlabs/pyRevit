using System;
using System.Collections.Generic;
using System.Linq;
using PyRevitLabs.PyRevit.Runtime.Agent;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    public sealed class AgentChangeLedgerTests {
        private const string Key = "doc";
        private const long HighestId = 100;

        private static readonly DateTime Joined = new DateTime(2026, 10, 5, 14, 2, 0, DateTimeKind.Utc);
        private static readonly long[] None = new long[0];

        private readonly AgentChangeLedger ledger = new AgentChangeLedger();

        public AgentChangeLedgerTests() {
            ledger.Track(Key, "Tower.rvt", Joined, HighestId);
        }

        private void Known(params long[] ids) {
            foreach (var id in ids)
                ledger.Describe(Key, id, new AgentElementInfo(AgentElementKind.Element, "Walls", "Wall " + id));
        }

        private static AgentChangePart Part(long[] added = null, long[] modified = null, long[] deleted = null) {
            return new AgentChangePart(added ?? None, modified ?? None, deleted ?? None);
        }

        private void User(string name, AgentChangePart part) {
            ledger.Record(Key, AgentChangeSource.User, name, part);
        }

        private IReadOnlyList<AgentChangedElement> Elements() {
            return ledger.Snapshot().Single().Elements;
        }

        private IEnumerable<(long, AgentChangeStatus)> Changes() {
            return Elements().Select(element => (element.Id, element.Status)).ToList();
        }

        private IEnumerable<long> SideEffects() {
            return Elements().Where(element => element.IsSideEffect).Select(element => element.Id).ToList();
        }

        [Fact]
        public void AnElementAddedAndThenDeletedIsNotListed() {
            Known(101);
            User("Wall", Part(added: new[] { 101L }));
            User("Delete", Part(deleted: new[] { 101L }));

            Assert.Empty(Elements());
        }

        [Fact]
        public void AnElementModifiedAndThenDeletedIsListedAsDeleted() {
            Known(5);
            User("Move", Part(modified: new[] { 5L }));
            User("Delete", Part(deleted: new[] { 5L }));

            Assert.Equal(new[] { (5L, AgentChangeStatus.Deleted) }, Changes());
        }

        [Fact]
        public void AnUnlistedElementCreatedAfterTheBaselineIsLeftOutWhenDeleted() {
            User("Purge", Part(deleted: new[] { HighestId + 1 }));

            Assert.Empty(Elements());
        }

        [Fact]
        public void AnElementBothTheAgentAndTheUserChangedCarriesBoth() {
            Known(5);
            ledger.Record(Key, AgentChangeSource.Agent, "Agent: Move", Part(modified: new[] { 5L }));
            User("Move", Part(modified: new[] { 5L }));

            Assert.Equal(AgentChangeSource.Agent | AgentChangeSource.User, Elements().Single().Sources);
        }

        [Fact]
        public void WhoChangedAnElementOnPurposeWinsOverWhoCausedASideEffect() {
            Known(5, 101);
            ledger.Record(Key, AgentChangeSource.Agent, "Agent: Wall", Part(added: new[] { 101L }, modified: new[] { 5L }));
            User("Comment", Part(modified: new[] { 5L }));

            var element = Elements().Single(changed => changed.Id == 5);

            Assert.Equal((AgentChangeSource.User, false), (element.Sources, element.IsSideEffect));
        }

        [Fact]
        public void UndoTakesTheNamedStepBackOutAndRedoRestoresIt() {
            Known(101, 102);
            User("Wall", Part(added: new[] { 101L }));
            ledger.CloseBatch();
            User("Column", Part(added: new[] { 102L }));

            ledger.Undo(Key, new[] { "Column" }, Part(deleted: new[] { 102L }));
            Assert.Equal(new[] { (101L, AgentChangeStatus.Added) }, Changes());

            ledger.Redo(Key, new[] { "Column" }, Part(added: new[] { 102L }));
            Assert.Equal(new[] { (101L, AgentChangeStatus.Added), (102L, AgentChangeStatus.Added) }, Changes());
        }

        [Fact]
        public void UndoingATransactionGroupTakesBackItsStepsAndNoEarlierOnes() {
            Known(101, 102, 103);
            User("Column", Part(added: new[] { 103L }));
            ledger.CloseBatch();
            User("First wall", Part(added: new[] { 101L }));
            User("Second wall", Part(added: new[] { 102L }));
            ledger.CloseBatch();

            ledger.Undo(Key, new[] { "Two walls" }, Part(deleted: new[] { 101L, 102L }));
            Assert.Equal(new[] { (103L, AgentChangeStatus.Added) }, Changes());

            ledger.Redo(Key, new[] { "Two walls" }, Part(added: new[] { 101L, 102L }));
            Assert.Equal(3, Elements().Count);
        }

        [Fact]
        public void UndoPastTheBaselineIsAChangeThatRedoCancels() {
            Known(5);

            ledger.Undo(Key, new[] { "Move" }, Part(modified: new[] { 5L }));
            Assert.Equal(new[] { (5L, AgentChangeStatus.Modified) }, Changes());

            ledger.Redo(Key, new[] { "Move" }, Part(modified: new[] { 5L }));
            Assert.Empty(Elements());
        }

        [Fact]
        public void ASecondUndoPastTheBaselineKeepsTheFirstOneListed() {
            Known(5);

            ledger.Undo(Key, new[] { "Move" }, Part(modified: new[] { 5L }));
            ledger.Undo(Key, new[] { "Move" }, Part(modified: new[] { 5L }));

            Assert.Equal(new[] { (5L, AgentChangeStatus.Modified) }, Changes());
        }

        [Fact]
        public void RedoingAcrossTheBaselineFollowsTheUndoOrderNotTheName() {
            Known(5, 6);
            ledger.Reset(Key, "Tower.rvt", AgentBaselineCause.Saved, Joined, HighestId);
            User("Move", Part(modified: new[] { 6L }));
            ledger.Undo(Key, new[] { "Move" }, Part(modified: new[] { 6L }));
            ledger.Undo(Key, new[] { "Move" }, Part(modified: new[] { 5L }));

            ledger.Redo(Key, new[] { "Move" }, Part(modified: new[] { 5L }));
            Assert.Empty(Elements());

            ledger.Redo(Key, new[] { "Move" }, Part(modified: new[] { 6L }));
            Assert.Equal(new[] { (6L, AgentChangeStatus.Modified) }, Changes());
        }

        [Fact]
        public void WhatAKeptRunRolledBackItselfIsNotListed() {
            Known(5, 6);

            ledger.Record(
                Key, AgentChangeSource.Agent, "Agent: Move",
                Named("Tried", modified: new[] { 5L }),
                new AgentChangePart(None, new[] { 5L }, None, new[] { "Tried" }, isRollback: true),
                Named("Move", modified: new[] { 6L }));

            Assert.Equal(new[] { (6L, AgentChangeStatus.Modified) }, Changes());
        }

        [Fact]
        public void ARollbackThatNamesNoRecordedTransactionStillCancelsWhatItRemoved() {
            Known(101);

            ledger.Record(
                Key, AgentChangeSource.Agent, "Agent: Wall",
                Named("Wall", added: new[] { 101L }),
                new AgentChangePart(None, None, new[] { 101L }, new[] { "Group" }, isRollback: true));

            Assert.Empty(Elements());
        }

        private static AgentChangePart Named(string name, long[] added = null, long[] modified = null) {
            return new AgentChangePart(added ?? None, modified ?? None, None, new[] { name });
        }

        [Fact]
        public void UndoingOneNamedStepLeavesAnEarlierStepOfTheSameBatch() {
            Known(101, 5);
            User("Wall", Part(added: new[] { 101L }));
            User("Delete", Part(deleted: new[] { 101L }));

            ledger.Undo(Key, new[] { "Delete" }, Part(added: new[] { 101L }));

            Assert.Equal(new[] { (101L, AgentChangeStatus.Added) }, Changes());
        }

        [Fact]
        public void RollingBackATransactionGroupTakesItsNamedStepsOut() {
            Known(101, 102);
            User("Kept", Part(added: new[] { 101L }));
            User("Dropped", Part(added: new[] { 102L }));

            ledger.RollBack(Key, new[] { "Dropped" });

            Assert.Equal(new[] { (101L, AgentChangeStatus.Added) }, Changes());
        }

        [Fact]
        public void WhatRevitModifiesWhileElementsAreAddedIsASideEffect() {
            Known(5, 101);

            User("Wall", Part(added: new[] { 101L }, modified: new[] { 5L }));

            Assert.Equal(new[] { 5L }, SideEffects());
        }

        [Fact]
        public void ARegeneratedElementIsASideEffectOnlyWhenSomethingElseWasModified() {
            Known(5);
            ledger.Describe(Key, 6, new AgentElementInfo(AgentElementKind.Element, "Rooms", "Office", isRegenerated: true));

            User("Rename room", Part(modified: new[] { 6L }));
            Assert.Empty(SideEffects());

            ledger.Reset(Key, "Tower.rvt", AgentBaselineCause.Saved, Joined, HighestId);
            User("Move wall", Part(modified: new[] { 5L, 6L }));
            Assert.Equal(new[] { 6L }, SideEffects());
        }

        [Fact]
        public void AnUncategorizedElementChangedWithOthersIsASideEffect() {
            Known(101);
            ledger.Describe(Key, 102, new AgentElementInfo(AgentElementKind.Element, null, "Sketch plane"));

            User("Wall", Part(added: new[] { 101L, 102L }));

            Assert.Equal(new[] { 102L }, SideEffects());
        }

        [Fact]
        public void ANeverReadElementDeletedWithOthersIsASideEffect() {
            Known(5);

            User("Delete", Part(deleted: new[] { 5L, 6L }));

            Assert.Equal(new[] { 6L }, SideEffects());
        }

        [Fact]
        public void ADeletedElementKeepsWhatWasReadWhileItExisted() {
            Known(5);
            User("Delete", Part(deleted: new[] { 5L }));

            Assert.Equal("Wall 5", Elements().Single().Info.Name);
        }

        [Fact]
        public void SavingEmptiesTheListAndTakesTheNewTitle() {
            Known(101);
            User("Wall", Part(added: new[] { 101L }));

            ledger.Reset(Key, "Tower 2.rvt", AgentBaselineCause.Saved, Joined.AddMinutes(1), 101);

            var document = ledger.Snapshot().Single();
            Assert.Empty(document.Elements);
            Assert.Equal(("Tower 2.rvt", AgentBaselineCause.Saved), (document.Title, document.Cause));
        }

        [Fact]
        public void DescribingAnElementAfterItWasListedUpdatesTheSnapshot() {
            Known(101);
            User("Wall", Part(added: new[] { 101L }));
            Known(101);
            User("Column", Part(added: new[] { 102L }));
            var unnamed = ledger.Snapshot().Single();

            Known(102);

            Assert.Null(unnamed.Elements.Last().Info);
            Assert.Equal("Wall 102", Elements().Last().Info.Name);
        }

        [Fact]
        public void TheSnapshotOfAnUnchangedDocumentIsTheSameInstance() {
            var first = ledger.Snapshot().Single();

            Assert.Same(first, ledger.Snapshot().Single());

            Known(101);
            User("Wall", Part(added: new[] { 101L }));
            Assert.NotSame(first, ledger.Snapshot().Single());
        }
    }
}
