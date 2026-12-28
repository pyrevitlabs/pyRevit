using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;

using pyRevitLabs.Json.Linq;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>
    /// An element a run added or changed, which the user can click to select and zoom to.
    /// </summary>
    internal sealed class AgentLogElement {
        public AgentLogElement(long id, string label, string document, string documentPath, Action<AgentLogElement> select) {
            Id = id;
            Label = label;
            Document = document;
            DocumentPath = documentPath;
            SelectCommand = new AgentPanelCommand(() => select(this));
        }

        public long Id { get; }
        public string Label { get; }

        /// <summary>Title of the document the element belongs to.</summary>
        public string Document { get; }

        /// <summary>
        /// Path of that document, or null when it was never saved. With the title, it keeps a
        /// click from selecting elements in another model of the same name.
        /// </summary>
        public string DocumentPath { get; }

        public ICommand SelectCommand { get; }
    }

    /// <summary>
    /// The image a capture saved, which the log shows as a thumbnail the user can click to open.
    /// </summary>
    /// <remarks>
    /// The thumbnail is loaded the first time the view asks for it, and is null when the image
    /// can't be read, for example once the host has pruned it.
    /// </remarks>
    internal sealed class AgentLogCapture {
        private readonly Func<string, object> loadThumbnail;
        private object thumbnail;
        private bool loaded;

        public AgentLogCapture(string path, string caption, Func<string, object> loadThumbnail, Action<string> open) {
            Path = path;
            Caption = caption;
            this.loadThumbnail = loadThumbnail;
            OpenCommand = new AgentPanelCommand(() => open(Path));
        }

        /// <summary>The PNG in the host's captures folder.</summary>
        public string Path { get; }

        public string Caption { get; }

        /// <summary>The image the view shows: a WPF image source in Revit, or null.</summary>
        public object Thumbnail {
            get {
                if (!loaded) {
                    thumbnail = loadThumbnail(Path);
                    loaded = true;
                }
                return thumbnail;
            }
        }

        public ICommand OpenCommand { get; }
    }

    /// <summary>
    /// One request in the agent log: a one-line summary, and details shown when expanded. What
    /// happened to the session outside a request shows as a one-line marker: a document added,
    /// taken out or left open, a resume, and an attempt to give agents access that was refused.
    /// </summary>
    internal sealed class AgentLogEntryViewModel : INotifyPropertyChanged {
        private readonly AgentLogText log;
        private bool isExpanded;
        private bool isVisible = true;

        public AgentLogEntryViewModel(AgentRequestRecord record, Func<string, string> text, Action<AgentLogElement> select, AgentLogImages images) {
            log = new AgentLogText(text);
            var details = record.Details;
            var kind = log.Text("AgentPanel.Kind." + record.Kind);

            Id = record.Id;
            IsLookup = record.IsLookup;
            var marker = MarkerTextOf(record);
            if (marker != null) {
                Title = log.Format(marker, record.Title);
                StatusKind = record.Outcome;
                Summary = AgentLogText.LocalTime(record.ArrivedUtc, "HH:mm:ss");
            }
            else {
                Title = string.IsNullOrEmpty(record.Title) ? kind : record.Title;
                StatusKind = StatusOf(record.Outcome);
                Summary = log.Summary(record, kind);
            }
            Reason = string.IsNullOrEmpty(record.Reason) ? null : log.Format("AgentPanel.Log.Reason", record.Reason);
            Flags = log.Flags(details);
            Changes = log.Changes(details);
            Categories = CategoriesOf(details);
            Elements = ElementsOf(details, select);
            Capture = CaptureOf(details, log, images);
            Script = details?.Value<string>("script");
            Exports = ExportsOf(details);
            Output = details?.Value<string>("output");
            Error = ErrorOf(details);
            Engine = string.IsNullOrEmpty(details?.Value<string>("engine")) ? null : log.Format("AgentPanel.Log.Engine", details.Value<string>("engine"));
            RunFolder = string.IsNullOrEmpty(details?.Value<string>("run_dir")) ? null : log.Format("AgentPanel.Log.RunFolder", details.Value<string>("run_dir"));
            File = string.IsNullOrEmpty(details?.Value<string>("file")) ? null : log.Format("AgentPanel.Log.File", details.Value<string>("file"));
            ToggleCommand = new AgentPanelCommand(() => IsExpanded = CanExpand && !IsExpanded);
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public long Id { get; }
        public bool IsLookup { get; }
        public string Title { get; }

        /// <summary><c>ok</c>, <c>committed</c>, <c>rejected</c>, <c>error</c>, or <c>moved</c> for a move.</summary>
        public string StatusKind { get; }

        public string Summary { get; }
        public string Reason { get; }
        public IList<string> Flags { get; }
        public string Changes { get; }
        public string Categories { get; }
        public IList<AgentLogElement> Elements { get; }

        /// <summary>The image of a capture, or null for any other request.</summary>
        public AgentLogCapture Capture { get; }

        public string Script { get; }

        /// <summary>
        /// Paths of the files the run exported, one per line and ending in <c>…</c> when the log
        /// keeps only the first of them, or null when it exported none.
        /// </summary>
        public string Exports { get; }

        public string Output { get; }
        public string Error { get; }
        public string Engine { get; }
        public string RunFolder { get; }

        /// <summary>The file a request created or opened, or null for any other request.</summary>
        public string File { get; }

        public bool HasReason => Reason != null;
        public bool HasFlags => Flags.Count > 0;
        public bool HasChanges => Changes != null;
        public bool HasCategories => Categories != null;
        public bool HasElements => Elements.Count > 0;
        public bool HasCapture => Capture != null;
        public bool HasScript => !string.IsNullOrEmpty(Script);
        public bool HasExports => Exports != null;
        public bool HasOutput => !string.IsNullOrEmpty(Output);
        public bool HasError => Error != null;
        public bool HasEngine => Engine != null;
        public bool HasRunFolder => RunFolder != null;
        public bool HasFile => File != null;

        /// <summary>
        /// Whether the section shown when the row is expanded has anything in it.
        /// </summary>
        /// <remarks>
        /// Invariant: covers every part of that section in <c>AgentPanel.View.xaml</c>. Flags and
        /// the capture are left out because the row shows them even when it is collapsed.
        /// </remarks>
        public bool CanExpand => HasReason || HasChanges || HasCategories || HasElements || HasError
            || HasScript || HasOutput || HasExports || HasEngine || HasRunFolder || HasFile;

        /// <summary>Expands or collapses the row; does nothing unless <see cref="CanExpand"/>.</summary>
        public ICommand ToggleCommand { get; }

        /// <summary>
        /// The row header's UI Automation name: the title and, for a row that
        /// <see cref="CanExpand"/>, whether it is expanded, so a screen reader announces the state
        /// that the row header button toggles and none for a row without details.
        /// </summary>
        public string HeaderName => CanExpand
            ? log.Format(isExpanded ? "AgentPanel.Log.Entry.Expanded" : "AgentPanel.Log.Entry.Collapsed", Title)
            : Title;

        public bool IsExpanded {
            get => isExpanded;
            set {
                if (isExpanded == value)
                    return;
                isExpanded = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HeaderName)));
            }
        }

        public bool IsVisible {
            get => isVisible;
            set {
                if (isVisible == value)
                    return;
                isVisible = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsVisible)));
            }
        }

        private static string StatusOf(string outcome) {
            switch (outcome) {
                case "ok":
                case "committed":
                case "rejected":
                    return outcome;
                case "declined":
                    return "rejected";
                default:
                    return "error";
            }
        }

        /// <summary>
        /// The text key of a marker row, or null for a request. A refused attempt has one key per
        /// action, named by the record's title.
        /// </summary>
        private static string MarkerTextOf(AgentRequestRecord record) {
            switch (record.Kind) {
                case "add": return "AgentPanel.Log.Added";
                case "remove": return "AgentPanel.Log.Removed";
                case "left_open": return "AgentPanel.Log.LeftOpen";
                case "resume": return "AgentPanel.Log.Resumed";
                case "refused": return "AgentPanel.Log.Refused." + record.Title;
                default: return null;
            }
        }

        private static string CategoriesOf(JObject details) {
            if (!(details?["by_category"] is JObject byCategory) || byCategory.Count == 0)
                return null;
            return string.Join("\n", byCategory.Properties().Select(category => category.Name + ": " + category.Value));
        }

        private static IList<AgentLogElement> ElementsOf(JObject details, Action<AgentLogElement> select) {
            var document = details?.Value<string>("document");
            var documentPath = details?.Value<string>("document_path");
            return (details?["elements"] as JArray ?? new JArray())
                .OfType<JObject>()
                .Where(element => element["id"] != null)
                .Select(element => {
                    var id = element.Value<long>("id");
                    var name = element.Value<string>("name") ?? element.Value<string>("category");
                    var label = string.IsNullOrEmpty(name) ? id.ToString(CultureInfo.InvariantCulture) : name + " " + id.ToString(CultureInfo.InvariantCulture);
                    return new AgentLogElement(id, label, document, documentPath, select);
                })
                .ToList();
        }

        private static AgentLogCapture CaptureOf(JObject details, AgentLogText log, AgentLogImages images) {
            var image = details?.Value<string>("image");
            if (string.IsNullOrEmpty(image))
                return null;
            var view = details.Value<string>("view");
            var width = details.Value<int?>("width");
            var height = details.Value<int?>("height");
            var caption = width.HasValue && height.HasValue
                ? log.Format("AgentPanel.Log.Capture", view ?? string.Empty, width.Value, height.Value)
                : view;
            return new AgentLogCapture(image, caption, images.LoadThumbnail, images.Open);
        }

        private static string ExportsOf(JObject details) {
            var paths = (details?["exports"] as JArray)?.Values<string>().ToList();
            if (paths == null || paths.Count == 0)
                return null;
            var listed = string.Join("\n", paths);
            return details.Value<bool?>("exports_truncated") == true ? listed + "\n…" : listed;
        }

        private static string ErrorOf(JObject details) {
            if (!(details?["error"] is JObject error))
                return null;
            var heading = string.Join(": ", new[] { error.Value<string>("type"), error.Value<string>("message") }.Where(part => !string.IsNullOrEmpty(part)));
            var traceback = error.Value<string>("traceback");
            return string.IsNullOrEmpty(traceback) ? heading : heading + "\n\n" + traceback;
        }
    }

    /// <summary>
    /// The requests of one session, or of requests made without one, newest first.
    /// </summary>
    internal sealed class AgentLogGroupViewModel : INotifyPropertyChanged {
        private bool isVisible = true;
        private string header;

        public AgentLogGroupViewModel(string key, DateTime startedUtc) {
            Key = key;
            StartedUtc = startedUtc;
        }

        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>The session id, or an empty string for requests made without a session.</summary>
        public string Key { get; }

        /// <summary>When the group's first logged request arrived.</summary>
        public DateTime StartedUtc { get; }

        /// <summary>
        /// The session's document as of its latest logged request; earlier ones show in the move
        /// markers.
        /// </summary>
        public string Document { get; private set; }

        public string Header {
            get => header;
            set {
                if (header == value)
                    return;
                header = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Header)));
            }
        }

        public ObservableCollection<AgentLogEntryViewModel> Entries { get; } = new ObservableCollection<AgentLogEntryViewModel>();

        /// <returns>True when the session is on another document than before.</returns>
        public bool NoteDocument(string document) {
            if (string.IsNullOrEmpty(document) || document == Document)
                return false;
            Document = document;
            return true;
        }

        public bool IsVisible {
            get => isVisible;
            set {
                if (isVisible == value)
                    return;
                isVisible = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsVisible)));
            }
        }
    }

    /// <summary>
    /// The agent log the panel shows: finished requests grouped by session, the group with the
    /// latest request first.
    /// </summary>
    /// <remarks>
    /// <see cref="Update"/> changes the collections in place, adding new requests and dropping
    /// ones the history no longer holds, so rows the user expanded stay expanded. Must be used
    /// on the UI thread. Lookups are hidden unless <see cref="ShowLookups"/> is on.
    /// </remarks>
    internal sealed class AgentLogViewModel : INotifyPropertyChanged {
        private readonly Func<string, string> text;
        private readonly Action<AgentLogElement> select;
        private readonly AgentLogImages images;
        private readonly Dictionary<long, AgentLogEntryViewModel> entries = new Dictionary<long, AgentLogEntryViewModel>();
        private bool showLookups;

        public AgentLogViewModel(Func<string, string> text, Action<AgentLogElement> select, AgentLogImages images) {
            this.text = text;
            this.select = select;
            this.images = images;
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public ObservableCollection<AgentLogGroupViewModel> Groups { get; } = new ObservableCollection<AgentLogGroupViewModel>();

        public bool ShowLookups {
            get => showLookups;
            set {
                if (showLookups == value)
                    return;
                showLookups = value;
                ApplyFilter();
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowLookups)));
            }
        }

        public bool IsEmpty { get; private set; } = true;

        /// <param name="history">Finished requests, oldest first.</param>
        public void Update(IReadOnlyList<AgentRequestRecord> history) {
            var kept = new HashSet<long>(history.Select(record => record.Id));
            foreach (var group in Groups.ToList()) {
                foreach (var entry in group.Entries.Where(entry => !kept.Contains(entry.Id)).ToList()) {
                    group.Entries.Remove(entry);
                    entries.Remove(entry.Id);
                }
                if (group.Entries.Count == 0)
                    Groups.Remove(group);
            }

            foreach (var record in history) {
                if (entries.ContainsKey(record.Id))
                    continue;
                var entry = new AgentLogEntryViewModel(record, text, select, images);
                entries[record.Id] = entry;
                GroupFor(record).Entries.Insert(0, entry);
            }
            ApplyFilter();
        }

        private AgentLogGroupViewModel GroupFor(AgentRequestRecord record) {
            var key = record.SessionId ?? string.Empty;
            var group = Groups.FirstOrDefault(candidate => candidate.Key == key);
            var created = group == null;
            if (created) {
                group = new AgentLogGroupViewModel(key, record.ArrivedUtc);
                Groups.Insert(0, group);
            }
            else if (Groups.IndexOf(group) != 0)
                Groups.Move(Groups.IndexOf(group), 0);
            if (group.NoteDocument(record.SessionDocument) || created)
                group.Header = Header(group);
            return group;
        }

        private string Header(AgentLogGroupViewModel group) {
            var log = new AgentLogText(text);
            if (group.Key.Length == 0)
                return log.Text("AgentPanel.Log.NoSession");
            return log.Format("AgentPanel.Log.Session", group.Document ?? group.Key, AgentLogText.LocalTime(group.StartedUtc, "HH:mm"));
        }

        private void ApplyFilter() {
            var anyVisible = false;
            foreach (var group in Groups) {
                var groupVisible = false;
                foreach (var entry in group.Entries) {
                    entry.IsVisible = showLookups || !entry.IsLookup;
                    groupVisible |= entry.IsVisible;
                }
                group.IsVisible = groupVisible;
                anyVisible |= groupVisible;
            }
            IsEmpty = !anyVisible;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEmpty)));
        }
    }

    /// <summary>
    /// How the log shows and opens the images captures saved.
    /// </summary>
    internal sealed class AgentLogImages {
        /// <param name="loadThumbnail">A small image of the file at the path, or null when it can't be read.</param>
        /// <param name="open">Shows the file at the path in the user's image viewer.</param>
        public AgentLogImages(Func<string, object> loadThumbnail, Action<string> open) {
            LoadThumbnail = loadThumbnail;
            Open = open;
        }

        public Func<string, object> LoadThumbnail { get; }
        public Action<string> Open { get; }
    }

    /// <summary>
    /// The log's wording, from the panel's string resources.
    /// </summary>
    internal sealed class AgentLogText {
        private readonly Func<string, string> text;

        public AgentLogText(Func<string, string> text) {
            this.text = text;
        }

        public string Text(string key) {
            return text(key) ?? key;
        }

        public string Format(string key, params object[] values) {
            return string.Format(CultureInfo.CurrentCulture, Text(key), values);
        }

        public static string LocalTime(DateTime utc, string format) {
            return utc.ToLocalTime().ToString(format, CultureInfo.CurrentCulture);
        }

        public string Summary(AgentRequestRecord record, string kind) {
            var finished = record.FinishedUtc ?? record.ArrivedUtc;
            var summary = Format("AgentPanel.Log.Summary", kind, LocalTime(finished, "HH:mm:ss"), record.Outcome, Duration(record));
            var approval = record.Details?.Value<string>("approval");
            return string.IsNullOrEmpty(approval)
                ? summary
                : Format("AgentPanel.Log.WithApproval", summary, Text("AgentPanel.Log.Approval." + approval));
        }

        public IList<string> Flags(JObject details) {
            var flags = new List<string>();
            if (details == null)
                return flags;
            var rollbackFailure = details.Value<string>("rollback_failure");
            if (!string.IsNullOrEmpty(rollbackFailure))
                flags.Add(Format("AgentPanel.Log.Flag.RollbackFailed", details.Value<string>("document"), rollbackFailure));
            var unreverted = (details["unreverted_documents"] as JArray)?.Values<string>().ToList() ?? new List<string>();
            if (unreverted.Count > 0)
                flags.Add(Format("AgentPanel.Log.Flag.CloseWithoutSaving", string.Join(", ", unreverted)));
            else if ((details.Value<int?>("other_documents") ?? 0) > 0)
                flags.Add(Text("AgentPanel.Log.Flag.OtherDocument"));
            if (details.Value<string>("decision") == "discarded_caller_gone")
                flags.Add(Text("AgentPanel.Log.Flag.CallerGone"));
            if (details.Value<string>("mode") == "modify" && details.Value<string>("decision") == "no_changes")
                flags.Add(Text("AgentPanel.Log.Flag.NoChanges"));
            var warning = (details["warnings"] as JArray)?.FirstOrDefault()?.ToString();
            if (!string.IsNullOrEmpty(warning))
                flags.Add(Format("AgentPanel.Log.Flag.Warning", warning));
            return flags;
        }

        public string Changes(JObject details) {
            if (details == null)
                return null;
            var added = details.Value<int?>("added") ?? 0;
            var modified = details.Value<int?>("modified") ?? 0;
            var deleted = details.Value<int?>("deleted") ?? 0;
            var line = added + modified + deleted == 0 ? null : Format("AgentPanel.Log.Changes", added, modified, deleted);
            var kept = (details["kept_documents"] as JArray)?.Values<string>().ToList() ?? new List<string>();
            if (kept.Count == 0)
                return line;
            var also = Format("AgentPanel.Log.AlsoChanged", string.Join(", ", kept));
            return line == null ? also : line + " · " + also;
        }

        private string Duration(AgentRequestRecord record) {
            var elapsedMs = record.Details?.Value<double?>("elapsed_ms");
            var seconds = elapsedMs.HasValue
                ? elapsedMs.Value / 1000
                : ((record.FinishedUtc ?? record.ArrivedUtc) - (record.StartedUtc ?? record.ArrivedUtc)).TotalSeconds;
            return Format("AgentPanel.Log.Duration", seconds);
        }
    }
}
