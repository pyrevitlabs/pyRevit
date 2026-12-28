using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

using pyRevitLabs.Json;
using pyRevitLabs.Json.Linq;
using pyRevitLabs.NLog;

using PyRevitLabs.PyRevit.Renderer;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>
    /// The terminal the agent panel shows: an xterm.js page connected to one
    /// <see cref="AgentTerminalProcess"/>.
    /// </summary>
    /// <remarks>
    /// Must be used on the thread that created it. The command starts once the page has measured
    /// itself, so it sees the right size from its first line. Hiding the view keeps the command
    /// running; only <see cref="Dispose"/>, or the Revit process ending, stops it.
    /// </remarks>
    internal sealed class AgentTerminalView : IAgentTerminal {
        private const string PageResource = "PyRevitLabs.PyRevit.Runtime.Agent.Terminal.";
        private const string NoView = "The terminal needs the WebView2 view, which could not be loaded.";

        private static readonly Logger logger = LogManager.GetCurrentClassLogger();

        private readonly string commandLine;
        private readonly string workingDirectory;
        private readonly Dispatcher dispatcher;
        private readonly IScriptRenderer renderer;
        private readonly Border host = new Border();
        private readonly StringBuilder pending = new StringBuilder();
        private AgentTerminalProcess process;
        private bool dark;
        private bool ready;
        private bool disposed;

        public AgentTerminalView(IScriptRenderer renderer, string commandLine, string workingDirectory, bool dark) {
            this.renderer = renderer;
            this.commandLine = commandLine;
            this.workingDirectory = workingDirectory;
            this.dark = dark;
            dispatcher = Dispatcher.CurrentDispatcher;
            if (renderer.Failure != RendererFailure.None || renderer.Control == null) {
                ShowMessage(NoView);
                HasEnded = true;
                return;
            }
            renderer.MessageReceived += OnMessage;
            host.Child = renderer.Control;
            var page = WritePage(dark);
            renderer.EnsureReady(() => new Uri(page).AbsoluteUri);
            renderer.ReadyTask.ContinueWith(
                _ => dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(CheckStartup)),
                TaskScheduler.Default);
        }

        public event Action Ended;

        public object View => host;

        public bool HasEnded { get; private set; }

        /// <summary>The command's process id, or 0 before it has started.</summary>
        public int ProcessId => process?.Id ?? 0;

        public void ApplyTheme(bool dark) {
            if (this.dark == dark)
                return;
            this.dark = dark;
            if (ready && !disposed)
                PostTheme();
        }

        public void Dispose() {
            if (disposed)
                return;
            disposed = true;
            process?.Dispose();
            renderer.MessageReceived -= OnMessage;
            host.Child = null;
            renderer.Dispose();
        }

        private void OnMessage(object sender, RendererMessageReceivedEventArgs e) {
            try {
                if (e.Text == null)
                    return;
                var message = JObject.Parse(e.Text);
                switch ((string)message["type"]) {
                    case "ready":
                        ready = true;
                        PostTheme();
                        renderer.Control?.Focus();
                        Start((int)message["columns"], (int)message["rows"]);
                        break;
                    case "input":
                        process?.Write((string)message["data"]);
                        break;
                    case "resize":
                        process?.Resize((int)message["columns"], (int)message["rows"]);
                        break;
                }
            }
            catch (Exception ex) {
                logger.Warn(ex, "Could not handle a message from the agent terminal");
            }
        }

        private void Start(int columns, int rows) {
            if (disposed || process != null)
                return;
            try {
                process = AgentTerminalProcess.Start(
                    commandLine, workingDirectory, columns, rows,
                    Show,
                    code => {
                        Show($"\r\n[The process ended with exit code {code}.]\r\n");
                        dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(NoteEnded));
                    });
            }
            catch (Exception ex) {
                logger.Warn(ex, "Could not start the agent terminal");
                Show($"Could not start {commandLine}: {ex.Message}\r\n");
                NoteEnded();
            }
        }

        /// <remarks>
        /// A missing or broken WebView2 only shows once the view has tried to start, and no page
        /// then asks for the command.
        /// </remarks>
        private void CheckStartup() {
            if (disposed || renderer.Failure == RendererFailure.None)
                return;
            ShowMessage(NoView);
            NoteEnded();
        }

        private void NoteEnded() {
            if (disposed || HasEnded)
                return;
            HasEnded = true;
            Ended?.Invoke();
        }

        /// <remarks>
        /// Called from the process's threads. Output that arrives before the dispatcher has taken
        /// the last batch joins it, so a busy command can't flood Revit's message queue.
        /// </remarks>
        private void Show(string text) {
            lock (pending) {
                var queued = pending.Length > 0;
                pending.Append(text);
                if (queued)
                    return;
            }
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Flush));
        }

        private void Flush() {
            string text;
            lock (pending) {
                text = pending.ToString();
                pending.Clear();
            }
            if (!disposed && text.Length > 0)
                renderer.PostMessage(JsonConvert.SerializeObject(new { type = "output", data = text }));
        }

        private void PostTheme() {
            renderer.PostMessage(JsonConvert.SerializeObject(new { type = "theme", theme = Theme(dark) }));
        }

        private static object Theme(bool dark) {
            return dark
                ? new { background = "#222933", foreground = "#ECF0F1", cursor = "#F39C12", selectionBackground = "#525E73" }
                : new { background = "#FFFFFF", foreground = "#000000", cursor = "#F39C12", selectionBackground = "#CCE0F5" };
        }

        private void ShowMessage(string text) {
            host.Child = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12) };
        }

        private static string WritePage(bool dark) {
            var page = Read("terminal.html")
                .Replace("/*THEME*/", JsonConvert.SerializeObject(Theme(dark)))
                .Replace("/*XTERM_CSS*/", Read("xterm.css"))
                .Replace("/*XTERM_JS*/", Read("xterm.js"))
                .Replace("/*FIT_JS*/", Read("addon-fit.js"));
            var folder = Path.Combine(Path.GetTempPath(), "pyRevit");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"agent-terminal-{(dark ? "dark" : "light")}.html");
            File.WriteAllText(path, page, Encoding.UTF8);
            return path;
        }

        private static string Read(string fileName) {
            using (var stream = typeof(AgentTerminalView).Assembly.GetManifestResourceStream(PageResource + fileName)) {
                if (stream == null)
                    throw new FileNotFoundException("The agent terminal resource is missing.", fileName);
                using (var reader = new StreamReader(stream))
                    return reader.ReadToEnd();
            }
        }
    }
}
