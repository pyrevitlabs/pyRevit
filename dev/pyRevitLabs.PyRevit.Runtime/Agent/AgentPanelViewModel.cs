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
    /// What the agent panel reads and does, so its view model has no Revit dependency.
    /// </summary>
    internal interface IAgentPanelBackend {
        bool HostRunning { get; }

        /// <summary><c>readonly</c>, <c>ask</c> or <c>auto</c>.</summary>
        string Policy { get; }

        /// <summary>The open documents, links left out, with the active one marked.</summary>
        IList<AgentPanelOpenDocument> OpenDocuments { get; }

        /// <summary>The session as <c>session_status</c> describes it.</summary>
        JObject Session { get; }

        AgentActivity Activity { get; }

        /// <summary>Revit windows open besides its main window, which keep it from taking requests.</summary>
        IList<string> OpenDialogs();

        /// <summary>
        /// Starts a session on the documents with <paramref name="keys"/>. Revit does the work
        /// later, so a failure is reported through <paramref name="onError"/> on the UI thread.
        /// </summary>
        void Start(IList<string> keys, Action<string> onError);

        /// <summary>
        /// Adds the document with <paramref name="key"/> to the open session. Revit does the work
        /// later, so a failure is reported through <paramref name="onError"/> on the UI thread.
        /// </summary>
        void Add(string key, Action<string> onError);

        /// <summary>Takes the document with <paramref name="key"/> out of the open session.</summary>
        /// <exception cref="AgentException">When the session refuses.</exception>
        void Remove(string key);

        /// <summary>
        /// Closes, without saving, a document an agent opened in the session. Revit does the work
        /// later, so a failure is reported through <paramref name="onError"/> on the UI thread.
        /// </summary>
        void Close(string key, Action<string> onError);

        /// <summary>
        /// Selects and zooms to elements of <paramref name="document"/>, refusing when another
        /// document is active. A failure is reported through <paramref name="onError"/> on the UI
        /// thread.
        /// </summary>
        /// <param name="documentPath">The document's path, or null when it was never saved.</param>
        void ShowElements(IList<long> ids, string document, string documentPath, Action<string> onError);

        /// <summary>
        /// A small image of the PNG at <paramref name="path"/> for the log, or null when it can't
        /// be read.
        /// </summary>
        /// <remarks>Must not keep the file open, so the host can prune old captures.</remarks>
        object LoadThumbnail(string path);

        /// <summary>
        /// Shows the image at <paramref name="path"/> in the user's image viewer. A failure is
        /// reported through <paramref name="onError"/>.
        /// </summary>
        void OpenImage(string path, Action<string> onError);

        void Pause();
        void Resume();

        /// <summary>
        /// Ends the session. Revit does the work later, because ending closes the documents agents
        /// opened, so a failure is reported through <paramref name="onError"/> on the UI thread.
        /// </summary>
        void End(Action<string> onError);

        void Decline();

        /// <summary>
        /// The recorder's state as <c>recording_status</c> describes it: the active recording,
        /// if any, and the request to record that waits for the user.
        /// </summary>
        JObject Recording { get; }

        /// <summary>
        /// Starts a recording, with the limits of the pending request when there is one. Revit
        /// does the work later, so a failure is reported through <paramref name="onError"/> on
        /// the UI thread.
        /// </summary>
        void StartRecording(Action<string> onError);

        /// <summary>
        /// Stops the active recording. Revit does the work later, so a failure is reported
        /// through <paramref name="onError"/> on the UI thread.
        /// </summary>
        void StopRecording(Action<string> onError);

        void DeclineRecording();

        /// <summary>The terminal's settings in force.</summary>
        AgentTerminalSettings Terminal { get; }

        /// <summary>
        /// Starts a terminal running <paramref name="command"/>, or a plain shell when it is
        /// empty, in <paramref name="folder"/>. Returns null after reporting a failure through
        /// <paramref name="onError"/>.
        /// </summary>
        IAgentTerminal OpenTerminal(string command, AgentTerminalFolder folder, Action<string> onError);

        /// <summary>The changes of every tracked document.</summary>
        IList<AgentDocumentChanges> Changes { get; }

        /// <summary>
        /// Opens the view, or selects and zooms to the element, with <paramref name="id"/> in the
        /// document with <paramref name="documentKey"/>, which must be active. A failure is
        /// reported through <paramref name="onError"/> on the UI thread.
        /// </summary>
        void OpenChangedElement(string documentKey, long id, Action<string> onError);
    }

    /// <summary>
    /// An open document as the panel knows it from Revit's events.
    /// </summary>
    internal sealed class AgentPanelOpenDocument : IEquatable<AgentPanelOpenDocument> {
        public AgentPanelOpenDocument(string key, string title, bool isActive, bool isBackground) {
            Key = key;
            Title = title;
            IsActive = isActive;
            IsBackground = isBackground;
        }

        public string Key { get; }
        public string Title { get; }
        public bool IsActive { get; }

        /// <summary>
        /// Open with no view in Revit, as a family an agent opened is. The user can't see it, so
        /// the panel doesn't offer it.
        /// </summary>
        public bool IsBackground { get; }

        public bool Equals(AgentPanelOpenDocument other) {
            return other != null && Key == other.Key && Title == other.Title && IsActive == other.IsActive
                && IsBackground == other.IsBackground;
        }

        public override bool Equals(object obj) {
            return Equals(obj as AgentPanelOpenDocument);
        }

        public override int GetHashCode() {
            return (Key ?? string.Empty).GetHashCode();
        }
    }

    /// <summary>
    /// A document in one of the panel's lists: one to choose for a new session, one in the
    /// session, or one open beside it. Each action is offered only when its command is set.
    /// </summary>
    internal sealed class AgentPanelDocumentRow : INotifyPropertyChanged {
        private bool isChosen;

        public AgentPanelDocumentRow(string key, string title, string note) {
            Key = key;
            Title = title;
            Note = note;
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public string Key { get; }
        public string Title { get; }

        /// <summary>A muted word after the title, such as that the document is the active one.</summary>
        public string Note { get; }

        public bool HasNote => !string.IsNullOrEmpty(Note);

        /// <summary>
        /// The UI Automation name of the row's checkbox: the title and the note as the row shows
        /// them, so a screen reader also hears which document is the active one.
        /// </summary>
        public string AutomationName => HasNote ? Title + " " + Note : Title;

        /// <summary>Whether the user ticked the document to start a session on.</summary>
        public bool IsChosen {
            get => isChosen;
            set {
                if (isChosen == value)
                    return;
                ShowChosen(value);
                ChosenChanged?.Invoke();
            }
        }

        public ICommand RemoveCommand { get; set; }
        public ICommand CloseCommand { get; set; }
        public ICommand AddCommand { get; set; }
        public bool CanRemove => RemoveCommand != null;
        public bool CanClose => CloseCommand != null;
        public bool CanAdd => AddCommand != null;

        internal Action ChosenChanged { get; set; }

        /// <summary>What the row shows apart from its tick, so a list is rebuilt only when that changes.</summary>
        internal string Signature => string.Join("|", Key, Title, Note, CanRemove, CanClose, CanAdd);

        /// <summary>Sets the tick without telling the panel, as the panel does when it rereads.</summary>
        internal void ShowChosen(bool chosen) {
            if (isChosen == chosen)
                return;
            isChosen = chosen;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChosen)));
        }
    }

    /// <summary>A button that starts the panel's terminal.</summary>
    internal sealed class AgentTerminalLaunchViewModel {
        public AgentTerminalLaunchViewModel(string name, string command, ICommand launchCommand) {
            Name = name;
            Command = command;
            LaunchCommand = launchCommand;
        }

        public string Name { get; }

        /// <summary>What the shell runs, or null for a plain shell.</summary>
        public string Command { get; }

        public ICommand LaunchCommand { get; }
    }

    /// <summary>A folder the user can pick for the panel's terminal to start in.</summary>
    internal sealed class AgentTerminalFolderViewModel {
        private readonly Func<bool> isChosen;
        private readonly Action choose;

        public AgentTerminalFolderViewModel(string name, string path, Func<bool> isChosen, Action choose) {
            Name = name;
            Path = path;
            this.isChosen = isChosen;
            this.choose = choose;
        }

        public string Name { get; }
        public string Path { get; }

        /// <summary>Whether the next terminal starts here. Picking another folder clears it, setting false does nothing.</summary>
        public bool IsChosen {
            get => isChosen();
            set {
                if (value)
                    choose();
            }
        }
    }

    internal sealed class AgentPanelCommand : ICommand {
        private readonly Action execute;

        public AgentPanelCommand(Action execute) {
            this.execute = execute;
        }

        public event EventHandler CanExecuteChanged {
            add { }
            remove { }
        }

        public bool CanExecute(object parameter) {
            return true;
        }

        public void Execute(object parameter) {
            execute();
        }
    }

    /// <summary>
    /// The agent panel's state and actions: the session and its documents, the recorder, what
    /// an agent is waiting for, the terminal, and the log and changes of what agents did in
    /// this Revit session.
    /// </summary>
    /// <remarks>
    /// Must be used on the UI thread. <see cref="Refresh"/> rereads everything from the backend,
    /// so code on other threads marshals a call to it instead of changing properties.
    /// All text comes through <c>text</c>, keyed like <c>AgentPanel.State.Active</c>, so the
    /// panel's strings live in its resource dictionary and can be translated there.
    /// Buttons are shown only when their action applies, so the commands are always executable.
    /// Documents are told apart by key, never by title, since titles aren't unique. Before a
    /// session starts, the active document is ticked until the user ticks another; after that the
    /// user's choice stands until a session starts.
    /// The terminal starts only from its buttons. While one is open the log and changes collapse
    /// to a summary, so what the terminal already shows isn't shown twice. It starts in the
    /// folder the user picked, which stands until Revit closes or the folder leaves the settings.
    /// </remarks>
    internal sealed class AgentPanelViewModel : INotifyPropertyChanged {
        private const string TimeFormat = "HH:mm";

        private readonly IAgentPanelBackend backend;
        private readonly AgentLogText strings;
        private string errorText;
        private HashSet<string> chosenKeys;
        private bool isChangesShown;
        private bool showsDetails;
        private bool isDrawerExpanded;
        private string chosenFolder;

        public AgentPanelViewModel(IAgentPanelBackend backend, Func<string, string> text) {
            this.backend = backend;
            strings = new AgentLogText(text);
            StartCommand = new AgentPanelCommand(StartChosen);
            PauseCommand = new AgentPanelCommand(() => Act(backend.Pause));
            ResumeCommand = new AgentPanelCommand(() => Act(backend.Resume));
            EndCommand = new AgentPanelCommand(() => Post(backend.End));
            AcceptCommand = new AgentPanelCommand(() => {
                if (StateKind == "paused")
                    Act(backend.Resume);
                else
                    StartChosen();
            });
            DeclineCommand = new AgentPanelCommand(() => Act(backend.Decline));
            RecordCommand = new AgentPanelCommand(() => Post(backend.StartRecording));
            StopRecordingCommand = new AgentPanelCommand(() => Post(backend.StopRecording));
            DeclineRecordingCommand = new AgentPanelCommand(() => Act(backend.DeclineRecording));
            Log = new AgentLogViewModel(text, ShowElement, new AgentLogImages(backend.LoadThumbnail, OpenImage));
            Changes = new AgentChangesViewModel(
                text, (documentKey, id) => Post(onError => backend.OpenChangedElement(documentKey, id, onError)));
            CloseTerminalCommand = new AgentPanelCommand(() => {
                CloseTerminal();
                Refresh();
            });
            Refresh();
        }

        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary><c>off</c>, <c>inactive</c>, <c>active</c> or <c>paused</c>.</summary>
        public string StateKind { get; private set; }

        public string StateLabel { get; private set; }
        public string DocumentLine { get; private set; }
        public bool HasPausedReason { get; private set; }
        public string PausedReason { get; private set; }

        /// <summary>Whether the user picks the documents for a new session.</summary>
        public bool IsChoosing { get; private set; }

        /// <summary>Open documents to tick for a new session, the active one first ticked.</summary>
        public ObservableCollection<AgentPanelDocumentRow> ChoiceDocuments { get; } = new ObservableCollection<AgentPanelDocumentRow>();

        /// <summary>Whether no document is ticked, so there is nothing to start on.</summary>
        public bool HasChooseHint { get; private set; }

        public string StartLabel { get; private set; }
        public bool CanStart { get; private set; }

        public bool HasSessionDocuments { get; private set; }

        /// <summary>
        /// The session's documents. The user's can be taken out while more than one remains;
        /// the ones an agent opened can be closed.
        /// </summary>
        public ObservableCollection<AgentPanelDocumentRow> SessionDocuments { get; } = new ObservableCollection<AgentPanelDocumentRow>();

        public bool HasOtherDocuments { get; private set; }

        /// <summary>Open documents outside a session the user started, each offered to add.</summary>
        public ObservableCollection<AgentPanelDocumentRow> OtherDocuments { get; } = new ObservableCollection<AgentPanelDocumentRow>();

        /// <summary>
        /// Whether the active document is outside a session the user started, so agents can't work
        /// in it until the user adds it.
        /// </summary>
        public bool IsActiveOutside { get; private set; }

        public string ActiveOutsideText { get; private set; }
        public bool CanPause { get; private set; }
        public bool CanResume { get; private set; }
        public bool CanEnd { get; private set; }

        public bool HasRequest { get; private set; }
        public string RequestReason { get; private set; }
        public string RequestTime { get; private set; }
        public string AcceptLabel { get; private set; }
        public bool CanAccept { get; private set; }

        /// <summary>Whether the recorder is shown at all: only while the host runs.</summary>
        public bool ShowsRecording { get; private set; }

        public bool IsRecording { get; private set; }

        /// <summary>Since when a recording runs and when it stops by itself, or that none runs.</summary>
        public string RecordingLine { get; private set; }

        /// <summary>
        /// Whether the user can start a recording with the default limits: none runs and no
        /// request waits, which has its own button and limits.
        /// </summary>
        public bool CanRecord { get; private set; }

        public bool CanStopRecording { get; private set; }

        /// <summary>Whether the CLI or an agent asked to record and waits for the user.</summary>
        public bool HasRecordingRequest { get; private set; }

        public string RecordingRequestReason { get; private set; }
        public string RecordingRequestLimits { get; private set; }
        public string RecordingRequestTime { get; private set; }

        public string PolicyText { get; private set; }
        public string ClientText { get; private set; }
        public bool HasLast { get; private set; }
        public string LastText { get; private set; }
        public bool HasWaiting { get; private set; }
        public string WaitingText { get; private set; }

        public bool HasError => !string.IsNullOrEmpty(errorText);
        public string ErrorText => errorText;

        public ICommand StartCommand { get; }
        public ICommand PauseCommand { get; }
        public ICommand ResumeCommand { get; }
        public ICommand EndCommand { get; }
        public ICommand AcceptCommand { get; }
        public ICommand DeclineCommand { get; }

        /// <summary>Starts a recording: the pending request's when one waits, else a default one.</summary>
        public ICommand RecordCommand { get; }

        public ICommand StopRecordingCommand { get; }
        public ICommand DeclineRecordingCommand { get; }

        public AgentLogViewModel Log { get; }

        public AgentChangesViewModel Changes { get; }

        /// <summary>Which of the two tabs below the session shows: the activity log or the changes.</summary>
        public bool IsActivityShown {
            get => !isChangesShown;
            set => ShowTab(value, changes: false);
        }

        public bool IsChangesShown {
            get => isChangesShown;
            set => ShowTab(value, changes: true);
        }

        /// <summary>The open terminal, running or ended; null without one.</summary>
        public IAgentTerminal Terminal { get; private set; }

        public object TerminalView => Terminal?.View;
        public string TerminalName { get; private set; }
        public bool HasTerminal => Terminal != null;

        /// <summary>Whether the terminal's start buttons are offered: none runs and one is allowed.</summary>
        public bool CanLaunch { get; private set; }

        public ObservableCollection<AgentTerminalLaunchViewModel> Launchers { get; } =
            new ObservableCollection<AgentTerminalLaunchViewModel>();

        /// <summary>The folders to pick from, the default one first; empty when there is only that one.</summary>
        public ObservableCollection<AgentTerminalFolderViewModel> TerminalFolders { get; } =
            new ObservableCollection<AgentTerminalFolderViewModel>();

        public bool HasTerminalFolders => TerminalFolders.Count > 0;

        public ICommand CloseTerminalCommand { get; }

        /// <summary>
        /// Whether the panel shows the session's details in place of the terminal, log and changes.
        /// </summary>
        public bool ShowsDetails {
            get => showsDetails;
            set {
                if (showsDetails == value)
                    return;
                showsDetails = value;
                Refresh();
            }
        }

        /// <summary>Whether the log and changes are open below a terminal.</summary>
        public bool IsDrawerExpanded {
            get => isDrawerExpanded;
            set {
                if (isDrawerExpanded == value)
                    return;
                isDrawerExpanded = value;
                Refresh();
            }
        }

        /// <summary>
        /// How the panel divides its height: <c>details</c>, <c>log</c> without a terminal,
        /// <c>terminal</c> with the log and changes collapsed, or <c>split</c>.
        /// </summary>
        public string Layout => ShowsDetails ? "details" : !HasTerminal ? "log" : IsDrawerExpanded ? "split" : "terminal";

        public bool ShowsTerminal => HasTerminal && !ShowsDetails;
        public bool ShowsDrawer => !HasTerminal || IsDrawerExpanded;

        /// <summary>The line under the state: what the session works on, or why there is none.</summary>
        public string HeaderLine { get; private set; }

        public bool HasHeaderLine => !string.IsNullOrEmpty(HeaderLine);

        /// <summary>Whether the details repeat <see cref="DocumentLine"/>: only while the header has no line.</summary>
        public bool ShowsDocumentLine => !HasHeaderLine;

        /// <summary>Whether the document ticks show without opening the details.</summary>
        public bool ShowsChoice => IsChoosing && (ChoiceDocuments.Count > 1 || HasChooseHint || ShowsDetails);

        /// <summary>The last request, shown while the log is collapsed.</summary>
        public string DrawerSummary { get; private set; }

        /// <summary>What the agent changed, shown while the changes are collapsed; empty when nothing.</summary>
        public string ChangeSummary { get; private set; }

        public bool HasChangeSummary => !string.IsNullOrEmpty(ChangeSummary);

        public void Refresh() {
            var session = backend.Session ?? new JObject();
            var running = backend.HostRunning;
            var open = backend.OpenDocuments ?? new List<AgentPanelOpenDocument>();
            var visible = open.Where(document => !document.IsBackground).ToList();
            var active = open.FirstOrDefault(document => document.IsActive);
            StateKind = running ? session.Value<string>("state") ?? "inactive" : "off";

            var startsAutomatically = session.Value<string>("start") == "auto";
            var automatic = session.Value<bool?>("automatic") == true;
            StateLabel = strings.Text("AgentPanel.State." + Capitalize(StateKind));
            CanPause = StateKind == "active";
            CanResume = StateKind == "paused";
            var isOpen = CanPause || CanResume;
            CanEnd = isOpen && !startsAutomatically;
            var inSession = isOpen ? Entries(session) : new List<JObject>();
            var sessionKeys = new HashSet<string>(inSession.Select(entry => entry.Value<string>("key")));

            DescribeChoice(visible, StateKind == "inactive" && !startsAutomatically);
            DescribeSession(inSession, automatic);
            DescribeOthers(isOpen && !automatic
                ? visible.Where(document => !sessionKeys.Contains(document.Key)).ToList()
                : new List<AgentPanelOpenDocument>());
            IsActiveOutside = isOpen && !automatic && active != null && !active.IsBackground && !sessionKeys.Contains(active.Key);
            ActiveOutsideText = IsActiveOutside ? strings.Format("AgentPanel.Document.NotInSession", active.Title) : string.Empty;
            DocumentLine = DescribeDocument(session, visible.Count > 0, startsAutomatically);
            DescribePause(session);

            var request = running ? session["pending_request"] as JObject : null;
            HasRequest = request != null;
            RequestReason = request?.Value<string>("reason") ?? strings.Text("AgentPanel.Request.NoReason");
            RequestTime = request == null ? string.Empty : strings.Format("AgentPanel.Request.Time", LocalTime(request.Value<string>("requested")));
            CanAccept = StateKind == "paused" || CanStart;
            AcceptLabel = StateKind == "paused" ? strings.Text("AgentPanel.Resume") : StartLabel;
            DescribeRecording(running ? backend.Recording ?? new JObject() : new JObject(), running);

            PolicyText = strings.Text("AgentPanel.Policy." + Capitalize(backend.Policy ?? "ask"));
            var activity = backend.Activity;
            ClientText = activity?.Client ?? strings.Text("AgentPanel.Client.Unknown");
            DescribeLast(activity?.Last);
            DescribeWaiting(activity);
            DescribeHeader(visible, inSession);
            DescribeTerminal(running ? backend.Terminal ?? AgentTerminalSettings.Off : AgentTerminalSettings.Off);
            DescribeCollapsed();
            Log.Update(activity?.History ?? new AgentRequestRecord[0]);
            if (isChangesShown)
                Changes.Update(backend.Changes);

            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }

        private void ShowTab(bool chosen, bool changes) {
            if (!chosen || isChangesShown == changes)
                return;
            isChangesShown = changes;
            if (changes)
                Changes.Update(backend.Changes);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }

        private void DescribeHeader(List<AgentPanelOpenDocument> visible, List<JObject> inSession) {
            if (inSession.Count > 0) {
                var titles = inSession.Count == 1
                    ? inSession[0].Value<string>("title")
                    : strings.Format("AgentPanel.Header.Documents", inSession.Count);
                HeaderLine = strings.Format("AgentPanel.Header.Since", titles, LocalTime(backend.Session.Value<string>("started")));
                return;
            }
            HeaderLine = StateKind == "inactive" && visible.Count > 0 && IsChoosing ? string.Empty : DocumentLine;
        }

        private void DescribeTerminal(AgentTerminalSettings settings) {
            if (!settings.Enabled)
                CloseTerminal();
            CanLaunch = settings.Enabled && (Terminal == null || Terminal.HasEnded);
            DescribeFolders(settings);
            var shell = strings.Text("AgentPanel.Terminal.PowerShell");
            var offered = new[] { new KeyValuePair<string, string>(shell, null) }.Concat(settings.Commands).ToList();
            if (!settings.Enabled)
                offered.Clear();
            if (Launchers.Select(launcher => (launcher.Name, launcher.Command))
                    .SequenceEqual(offered.Select(entry => (entry.Key, entry.Value))))
                return;
            Launchers.Clear();
            foreach (var entry in offered)
                Launchers.Add(new AgentTerminalLaunchViewModel(
                    entry.Key, entry.Value, new AgentPanelCommand(() => Launch(entry.Key, entry.Value))));
        }

        private void DescribeFolders(AgentTerminalSettings settings) {
            if (settings.Enabled && ChosenFolder(settings) == settings.DefaultFolder)
                chosenFolder = null;
            var offered = settings.Enabled && settings.NamedFolders.Count > 0
                ? new[] { settings.DefaultFolder }.Concat(settings.NamedFolders).ToList()
                : new List<AgentTerminalFolder>();
            if (TerminalFolders.Select(folder => (folder.Name, folder.Path))
                    .SequenceEqual(offered.Select(folder => (FolderName(folder), folder.Path))))
                return;
            TerminalFolders.Clear();
            foreach (var folder in offered)
                TerminalFolders.Add(new AgentTerminalFolderViewModel(
                    FolderName(folder), folder.Path, () => chosenFolder == folder.Name, () => chosenFolder = folder.Name));
        }

        private AgentTerminalFolder ChosenFolder(AgentTerminalSettings settings) {
            return settings.NamedFolders.FirstOrDefault(folder => folder.Name == chosenFolder) ?? settings.DefaultFolder;
        }

        private string FolderName(AgentTerminalFolder folder) {
            return folder.Name ?? strings.Text("AgentPanel.Terminal.Folder.Default");
        }

        private void Launch(string name, string command) {
            errorText = null;
            var settings = backend.Terminal;
            if (!settings.Enabled) {
                Refresh();
                return;
            }
            CloseTerminal();
            var folder = ChosenFolder(settings);
            var opened = backend.OpenTerminal(command, folder, message => errorText = message);
            if (opened != null) {
                Terminal = opened;
                Terminal.Ended += Refresh;
                TerminalName = settings.NamedFolders.Count == 0
                    ? name
                    : strings.Format("AgentPanel.Terminal.InFolder", name, FolderName(folder));
                showsDetails = false;
                isDrawerExpanded = false;
                isChangesShown = true;
                Changes.Update(backend.Changes);
            }
            Refresh();
        }

        private void CloseTerminal() {
            if (Terminal == null)
                return;
            Terminal.Ended -= Refresh;
            Terminal.Dispose();
            Terminal = null;
            isDrawerExpanded = false;
        }

        private void DescribeCollapsed() {
            DrawerSummary = HasLast ? LastText : strings.Text("AgentPanel.Drawer.NoRequests");
            ChangeSummary = string.Empty;
            if (!HasTerminal)
                return;
            var changed = (backend.Changes ?? new List<AgentDocumentChanges>())
                .SelectMany(document => document.Elements)
                .Where(element => !element.IsSideEffect && (element.Sources & AgentChangeSource.Agent) != 0)
                .ToList();
            if (changed.Count > 0)
                ChangeSummary = strings.Format(
                    "AgentPanel.Drawer.Changes",
                    changed.Count(element => element.Status == AgentChangeStatus.Added),
                    changed.Count(element => element.Status == AgentChangeStatus.Modified),
                    changed.Count(element => element.Status == AgentChangeStatus.Deleted));
        }

        private void StartChosen() {
            var keys = ChoiceDocuments.Where(row => row.IsChosen).Select(row => row.Key).ToList();
            Post(onError => backend.Start(keys, onError));
        }

        private void OnChosenChanged() {
            chosenKeys = new HashSet<string>(ChoiceDocuments.Where(row => row.IsChosen).Select(row => row.Key));
            Refresh();
        }

        private void DescribeChoice(List<AgentPanelOpenDocument> visible, bool canChoose) {
            IsChoosing = canChoose && visible.Count > 0;
            if (!IsChoosing) {
                chosenKeys = null;
                Sync(ChoiceDocuments, new List<AgentPanelDocumentRow>());
                CanStart = false;
                HasChooseHint = false;
                StartLabel = string.Empty;
                return;
            }
            var chosen = new HashSet<string>(chosenKeys ?? visible.Where(document => document.IsActive).Select(document => document.Key));
            Sync(ChoiceDocuments, visible.Select(document => {
                var row = new AgentPanelDocumentRow(document.Key, document.Title, ActiveNote(document)) { ChosenChanged = OnChosenChanged };
                row.ShowChosen(chosen.Contains(document.Key));
                return row;
            }).ToList());
            var titles = visible.Where(document => chosen.Contains(document.Key)).Select(document => document.Title).ToList();
            CanStart = titles.Count > 0;
            HasChooseHint = titles.Count == 0;
            StartLabel = titles.Count == 1
                ? strings.Format("AgentPanel.Start", titles[0])
                : titles.Count > 1 ? strings.Format("AgentPanel.Start.Many", titles.Count) : string.Empty;
        }

        private void DescribeSession(List<JObject> entries, bool automatic) {
            HasSessionDocuments = entries.Count > 0;
            var removable = !automatic && entries.Count > 1;
            Sync(SessionDocuments, entries.Select(entry => {
                var key = entry.Value<string>("key");
                var byAgent = entry.Value<bool?>("opened_by_agent") == true;
                return new AgentPanelDocumentRow(key, entry.Value<string>("title"), byAgent ? strings.Text("AgentPanel.Documents.OpenedByAgent") : null) {
                    RemoveCommand = removable && !byAgent ? new AgentPanelCommand(() => Act(() => backend.Remove(key))) : null,
                    CloseCommand = byAgent ? new AgentPanelCommand(() => Post(onError => backend.Close(key, onError))) : null,
                };
            }).ToList());
        }

        private void DescribeOthers(List<AgentPanelOpenDocument> others) {
            HasOtherDocuments = others.Count > 0;
            Sync(OtherDocuments, others.Select(document => new AgentPanelDocumentRow(document.Key, document.Title, ActiveNote(document)) {
                AddCommand = new AgentPanelCommand(() => Post(onError => backend.Add(document.Key, onError))),
            }).ToList());
        }

        private string ActiveNote(AgentPanelOpenDocument document) {
            return document.IsActive ? strings.Text("AgentPanel.Documents.Active") : null;
        }

        /// <remarks>
        /// Keeps the rows the list shows when only ticks changed, so a click isn't lost to a list
        /// rebuilt under the mouse.
        /// </remarks>
        private static void Sync(ObservableCollection<AgentPanelDocumentRow> rows, List<AgentPanelDocumentRow> fresh) {
            if (rows.Select(row => row.Signature).SequenceEqual(fresh.Select(row => row.Signature))) {
                for (var index = 0; index < rows.Count; index++)
                    rows[index].ShowChosen(fresh[index].IsChosen);
                return;
            }
            rows.Clear();
            foreach (var row in fresh)
                rows.Add(row);
        }

        private void ShowElement(AgentLogElement element) {
            Post(onError => backend.ShowElements(new[] { element.Id }, element.Document, element.DocumentPath, onError));
        }

        private void OpenImage(string path) {
            Post(onError => backend.OpenImage(path, onError));
        }

        /// <summary>
        /// Runs an action that reports its failure through a callback, now or once Revit has
        /// carried it out, and shows that failure.
        /// </summary>
        private void Post(Action<Action<string>> action) {
            errorText = null;
            action(message => {
                errorText = message;
                Refresh();
            });
            Refresh();
        }

        private void Act(Action action) {
            errorText = null;
            try {
                action();
            }
            catch (AgentException ex) {
                errorText = ex.Message;
            }
            Refresh();
        }

        private string DescribeDocument(JObject session, bool anyDocument, bool startsAutomatically) {
            switch (StateKind) {
                case "off":
                    return strings.Text("AgentPanel.Document.HostOff");
                case "active":
                case "paused":
                    return strings.Format("AgentPanel.Document.Since", LocalTime(session.Value<string>("started")));
                default:
                    if (startsAutomatically)
                        return strings.Text("AgentPanel.Document.Auto");
                    if (!anyDocument)
                        return strings.Text("AgentPanel.Document.NoDocument");
                    return strings.Text("AgentPanel.Document.Ready");
            }
        }

        private static List<JObject> Entries(JObject session) {
            return (session["documents"] as JArray ?? new JArray())
                .OfType<JObject>()
                .Where(document => !string.IsNullOrEmpty(document.Value<string>("key")))
                .ToList();
        }

        private void DescribePause(JObject session) {
            var pausedReason = StateKind == "paused" ? session.Value<string>("paused_reason") : null;
            HasPausedReason = !string.IsNullOrEmpty(pausedReason);
            if (!HasPausedReason)
                PausedReason = string.Empty;
            else if (session.Value<string>("paused_cause") == AgentSessionPauseCauses.PanelHidden)
                PausedReason = strings.Text("AgentPanel.Paused.PanelHidden");
            else if (session.Value<string>("paused_cause") == AgentSessionPauseCauses.Agent)
                PausedReason = strings.Text("AgentPanel.Paused.ByAgent");
            else
                PausedReason = strings.Format("AgentPanel.Paused.ByHost", pausedReason);
        }

        private void DescribeRecording(JObject recording, bool running) {
            ShowsRecording = running;
            IsRecording = running && recording.Value<bool?>("recording") == true;
            var request = running && !IsRecording ? recording["pending_request"] as JObject : null;
            HasRecordingRequest = request != null;
            CanRecord = running && !IsRecording && !HasRecordingRequest;
            CanStopRecording = IsRecording;
            RecordingLine = IsRecording
                ? strings.Format("AgentPanel.Recording.On", LocalTime(recording.Value<string>("started")), Minutes(recording["options"] as JObject))
                : strings.Text("AgentPanel.Recording.Off");
            RecordingRequestReason = request?.Value<string>("reason") ?? strings.Text("AgentPanel.Request.NoReason");
            RecordingRequestTime = request == null
                ? string.Empty
                : strings.Format("AgentPanel.Request.Time", LocalTime(request.Value<string>("requested")));
            var limits = request?["options"] as JObject;
            RecordingRequestLimits = request == null
                ? string.Empty
                : strings.Format(
                    limits?.Value<bool?>("screenshots") == false
                        ? "AgentPanel.RecordingRequest.WithoutScreenshots"
                        : "AgentPanel.RecordingRequest.WithScreenshots",
                    Minutes(limits));
        }

        private static int Minutes(JObject options) {
            var seconds = options?.Value<double?>("max_duration_s") ?? 0;
            return (int)Math.Ceiling(seconds / 60);
        }

        private void DescribeLast(AgentRequestRecord last) {
            HasLast = last != null && last.FinishedUtc.HasValue;
            LastText = HasLast
                ? strings.Format("AgentPanel.Last", Name(last), AgentLogText.LocalTime(last.FinishedUtc.Value, TimeFormat), last.Outcome)
                : string.Empty;
        }

        private void DescribeWaiting(AgentActivity activity) {
            var current = activity?.Current;
            HasWaiting = current != null;
            if (current == null) {
                WaitingText = string.Empty;
                return;
            }
            if (activity.AwaitingApproval) {
                WaitingText = strings.Format("AgentPanel.Waiting.Approval", Name(current));
                return;
            }
            if (current.Started) {
                WaitingText = strings.Format("AgentPanel.Waiting.Running", Name(current));
                return;
            }
            var dialogs = backend.OpenDialogs();
            WaitingText = dialogs != null && dialogs.Count > 0
                ? strings.Format("AgentPanel.Waiting.Dialog", Name(current), string.Join(", ", dialogs))
                : strings.Format("AgentPanel.Waiting.Revit", Name(current));
        }

        private string Name(AgentRequestRecord record) {
            var kind = strings.Text("AgentPanel.Kind." + record.Kind);
            return string.IsNullOrEmpty(record.Title) ? kind : kind + ": " + record.Title;
        }

        private static string LocalTime(string utc) {
            return DateTime.TryParse(utc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
                ? AgentLogText.LocalTime(parsed, TimeFormat)
                : string.Empty;
        }

        private static string Capitalize(string value) {
            if (string.IsNullOrEmpty(value))
                return value;
            var words = value.Split('_');
            for (var index = 0; index < words.Length; index++)
                if (words[index].Length > 0)
                    words[index] = char.ToUpperInvariant(words[index][0]) + words[index].Substring(1);
            return string.Concat(words);
        }
    }
}
