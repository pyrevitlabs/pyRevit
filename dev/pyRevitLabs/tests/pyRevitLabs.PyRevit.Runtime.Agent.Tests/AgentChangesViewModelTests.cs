using System;
using System.Collections.Generic;
using System.Linq;
using PyRevitLabs.PyRevit.Runtime.Agent;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    public sealed class AgentChangesViewModelTests {
        private static readonly DateTime Saved = new DateTime(2026, 10, 5, 14, 2, 0, DateTimeKind.Utc);

        private static readonly Dictionary<string, string> Strings = new Dictionary<string, string> {
            ["AgentPanel.Changes.Since.Saved"] = "since save",
            ["AgentPanel.Changes.Counts"] = "{0}+ {1}~ {2}- {3}",
            ["AgentPanel.Changes.None.All"] = "none {0}",
            ["AgentPanel.Changes.None.Agent"] = "agent none {0}",
            ["AgentPanel.Changes.AgentNothing"] = "not the agent",
            ["AgentPanel.Changes.Group.Header"] = "{0} ({1})",
            ["AgentPanel.Changes.More"] = "and {0} more",
            ["AgentPanel.Changes.By.Agent"] = "agent",
            ["AgentPanel.Changes.By.User"] = "you",
        };

        private readonly List<(string, long)> opened = new List<(string, long)>();
        private readonly AgentChangesViewModel changes;

        public AgentChangesViewModelTests() {
            changes = new AgentChangesViewModel(
                key => Strings.TryGetValue(key, out var value) ? value : null, (key, id) => opened.Add((key, id)));
        }

        private static AgentChangedElement Element(
            long id, AgentElementKind kind = AgentElementKind.Element, string category = "Walls",
            AgentChangeStatus status = AgentChangeStatus.Added, AgentChangeSource source = AgentChangeSource.User,
            bool isSideEffect = false) {
            return new AgentChangedElement(
                id, status, source, isSideEffect, new AgentElementInfo(kind, category, "Element " + id));
        }

        private static AgentDocumentChanges Document(params AgentChangedElement[] elements) {
            return new AgentDocumentChanges("doc", "Tower.rvt", AgentBaselineCause.Saved, Saved, elements);
        }

        private AgentChangeDocumentViewModel Show(params AgentChangedElement[] elements) {
            changes.Update(new[] { Document(elements) });
            return changes.Documents.Single();
        }

        [Fact]
        public void ElementsAreGroupedByKindThenCategoryWithSideEffectsLastAndCollapsed() {
            var document = Show(
                Element(1, isSideEffect: true, status: AgentChangeStatus.Modified),
                Element(2, category: null),
                Element(3),
                Element(4, AgentElementKind.FamilyOrType),
                Element(5, AgentElementKind.Schedule),
                Element(6, AgentElementKind.Sheet),
                Element(7, AgentElementKind.View, status: AgentChangeStatus.Deleted));

            Assert.Equal(
                new[] {
                    "AgentPanel.Changes.Group.Views (1)", "AgentPanel.Changes.Group.Sheets (1)",
                    "AgentPanel.Changes.Group.Schedules (1)", "AgentPanel.Changes.Group.FamiliesAndTypes (1)",
                    "Walls (1)", "AgentPanel.Changes.Group.Other (1)", "AgentPanel.Changes.Group.SideEffects (1)",
                },
                document.Groups.Select(group => group.Header));
            Assert.Equal("5+ 0~ 1- since save", document.Summary);
            Assert.False(document.Groups.Last().IsExpanded);
            Assert.All(document.Groups.Take(6), group => Assert.True(group.IsExpanded));
        }

        [Fact]
        public void TheSourceFilterKeepsWhatThatSourceTouched() {
            Show(
                Element(1, source: AgentChangeSource.Agent),
                Element(2, source: AgentChangeSource.User),
                Element(3, source: AgentChangeSource.Agent | AgentChangeSource.User));

            changes.IsAgentShown = true;

            Assert.Equal(
                new[] { "doc.1", "doc.3" },
                changes.Documents.Single().Groups.SelectMany(group => group.Rows).Select(row => row.AutomationKey));
        }

        [Fact]
        public void ADocumentOnlyTheUserChangedSaysTheAgentChangedNothing() {
            var document = Show(Element(1));
            Assert.Equal("not the agent", document.Note);

            changes.IsAgentShown = true;

            Assert.Equal("agent none since save", changes.Documents.Single().Summary);
            Assert.Null(changes.Documents.Single().Note);
        }

        [Fact]
        public void AGroupShowsItsFirstRowsAndCountsTheRest() {
            var group = Show(Enumerable.Range(1, AgentChangesViewModel.MaxRows + 2).Select(id => Element(id)).ToArray())
                .Groups.Single();

            Assert.Equal(AgentChangesViewModel.MaxRows, group.Rows.Count);
            Assert.Equal("and 2 more", group.MoreText);
        }

        [Fact]
        public void AGroupStaysCollapsedWhenItsDocumentChanges() {
            Show(Element(1)).Groups.Single().ToggleCommand.Execute(null);

            var group = Show(Element(1), Element(2)).Groups.Single();

            Assert.False(group.IsExpanded);
        }

        [Fact]
        public void ClickingARowOpensItsElementUnlessItWasDeleted() {
            var rows = Show(Element(1), Element(2, status: AgentChangeStatus.Deleted)).Groups.Single().Rows;

            rows[0].OpenCommand.Execute(null);

            Assert.Equal(new[] { ("doc", 1L) }, opened);
            Assert.True(rows[0].CanOpen);
            Assert.False(rows[1].CanOpen);
        }
    }
}
