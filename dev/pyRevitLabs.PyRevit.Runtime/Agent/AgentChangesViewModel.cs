using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows.Input;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>
    /// One changed element in the changes list. Clicking it shows it in Revit, unless it was
    /// deleted.
    /// </summary>
    internal sealed class AgentChangeRowViewModel {
        public AgentChangeRowViewModel(
            string documentKey, AgentChangedElement element, bool showCategory, AgentLogText text, Action<string, long> open) {
            var info = element.Info;
            AutomationKey = documentKey + "." + element.Id;
            StatusKind = element.Status.ToString().ToLowerInvariant();
            Marker = text.Text("AgentPanel.Changes.Status." + element.Status);
            StatusName = text.Text("AgentPanel.Changes.StatusName." + element.Status);
            Name = string.IsNullOrEmpty(info?.Name) ? text.Format("AgentPanel.Changes.Unnamed", element.Id) : info.Name;
            var source = element.Sources == (AgentChangeSource.Agent | AgentChangeSource.User) ? "Both" : element.Sources.ToString();
            Detail = string.Join(" · ", new[] {
                showCategory ? info?.Category : null,
                info?.TypeName,
                info?.LevelName,
                text.Text("AgentPanel.Changes.By." + source),
            }.Where(part => !string.IsNullOrEmpty(part)));
            CanOpen = element.Status != AgentChangeStatus.Deleted;
            OpenCommand = new AgentPanelCommand(() => open(documentKey, element.Id));
        }

        /// <summary>Tells the row apart from every other in the panel, for UI Automation.</summary>
        public string AutomationKey { get; }

        /// <summary><c>added</c>, <c>modified</c> or <c>deleted</c>.</summary>
        public string StatusKind { get; }

        public string Marker { get; }
        public string StatusName { get; }
        public string Name { get; }

        /// <summary>Type, level and who changed it.</summary>
        public string Detail { get; }

        public bool CanOpen { get; }
        public ICommand OpenCommand { get; }
    }

    /// <summary>One kind of changed element in a document: views, sheets, a category and so on.</summary>
    internal sealed class AgentChangeGroupViewModel : INotifyPropertyChanged {
        private readonly AgentLogText text;
        private readonly Action<bool> expandedChanged;
        private bool isExpanded;

        public AgentChangeGroupViewModel(
            string automationKey, string header, IList<AgentChangeRowViewModel> rows, int total, bool expanded,
            AgentLogText text, Action<bool> expandedChanged) {
            this.text = text;
            this.expandedChanged = expandedChanged;
            isExpanded = expanded;
            AutomationKey = automationKey;
            Header = header;
            Rows = rows;
            MoreText = total > rows.Count ? text.Format("AgentPanel.Changes.More", total - rows.Count) : null;
            ToggleCommand = new AgentPanelCommand(() => IsExpanded = !IsExpanded);
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public string AutomationKey { get; }
        public string Header { get; }

        /// <summary>The first rows of the group; <see cref="MoreText"/> counts the rest.</summary>
        public IList<AgentChangeRowViewModel> Rows { get; }

        public string MoreText { get; }
        public bool HasMore => MoreText != null;
        public ICommand ToggleCommand { get; }

        public string HeaderName =>
            text.Format(isExpanded ? "AgentPanel.Log.Entry.Expanded" : "AgentPanel.Log.Entry.Collapsed", Header);

        public bool IsExpanded {
            get => isExpanded;
            set {
                if (isExpanded == value)
                    return;
                isExpanded = value;
                expandedChanged(value);
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HeaderName)));
            }
        }
    }

    /// <summary>One document's header lines and groups of changes.</summary>
    internal sealed class AgentChangeDocumentViewModel {
        public AgentChangeDocumentViewModel(string title, string summary, string note, IList<AgentChangeGroupViewModel> groups) {
            Title = title;
            Summary = summary;
            Note = note;
            Groups = groups;
        }

        public string Title { get; }

        /// <summary>How much changed, and since when.</summary>
        public string Summary { get; }

        /// <summary>That the agent changed nothing, when others did; otherwise null.</summary>
        public string Note { get; }

        public bool HasNote => Note != null;
        public IList<AgentChangeGroupViewModel> Groups { get; }
    }

    /// <summary>
    /// The changes tab of the agent panel: per tracked document, what changed since it joined a
    /// session or was last saved or synchronized, grouped by kind and filtered by who changed it.
    /// </summary>
    /// <remarks>
    /// Must be used on the UI thread. Lists are rebuilt only when a document's changes or the
    /// filter changed, and a group keeps the expanded state the user gave it. Each group shows at
    /// most <see cref="MaxRows"/> rows, so a change to thousands of elements can't stall the
    /// panel. Elements Revit changed as a side effect are counted and listed apart.
    /// </remarks>
    internal sealed class AgentChangesViewModel : INotifyPropertyChanged {
        public const int MaxRows = 100;

        private const string SideEffects = "SideEffects";
        private static readonly string[] KindGroups = { "Views", "Sheets", "Schedules", "FamiliesAndTypes" };

        private readonly AgentLogText text;
        private readonly Action<string, long> open;
        private readonly Dictionary<string, bool> expanded = new Dictionary<string, bool>();
        private List<AgentDocumentChanges> shown = new List<AgentDocumentChanges>();
        private AgentChangeSource filter = AgentChangeSource.Agent | AgentChangeSource.User;

        public AgentChangesViewModel(Func<string, string> text, Action<string, long> open) {
            this.text = new AgentLogText(text);
            this.open = open;
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public ObservableCollection<AgentChangeDocumentViewModel> Documents { get; } =
            new ObservableCollection<AgentChangeDocumentViewModel>();

        public bool IsEmpty => Documents.Count == 0;

        public bool IsAllShown {
            get => filter == (AgentChangeSource.Agent | AgentChangeSource.User);
            set => Filter(value, AgentChangeSource.Agent | AgentChangeSource.User);
        }

        public bool IsAgentShown {
            get => filter == AgentChangeSource.Agent;
            set => Filter(value, AgentChangeSource.Agent);
        }

        public bool IsUserShown {
            get => filter == AgentChangeSource.User;
            set => Filter(value, AgentChangeSource.User);
        }

        public void Update(IList<AgentDocumentChanges> documents) {
            if (documents.SequenceEqual(shown))
                return;
            shown = documents.ToList();
            Rebuild();
        }

        private void Filter(bool chosen, AgentChangeSource source) {
            if (!chosen || filter == source)
                return;
            filter = source;
            Rebuild();
        }

        private void Rebuild() {
            Documents.Clear();
            foreach (var document in shown)
                Documents.Add(Describe(document));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }

        private AgentChangeDocumentViewModel Describe(AgentDocumentChanges document) {
            var elements = document.Elements.Where(element => (element.Sources & filter) != 0).ToList();
            var since = text.Format(
                "AgentPanel.Changes.Since." + document.Cause, AgentLogText.LocalTime(document.BaselineUtc, "HH:mm"));
            var primary = elements.Where(element => !element.IsSideEffect).ToList();
            var summary = elements.Count == 0
                ? text.Format("AgentPanel.Changes.None." + (IsAllShown ? "All" : filter.ToString()), since)
                : text.Format(
                    "AgentPanel.Changes.Counts",
                    primary.Count(element => element.Status == AgentChangeStatus.Added),
                    primary.Count(element => element.Status == AgentChangeStatus.Modified),
                    primary.Count(element => element.Status == AgentChangeStatus.Deleted),
                    since);
            var note = IsAllShown && elements.Count > 0 && elements.All(element => (element.Sources & AgentChangeSource.Agent) == 0)
                ? text.Text("AgentPanel.Changes.AgentNothing")
                : null;
            var groups = elements
                .GroupBy(GroupOf)
                .OrderBy(group => Rank(group.Key))
                .ThenBy(group => group.Key, StringComparer.CurrentCulture)
                .Select(group => Group(document.Key, group.Key, group.ToList()))
                .ToList();
            return new AgentChangeDocumentViewModel(document.Title, summary, note, groups);
        }

        private AgentChangeGroupViewModel Group(string documentKey, string name, List<AgentChangedElement> elements) {
            var key = documentKey + "." + name;
            var isKind = name == SideEffects || name == "Other" || KindGroups.Contains(name);
            var title = isKind ? text.Text("AgentPanel.Changes.Group." + name) : name;
            var rows = elements
                .Take(MaxRows)
                .Select(element => new AgentChangeRowViewModel(documentKey, element, name == SideEffects, text, open))
                .ToList();
            return new AgentChangeGroupViewModel(
                key, text.Format("AgentPanel.Changes.Group.Header", title, elements.Count), rows, elements.Count,
                expanded.TryGetValue(key, out var chosen) ? chosen : name != SideEffects,
                text, value => expanded[key] = value);
        }

        private static string GroupOf(AgentChangedElement element) {
            if (element.IsSideEffect)
                return SideEffects;
            switch (element.Info?.Kind) {
                case AgentElementKind.View:
                    return "Views";
                case AgentElementKind.Sheet:
                    return "Sheets";
                case AgentElementKind.Schedule:
                    return "Schedules";
                case AgentElementKind.FamilyOrType:
                    return "FamiliesAndTypes";
                default:
                    return string.IsNullOrEmpty(element.Info?.Category) ? "Other" : element.Info.Category;
            }
        }

        private static int Rank(string group) {
            var kind = Array.IndexOf(KindGroups, group);
            if (kind >= 0)
                return kind;
            if (group == "Other")
                return KindGroups.Length + 1;
            return group == SideEffects ? KindGroups.Length + 2 : KindGroups.Length;
        }
    }
}
