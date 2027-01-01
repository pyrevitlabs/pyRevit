using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using Autodesk.Revit.UI;
using pyRevitLabs.NLog;
using pyRevitLabs.NLog.Config;
using pyRevitLabs.NLog.Targets;
using pyRevitLabs.PyRevit;

namespace PyRevitLabs.PyRevit.Runtime {
    /// <summary>
    /// Scripting-facing wrapper around an output window: rendering helpers
    /// (text, html, tables, charts, progress) plus window management.
    /// Commands get an instance bound to their runtime; session/startup
    /// output goes through a shared default instance.
    /// </summary>
    public sealed class ScriptOutput {
        private const string OutputTargetName = "pyrevit-runtime-output";
        private static readonly object SyncRoot = new object();
        private static ScriptOutput _default;
        private static bool _loggingConfigured;
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScriptRuntime, ScriptOutput> _runtimeOutputs =
            new System.Runtime.CompilerServices.ConditionalWeakTable<ScriptRuntime, ScriptOutput>();

        private WeakReference<ScriptRuntime> _runtime;
        private ScriptConsole _window;
        private bool _replacedClosedWindow;
        private readonly ElementIdRegistry _elementIds = new ElementIdRegistry();
        private ScriptIO _outputStream;
        private UIApplication _uiApp;
        private bool _debugMode;
        private string _title;
        private string _outputId;
        private string _appVersion;
        private bool _hasErrors;
        private bool _isSessionOutput;

        private const int MaxHeldRecords = 4096;
        private const string HeldRecordsLoggerName = "pyrevit.output";
        private readonly HeldRecordBuffer _heldRecords = new HeldRecordBuffer(MaxHeldRecords);
        private int _tableCounter;

        private ScriptOutput(UIApplication uiApp = null, bool debugMode = false) {
            _uiApp = uiApp;
            _debugMode = debugMode;
        }

        private ScriptOutput(ScriptRuntime runtime) {
            _runtime = new WeakReference<ScriptRuntime>(runtime);
            _uiApp = runtime.UIApp;
            _debugMode = runtime.ScriptRuntimeConfigs?.DebugMode ?? false;
            _title = TitleOf(runtime);
            _outputId = runtime.ScriptData?.CommandUniqueId;
        }

        private static string TitleOf(ScriptRuntime runtime) =>
            ScriptOutputUi.MayCreateOutputUi && runtime.ScriptData != null
                ? runtime.CommandTitle
                : runtime.ScriptData?.CommandName;

        /// <summary>Get the shared session output, creating it on first use.</summary>
        public static ScriptOutput GetDefault(UIApplication uiApp = null, bool debugMode = false) {
            lock (SyncRoot) {
                if (_default == null)
                    _default = new ScriptOutput(uiApp, debugMode);

                if (uiApp != null)
                    _default._uiApp = uiApp;
                if (debugMode)
                    _default._debugMode = true;

                return _default;
            }
        }

        /// <summary>
        /// Get the output bound to a command runtime. Startup scripts and a
        /// null runtime resolve to the shared session output.
        /// </summary>
        public static ScriptOutput GetForRuntime(ScriptRuntime runtime) {
            if (runtime == null || runtime.IsDisposed)
                return GetDefault();

            if (IsStartupRuntime(runtime))
                return GetDefault(runtime.UIApp, runtime.ScriptRuntimeConfigs?.DebugMode ?? false);

            return _runtimeOutputs.GetValue(runtime, r => new ScriptOutput(r));
        }

        private ScriptRuntime BoundRuntime {
            get {
                if (_runtime == null)
                    return null;

                ScriptRuntime runtime;
                return _runtime.TryGetTarget(out runtime)
                    && runtime != null
                    && !runtime.IsDisposed
                    ? runtime
                    : null;
            }
        }

        private static string GetRuntimeAppVersion(ScriptRuntime runtime) {
            if (runtime?.EnvDict == null)
                return null;

            return string.Format(
                "{0}:{1}:{2}",
                runtime.EnvDict.PyRevitVersion,
                runtime.EngineType == ScriptEngineType.CPython
                    ? runtime.EnvDict.PyRevitCPYVersion
                    : runtime.EnvDict.PyRevitIPYVersion,
                runtime.EnvDict.RevitVersion);
        }

        private void ApplyWindowIdentity(ScriptConsole outWindow) {
            if (string.IsNullOrEmpty(_appVersion) && _runtime != null) {
                ScriptRuntime runtime;
                if (_runtime.TryGetTarget(out runtime))
                    _appVersion = GetRuntimeAppVersion(runtime);
            }

            if (!string.IsNullOrEmpty(_title))
                outWindow.OutputTitle = _title;
            if (!string.IsNullOrEmpty(_outputId))
                outWindow.OutputId = _outputId;
            if (!string.IsNullOrEmpty(_appVersion))
                outWindow.AppVersion = _appVersion;
        }

        /// <summary>
        /// Route NLog messages into the session output window. Call once at
        /// session setup; the logging level is resolved at that moment.
        /// </summary>
        public static void ConfigureLogging() {
            lock (SyncRoot) {
                if (_loggingConfigured)
                    return;

                var target = new ScriptOutputTarget {
                    Name = OutputTargetName
                };

                // Forward everything to the target; ScriptLoggerService owns visibility
                // (console min-level) and file persistence, so the NLog rule must not gate.
                var config = LogManager.Configuration ?? new LoggingConfiguration();
                config.AddTarget(OutputTargetName, target);
                config.AddRule(LogLevel.Trace, LogLevel.Fatal, target);
                LogManager.Configuration = config;
                _loggingConfigured = true;
            }
        }

        /// <summary>Apply a runtime's identity (title, id, version) to the session output window.</summary>
        public static void ConfigureForRuntime(ScriptRuntime runtime) {
            if (runtime == null)
                return;

            var output = GetDefault(runtime.UIApp, runtime.ScriptRuntimeConfigs?.DebugMode ?? false);
            var isStartupRuntime = IsStartupRuntime(runtime);
            output.Configure(
                runtime.UIApp,
                isStartupRuntime ? null : TitleOf(runtime),
                runtime.ScriptData?.CommandUniqueId,
                string.Format(
                    "{0}:{1}:{2}",
                    runtime.EnvDict.PyRevitVersion,
                    runtime.EngineType == ScriptEngineType.CPython
                        ? runtime.EnvDict.PyRevitCPYVersion
                        : runtime.EnvDict.PyRevitIPYVersion,
                    runtime.EnvDict.RevitVersion),
                runtime.ScriptRuntimeConfigs?.DebugMode ?? false,
                false);
        }

        internal static bool IsStartupRuntime(ScriptRuntime runtime) {
            return runtime?.ScriptData?.IsStartupScript ?? false;
        }

        internal static string GetStartupOutputPrefix(ScriptRuntime runtime) {
            if (!IsStartupRuntime(runtime))
                return null;

            var extensionName = runtime.ScriptData.CommandExtension;
            return string.IsNullOrEmpty(extensionName)
                ? null
                : string.Format("[{0}] ", extensionName);
        }

        public void Configure(
            UIApplication uiApp = null,
            string title = null,
            string outputId = null,
            string appVersion = null,
            bool debugMode = false,
            bool isSessionOutput = false) {
            if (uiApp != null)
                _uiApp = uiApp;
            if (debugMode)
                _debugMode = true;
            if (!string.IsNullOrEmpty(title))
                _title = title;
            if (!string.IsNullOrEmpty(outputId))
                _outputId = outputId;
            if (!string.IsNullOrEmpty(appVersion))
                _appVersion = appVersion;

            var outWindow = window;
            ApplyWindowIdentity(outWindow);
            if (isSessionOutput) {
                _isSessionOutput = true;
                outWindow.IsSessionOutput = true;
            }
        }

        public ScriptConsole window {
            get {
                var runtime = BoundRuntime;
                if (runtime != null) {
                    var runtimeWindow = runtime.OutputWindow;
                    TrackRuntimeWindow(runtimeWindow);
                    return runtimeWindow;
                }

                if (_window == null || _window.ClosedByUser) {
                    RememberClosedWindow();
                    _heldRecords.Close();
                    _window = new ScriptConsole(_debugMode, _uiApp);
                    _window.ElementIds = _elementIds;
                    _window.Closed += hold_records_while_closed;
                    if (string.IsNullOrEmpty(_window.OutputId))
                        _window.OutputId = "pyrevit-output";
                    ApplyWindowIdentity(_window);
                    // re-apply session state so a window reopened mid-session is still
                    // protected from close_other_outputs
                    _window.IsSessionOutput = _isSessionOutput;
                    _outputStream = null;
                    release_held_records();
                }
                return _window;
            }
        }

        internal void TrackRuntimeWindow(ScriptConsole window) {
            if (window == null)
                return;
            if (window != _window)
                RememberClosedWindow();
            _window = window;
            _window.ElementIds = _elementIds;
        }

        private void RememberClosedWindow() {
            if (IsWindowClosed)
                _replacedClosedWindow = true;
        }

        internal Dispatcher WindowDispatcher => _window?.Dispatcher;

        /// <summary>
        /// The window output may currently be rendered into, without resurrecting one the user
        /// closed: the <see cref="window"/> getter replaces a closed window, which would reopen it
        /// on the next background write.
        /// </summary>
        /// <returns>The window to render into, or null when the user closed it.</returns>
        internal ScriptConsole open_window {
            get {
                if (_window != null && _window.ClosedByUser)
                    return null;
                return window;
            }
        }

        public ScriptIO output_stream {
            get {
                var runtime = BoundRuntime;
                if (runtime != null) {
                    TrackRuntimeWindow(runtime.OutputWindow);
                    return runtime.OutputStream;
                }

                if (_outputStream == null) {
                    _outputStream = new ScriptIO(this);
                    _outputStream.PrintDebugInfo = _debugMode;
                }
                return _outputStream;
            }
        }

        public string output_id => window.OutputId;
        public string output_uniqueid => window.OutputUniqueId;
        /// <summary>
        /// True once a window of this output has been closed, and stays true after a later write
        /// opens a replacement. Reading it never creates a window.
        /// </summary>
        public bool is_closed_by_user => _replacedClosedWindow || IsWindowClosed;
        public string last_line => window.GetLastLine();
        public bool has_errors => _hasErrors;

        /// <summary>Renderer engine identity, e.g. "WebView2/Chromium".</summary>
        public string renderer_engine => window.RendererEngine;

        /// <summary>Full renderer runtime version string, e.g. "151.0.4129.107".</summary>
        public string renderer_version => window.RendererFullVersion;

        /// <summary>
        /// Evaluate JavaScript in the live output document: string results are
        /// decoded, other results (number, boolean, object) come back as raw JSON.
        /// </summary>
        public string evaluate_js(string java_script) => window.RunJavaScript(java_script);

        public bool debug_mode {
            get { return output_stream.PrintDebugInfo; }
            set {
                _debugMode = value;
                output_stream.PrintDebugInfo = value;
            }
        }

        /// <summary>
        /// True only when a window was created and has since been closed. Unlike
        /// <see cref="is_closed_by_user"/> it never creates a window, and unlike
        /// <see cref="IsWindowReady"/> it is false before the first window exists.
        /// </summary>
        public bool IsWindowClosed => _window != null && _window.ClosedByUser;

        /// <summary>
        /// True only when a window already exists and has not been closed. Lets callers
        /// reach an open console without lazily creating one via the <see cref="window"/> getter.
        /// </summary>
        public bool IsWindowReady => _window != null && !_window.ClosedByUser;

        public void mark_error() {
            _hasErrors = true;
        }

        public void write(string content) {
            if (content == null)
                return;

            output_stream.write(content);
        }

        private void write_html_entry(string content) {
            if (content == null)
                return;

            output_stream.WriteEntry(content);
        }

        public void write_line(string content) {
            write((content ?? string.Empty) + Environment.NewLine);
        }

        /// <summary>Writes a complete record and renders it, whatever its length.</summary>
        /// <remarks>
        /// Important: the stream takes a write of its chunk size or more for a part of a larger print and
        /// holds it until the next write. No write has to follow a record, so without the flush a long one
        /// opens the window and leaves it empty.
        /// </remarks>
        private void write_record(string content) {
            write_line(content);
            output_stream.Flush();
        }

        internal void write_log_record(string content, bool markError) {
            if (markError)
                mark_error();

            if (ScriptOutputUi.MayCreateOutputUi) {
                using (Agent.AgentRecorder.SuppressOutput())
                    write_record(content);
                return;
            }

            if (ScriptOutputUi.TryBeginInvoke(
                    () => write_log_record(content, markError), DispatcherPriority.Background))
                return;

            ScriptOutputUiLog.Warn(
                "A log record was produced on {0} and discarded: no host UI thread was available "
                    + "to show it in an output window.",
                ScriptOutputUi.DescribeCallingThread());
        }

        /// <summary>
        /// Writes a log record the loader forwarded, which must never be the reason a window
        /// appears. The session output holds it until its window exists; any other output drops
        /// it when it has no open window.
        /// </summary>
        /// <remarks>
        /// The session output window is created part-way through a session load. Everything
        /// logged before that point - on a first load, the whole preload including its [PERF]
        /// checkpoints - would otherwise reach the runtime log file and nothing else.
        /// <para>
        /// Only the session output holds. A command's window is created by its
        /// <see cref="ScriptRuntime"/> and retained here when its stream resolves the window; a
        /// deferred record must write there or be dropped, not wait for a new window to release it.
        /// </para>
        /// <para>
        /// Invariant: held records are released when the window is created, whatever opened it -
        /// a later log record, a startup script's <c>print()</c>, or a direct write - and before
        /// anything else reaches it. Records forwarded during the release are held too and come
        /// out after it. If no window ever opens, records age out oldest-first past
        /// <see cref="MaxHeldRecords"/> and the release says how many were lost.
        /// </para>
        /// </remarks>
        internal void write_forwarded_log_record(string content, bool markError) {
            if (_runtime == null && _heldRecords.TryHold(content, markError))
                return;
            if (IsWindowReady)
                write_log_record(content, markError);
        }

        private void hold_records_while_closed(object sender, EventArgs e) {
            if (ReferenceEquals(sender, _window))
                _heldRecords.Close();
        }

        private void release_held_records() {
            using (Agent.AgentRecorder.SuppressOutput())
                release_held_records_unrecorded();
        }

        private void release_held_records_unrecorded() {
            while (true) {
                int dropped;
                var released = _heldRecords.DrainOrOpen(out dropped);
                if (released.Length == 0 && dropped == 0)
                    return;

                if (dropped > 0) {
                    write_record(ScriptLoggerService.FormatVisibleEntry(
                        ScriptLogLevel.Warning,
                        HeldRecordsLoggerName,
                        string.Format(
                            CultureInfo.InvariantCulture,
                            "{0} earlier records were dropped before the output window opened; "
                                + "see the runtime log for the full session.",
                            dropped)));
                }

                foreach (var record in released) {
                    if (record.MarkError)
                        mark_error();
                    write_record(record.Content);
                }
            }
        }

        private void log_to_activity(Action<ScriptConsole> writeLog) {
            if (ScriptOutputUi.IsHostUiThread) {
                write_activity_log(writeLog);
                return;
            }

            if (ScriptOutputUi.TryBeginInvoke(
                    () => write_activity_log(writeLog), DispatcherPriority.Background))
                return;

            ScriptOutputUiLog.Warn(
                "An activity-bar log record was produced on {0} and discarded: no host UI thread "
                    + "was available to show it.",
                ScriptOutputUi.DescribeCallingThread());
        }

        private void write_activity_log(Action<ScriptConsole> writeLog) {
            show_logpanel();
            writeLog(window);
        }

        public void log_debug(string message) {
            log_to_activity(output => output.activityBar.ConsoleLog(message));
        }

        public void log_success(string message) {
            log_to_activity(output => output.activityBar.ConsoleLogOK(message));
        }

        public void log_info(string message) {
            log_to_activity(output => output.activityBar.ConsoleLogInfo(message));
        }

        public void log_warning(string message) {
            log_to_activity(output => output.activityBar.ConsoleLogWarning(message));
        }

        public void log_deprecate(string message) {
            log_to_activity(output => output.activityBar.ConsoleLogWarning(message));
        }

        public void log_error(string message) {
            mark_error();
            log_to_activity(output => output.activityBar.ConsoleLogError(message));
        }

        public void log_critical(string message) {
            log_error(message);
        }

        public void self_destruct(int seconds) {
            if (!_hasErrors && seconds > 0)
                window.SelfDestructTimer(seconds);
        }

        /// <summary>
        /// Mark this output as the session-loader output so close_other_outputs spares it.
        /// </summary>
        /// <remarks>
        /// Does not create a window: the flag is applied to an open window now, or to the
        /// next window the <see cref="window"/> getter creates.
        /// </remarks>
        public void set_session_output(bool isSessionOutput) {
            _isSessionOutput = isSessionOutput;
            if (IsWindowReady)
                _window.IsSessionOutput = isSessionOutput;
        }

        /// <summary>
        /// Stores element ids too many to fit in a <c>revit://</c> link and returns the token the
        /// link carries instead. Safe from any thread: it does not touch the output window. The
        /// token resolves in this output's window until that window closes.
        /// </summary>
        /// <param name="comma_separated_ids">Element id values joined by commas.</param>
        public string register_element_ids(string comma_separated_ids) => _elementIds.Register(comma_separated_ids);

        public void close() { window.Close(); }
        public void hide() { window.Hide(); }
        public void show() { window.Show(); }
        public void lock_size() { window.LockSize(); }
        public void unlock_size() { window.UnlockSize(); }
        /// <summary>
        /// Buffers new output. Content already in the page stays visible, including
        /// the progress bar, injected elements, and their listeners.
        /// </summary>
        public void freeze() { output_stream.Flush(); window.Freeze(); }

        /// <summary>
        /// Releases buffered output after flushing the print stream, so a fast report
        /// is part of the release and the window keeps its scroll position. Content
        /// injected during the freeze stays and appears before the released output.
        /// </summary>
        public void unfreeze() { output_stream.Flush(); window.Unfreeze(); }
        public void set_title(string title) { window.OutputTitle = title; }
        public string get_title() { return window.OutputTitle; }
        public void set_width(double width) { window.Width = width; }
        public double get_width() { return window.Width; }
        public void set_height(double height) { window.Height = height; }
        public double get_height() { return window.Height; }
        public void resize(double width, double height) { set_width(width); set_height(height); }
        public void center() { window.CenterOnScreen(); }

        public void set_font(string font_family, float font_size) {
            window.SetFont(font_family, font_size);
        }

        public void set_icon(string iconpath) { window.SetIcon(iconpath); }
        public void reset_icon() { window.ResetIcon(); }
        public void focus() { window.FocusOutput(); }

        /// <summary>
        /// Scrolls the output window to its first line after everything printed so far.
        /// Output printed afterwards keeps the window at the top unless the top is within 50
        /// pixels of the bottom of a short page. Never blocks, so it is safe during session load.
        /// </summary>
        public void scroll_to_top() {
            output_stream.Flush();
            window.ScrollToTop();
        }

        public void close_others(bool all_open_outputs = false) {
            ScriptConsoleManager.CloseActiveOutputWindows(
                window,
                all_open_outputs ? null : output_id);
        }

        public void save_contents(string dest_file) {
            if (string.IsNullOrEmpty(dest_file))
                return;
            output_stream.Flush();
            File.WriteAllText(dest_file, window.GetFullHtml());
        }

        public void open_url(string dest_url) {
            window.NavigateInWindow(dest_url);
        }

        public void open_page(string dest_file) {
            show();
            if (string.IsNullOrEmpty(dest_file) || !File.Exists(dest_file)) {
                print_md(string.Format("### :warning: Page not found: `{0}`", dest_file ?? string.Empty));
                return;
            }
            open_url(new Uri(Path.GetFullPath(dest_file)).AbsoluteUri);
        }

        public void update_progress(float cur_value, float max_value) {
            window.UpdateActivityBar(cur_value, max_value);
        }

        public void reset_progress() {
            update_progress(0, 1);
        }

        public void hide_progress() {
            window.SetActivityBarVisibility(false);
        }

        public void unhide_progress() {
            window.SetActivityBarVisibility(true);
        }

        public void indeterminate_progress(bool state) {
            window.UpdateActivityBar(state);
        }

        public void show_logpanel() {
            window.SetActivityBarVisibility(true);
        }

        public void hide_logpanel() {
            window.SetActivityBarVisibility(false);
        }

        public void print_html(string html_str) {
            write_html_entry(ScriptConsoleConfigs.ToCustomHtmlTags(html_str ?? string.Empty));
        }

        public void print_code(string code_str) {
            var code = (code_str ?? string.Empty).Replace("    ", "&nbsp;&nbsp;&nbsp;&nbsp;");
            print_html(string.Format("<div class=\"code\">{0}</div>", code));
        }

        public void print_md(string md_str) {
            print_html(MarkdownToHtml(md_str ?? string.Empty));
        }

        public void print_image(string image_path) {
            print_html(string.Format("<span><img src=\"file:///{0}\"></span>", image_path));
        }

        public void insert_divider(string level = "") {
            print_md(string.Format("{0}\n-----", level ?? string.Empty));
        }

        public void next_page() {
            print_html("<div class=\"nextpage\"></div><div>&nbsp</div>");
        }

        public void print_table(object table_data, object columns = null, object formats = null, string title = "", string last_line_style = "") {
            var rows = PythonTableData.ToRows(table_data);
            if (rows.Count == 0) {
                return;
            }

            if (!string.IsNullOrEmpty(last_line_style))
                add_style(string.Format("tr:last-child {{ {0} }}", last_line_style));

            if (!string.IsNullOrEmpty(title))
                print_md("### " + title);

            print_md(TableToMarkdown(rows, PythonTableData.ToCells(columns), PythonTableData.ToCells(formats)));
        }

        /// <summary>
        /// Writes the Markdown table that <see cref="print_table"/> renders through <see cref="MarkdownToHtml"/>.
        /// </summary>
        /// <remarks>
        /// Every row has one cell per column of the widest row, empty ones included. A <c>|</c> inside a
        /// header or value, or a Markdown-escaped <c>\|</c>, is written as <c>&amp;#124;</c>, so cell HTML
        /// such as a <c>linkify</c> link keeps its <c>||</c> and the browser still reads a pipe. A line break
        /// is written as <c>&lt;br /&gt;</c>, because a new line would end the row.
        /// </remarks>
        internal static string TableToMarkdown(List<List<string>> rows, List<string> headers, List<string> formats) {
            var maxCols = 0;
            foreach (var row in rows)
                maxCols = Math.Max(maxCols, row.Count);

            var md = new StringBuilder();
            md.Append("|");
            for (var idx = 0; idx < maxCols; idx++)
                md.Append(EscapeTableCell(idx < headers.Count ? headers[idx] : string.Empty) + "|");
            md.AppendLine();

            md.Append("|");
            for (var idx = 0; idx < maxCols; idx++)
                md.Append(":---|");
            md.AppendLine();

            foreach (var row in rows) {
                md.Append("|");
                for (var idx = 0; idx < maxCols; idx++) {
                    var value = idx < row.Count ? row[idx] : string.Empty;
                    if (idx < formats.Count && !string.IsNullOrEmpty(formats[idx]))
                        value = ApplyFormat(formats[idx], value);
                    md.Append(EscapeTableCell(value) + "|");
                }
                md.AppendLine();
            }

            return md.ToString();
        }

        private static string EscapeTableCell(string value) {
            return Regex.Replace(value ?? string.Empty, @"\r\n|\r|\n", "<br />")
                .Replace(@"\|", "&#124;")
                .Replace("|", "&#124;");
        }

        public void print_html_table(
            object table_data,
            object columns = null,
            object formats = null,
            string title = "",
            string last_line_style = "",
            object column_head_align_styles = null,
            object column_data_align_styles = null,
            object column_widths = null,
            string column_vertical_border_style = null,
            string table_width_style = null,
            bool repeat_head_as_foot = false,
            bool row_striping = true) {
            var rows = PythonTableData.ToRows(table_data);
            var emptyTableWarning = PythonTableData.EmptyTableWarning(rows);
            if (emptyTableWarning != null) {
                print_md(emptyTableWarning);
                return;
            }

            _tableCounter += 1;
            var tableId = _tableCounter;
            var headers = PythonTableData.ToCells(columns);
            var formatList = PythonTableData.ToCells(formats);
            var headAlign = PythonTableData.ToCells(column_head_align_styles);
            var dataAlign = PythonTableData.ToCells(column_data_align_styles);
            var widths = PythonTableData.ToCells(column_widths);
            var border = string.IsNullOrEmpty(column_vertical_border_style)
                ? string.Empty
                : string.Format(" style='{0}'", column_vertical_border_style);

            if (!row_striping)
                add_style(string.Format("tr.data-row-{0} {{ background-color: #ffffff }}", tableId));
            if (!string.IsNullOrEmpty(last_line_style))
                add_style(string.Format("tr.data-row-{0}:last-child {{ {1} }}", tableId, last_line_style));
            if (!string.IsNullOrEmpty(table_width_style))
                add_style(string.Format(".tab-{0} {{ width:{1} }}", tableId, table_width_style));

            for (var idx = 0; idx < headAlign.Count; idx++)
                add_style(string.Format(".head_title-{0}-{1} {{ text-align:{2} }}", tableId, idx, headAlign[idx]));
            for (var idx = 0; idx < dataAlign.Count; idx++)
                add_style(string.Format(".data_cell-{0}-{1} {{ text-align:{2} }}", tableId, idx, dataAlign[idx]));

            var html = new StringBuilder();
            html.AppendFormat("<table class='tab-{0}'>", tableId);
            if (widths.Count > 0) {
                html.Append("<colgroup>");
                foreach (var width in widths)
                    html.AppendFormat("<col style='width: {0}'>", width);
                html.Append("</colgroup>");
            }

            var headerHtml = BuildHtmlTableHeader(headers, tableId, border);
            html.Append(headerHtml);
            html.Append("<tbody>");
            foreach (var row in rows) {
                html.AppendFormat("<tr class='data-row-{0}'>", tableId);
                for (var idx = 0; idx < row.Count; idx++) {
                    var value = row[idx];
                    if (idx < formatList.Count && !string.IsNullOrEmpty(formatList[idx]))
                        value = ApplyFormat(formatList[idx], value);
                    html.AppendFormat("<td class='data_cell-{0}-{1}'{2}>{3}</td>", tableId, idx, border, value);
                }
                html.Append("</tr>");
            }

            if (repeat_head_as_foot && headers.Count > 0)
                html.Append(headerHtml);
            html.Append("</tbody></table>");

            if (!string.IsNullOrEmpty(title))
                print_md("### " + title);
            print_html(html.ToString());
        }

        public string get_head_html() {
            return window.GetHeadHtml();
        }

        public void inject_to_head(string element_tag, string element_contents, object attribs = null) {
            InjectElement("head", element_tag, element_contents, attribs);
        }

        public void inject_to_body(string element_tag, string element_contents, object attribs = null) {
            InjectElement("body", element_tag, element_contents, attribs);
        }

        public void inject_script(string script_code, object attribs = null, bool body = false) {
            if (body)
                inject_to_body("script", script_code, attribs);
            else
                inject_to_head("script", script_code, attribs);
        }

        public void add_style(string style_code, object attribs = null) {
            inject_to_head("style", style_code, attribs);
        }

        private void InjectElement(string targetName, string elementTag, string contents, object attribs) {
            output_stream.Flush();
            var attribsDict = PythonTableData.ToDictionary(attribs);
            window.InjectHtmlElement(targetName, elementTag, contents ?? string.Empty, attribsDict);
        }

        internal static string MarkdownToHtml(string markdown) {
            var html = new StringBuilder();
            var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var inList = false;

            for (var i = 0; i < lines.Length; i++) {
                var line = lines[i].TrimEnd();
                if (string.IsNullOrWhiteSpace(line)) {
                    if (inList) {
                        html.Append("</ul>");
                        inList = false;
                    }
                    continue;
                }

                if (line.Trim('-') == string.Empty && line.Length >= 3) {
                    if (inList) {
                        html.Append("</ul>");
                        inList = false;
                    }
                    html.Append("<hr />");
                    continue;
                }

                if (line.StartsWith("#")) {
                    if (inList) {
                        html.Append("</ul>");
                        inList = false;
                    }
                    var level = 0;
                    while (level < line.Length && line[level] == '#')
                        level++;
                    level = Math.Min(Math.Max(level, 1), 6);
                    html.AppendFormat("<h{0}>{1}</h{0}>", level, InlineMarkdown(line.Substring(level).Trim()));
                    continue;
                }

                if (line.StartsWith("- ") || line.StartsWith("* ")) {
                    if (!inList) {
                        html.Append("<ul>");
                        inList = true;
                    }
                    html.AppendFormat("<li>{0}</li>", InlineMarkdown(line.Substring(2).Trim()));
                    continue;
                }

                if (line.StartsWith("|") && line.EndsWith("|")) {
                    if (inList) {
                        html.Append("</ul>");
                        inList = false;
                    }
                    var tableEnd = i;
                    while (tableEnd + 1 < lines.Length) {
                        var next = lines[tableEnd + 1].Trim();
                        if (!string.IsNullOrWhiteSpace(next) && next.StartsWith("|"))
                            tableEnd++;
                        else
                            break;
                    }
                    html.Append(MarkdownTableToHtml(lines, i, tableEnd));
                    i = tableEnd;
                    continue;
                }

                if (inList) {
                    html.Append("</ul>");
                    inList = false;
                }
                html.AppendFormat("<p>{0}</p>", InlineMarkdown(line));
            }

            if (inList)
                html.Append("</ul>");

            return html.ToString();
        }

        private static string MarkdownTableToHtml(string[] lines, int startIndex, int endIndex) {
            var rows = new List<string[]>();
            var aligns = new List<string>();
            var alignmentIndex = AlignmentRowIndex(lines, startIndex, endIndex);
            for (var i = startIndex; i <= endIndex; i++) {
                var trimmed = lines[i].Trim();
                if (!(trimmed.StartsWith("|") && trimmed.EndsWith("|")))
                    continue;
                var cells = SplitTableRow(trimmed);
                if (i == alignmentIndex) {
                    foreach (var spec in cells) {
                        var s = spec.Trim();
                        var left = s.StartsWith(":");
                        var right = s.EndsWith(":");
                        if (left && right)
                            aligns.Add("center");
                        else if (right)
                            aligns.Add("right");
                        else if (left)
                            aligns.Add("left");
                        else
                            aligns.Add(string.Empty);
                    }
                    continue;
                }
                rows.Add(cells);
            }

            if (rows.Count == 0)
                return string.Empty;

            var html = new StringBuilder("<table>");
            var headerCells = rows[0];
            if (!Array.TrueForAll(headerCells, string.IsNullOrWhiteSpace)) {
                html.Append("<thead><tr>");
                for (var idx = 0; idx < headerCells.Length; idx++)
                    html.AppendFormat("<th{0}>{1}</th>", AlignAttr(aligns, idx), InlineMarkdown(headerCells[idx].Trim()));
                html.Append("</tr></thead>");
            }
            html.Append("<tbody>");
            for (var rowIdx = 1; rowIdx < rows.Count; rowIdx++) {
                html.Append("<tr>");
                var cells = rows[rowIdx];
                for (var idx = 0; idx < cells.Length; idx++)
                    html.AppendFormat("<td{0}>{1}</td>", AlignAttr(aligns, idx), InlineMarkdown(cells[idx].Trim()));
                html.Append("</tr>");
            }
            html.Append("</tbody></table>");
            return html.ToString();
        }

        private static string[] SplitTableRow(string row) {
            var inner = row.Substring(1);
            if (inner.EndsWith("|"))
                inner = inner.Substring(0, inner.Length - 1);
            return inner.Split('|');
        }

        private static int AlignmentRowIndex(string[] lines, int startIndex, int endIndex) {
            var secondIndex = startIndex + 1;
            if (secondIndex <= endIndex && IsAlignmentRow(lines[secondIndex]))
                return secondIndex;
            return IsAlignmentRow(lines[startIndex]) ? startIndex : -1;
        }

        private static bool IsAlignmentRow(string line) {
            var row = line.Trim();
            return row.EndsWith("|")
                && Array.TrueForAll(SplitTableRow(row), cell => Regex.IsMatch(cell, @"^\s*:?-+:?\s*$"));
        }

        private static string AlignAttr(List<string> aligns, int idx) {
            if (idx < aligns.Count && !string.IsNullOrEmpty(aligns[idx]))
                return string.Format(" style='text-align:{0}'", aligns[idx]);
            return string.Empty;
        }

        private static string InlineMarkdown(string text) {
            var links = new List<string>();
            // links are converted first so emphasis patterns never touch urls
            var encoded = Regex.Replace(
                (text ?? string.Empty).Replace(LinkPlaceholderMark, string.Empty),
                @"\[([^\]]+)\]\(([^)\s""']+)(?:\s+""[^""]*"")?\)",
                match => {
                    links.Add(string.Format(
                        "<a href=\"{0}\" style=\"color:#f39c12;\">{1}</a>",
                        WebUtility.HtmlEncode(WebUtility.HtmlDecode(match.Groups[2].Value)),
                        EmphasisAndCode(match.Groups[1].Value)));
                    return LinkPlaceholderMark + (links.Count - 1).ToString(CultureInfo.InvariantCulture) + LinkPlaceholderMark;
                });
            encoded = EmphasisAndCode(encoded);
            return Regex.Replace(
                encoded,
                LinkPlaceholderMark + @"(\d+)" + LinkPlaceholderMark,
                match => links[int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)]);
        }

        private const string LinkPlaceholderMark = "\u0000";

        private static string EmphasisAndCode(string text) {
            var encoded = Regex.Replace(text, @"\*\*(.+?)\*\*", "<strong>$1</strong>");
            encoded = Regex.Replace(encoded, @"__(.+?)__", "<strong>$1</strong>");
            encoded = Regex.Replace(encoded, @"\*(.+?)\*", "<em>$1</em>");
            encoded = Regex.Replace(encoded, @"(?<!\w)_(.+?)_(?!\w)", "<em>$1</em>");
            return Regex.Replace(encoded, @"`(.+?)`", "<code>$1</code>");
        }

        private static string BuildHtmlTableHeader(List<string> columns, int tableUid, string borderStyle) {
            if (columns.Count == 0)
                return string.Empty;

            var html = new StringBuilder();
            html.AppendFormat("<thead><tr{0}>", borderStyle);
            for (var idx = 0; idx < columns.Count; idx++)
                html.AppendFormat("<th class='head_title-{0}-{1}' align='left'>{2}</th>", tableUid, idx, columns[idx]);
            html.Append("</tr></thead>");
            return html.ToString();
        }

        private static string ApplyFormat(string format, string value) {
            if (string.IsNullOrEmpty(format))
                return value;

            try {
                if (format.Contains("{}"))
                    return format.Replace("{}", value);
                return string.Format(format, value);
            }
            catch {
                return value;
            }
        }
    }

    public class ScriptOutputTarget : TargetWithLayout {
        [ThreadStatic]
        private static bool _emitting;

        protected override void Write(LogEventInfo logEvent) {
            // Funnel loader/NLog records through the single logging chokepoint so they
            // reach the console AND disk uniformly, instead of writing straight to the
            // output window (which dropped records whenever the window wasn't ready and
            // never persisted to the runtime log). The guard prevents recursion if the
            // forwarding path emits its own NLog records on this thread.
            if (_emitting)
                return;

            _emitting = true;
            try {
                ScriptLoggerService.GetDefault().Log(
                    logEvent.LoggerName,
                    MapLevel(logEvent.Level),
                    logEvent.FormattedMessage,
                    allowWindowCreation: false);
            }
            catch { }
            finally {
                _emitting = false;
            }
        }

        private static int MapLevel(LogLevel level) {
            if (level >= LogLevel.Fatal)
                return (int)ScriptLogLevel.Critical;
            if (level >= LogLevel.Error)
                return (int)ScriptLogLevel.Error;
            if (level >= LogLevel.Warn)
                return (int)ScriptLogLevel.Warning;
            if (level >= LogLevel.Info)
                return (int)ScriptLogLevel.Info;
            return (int)ScriptLogLevel.Debug;
        }
    }
}
