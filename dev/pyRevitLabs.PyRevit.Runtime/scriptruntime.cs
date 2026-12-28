using System;
using System.Collections.Generic;
using System.IO;

using Autodesk.Revit.UI;
using Autodesk.Revit.DB;
using Autodesk.Revit.ApplicationServices;

using pyRevitLabs.Common;
using pyRevitLabs.PyRevit;
using pyRevitLabs.Json.Linq;
using pyRevitLabs.NLog;

namespace PyRevitLabs.PyRevit.Runtime {
    public enum ScriptRuntimeType {
        ExternalCommand,
        EventHandler,
    }

    public class ScriptRuntimeConfigs : IDisposable {
        private object _eventSender = null;
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();

        public ControlledApplication ControlledApp { get; set; }
        public Application App { get; set; }
        public UIControlledApplication UIControlledApp { get; set; }
        public UIApplication UIApp { get; set; }

        public ExternalCommandData CommandData { get; set; }
        public ElementSet SelectedElements { get; set; }

        public List<string> SearchPaths { get; set; }
        public List<string> Arguments { get; set; }
        public IDictionary<string, object> Variables { get; set; }
        public string LogFilePath { get; set; }
        public bool SuppressOutput { get; set; }
        internal Action<string> LogSink { get; set; }

        public object EventSender {
            get { return _eventSender; }
            set {
                if (value != null) {
                    // detemine sender type
                    if (value.GetType() == typeof(UIControlledApplication))
                        _eventSender = (UIControlledApplication)value;
                    else if (value.GetType() == typeof(UIApplication))
                        _eventSender = (UIApplication)value;
                    else if (value.GetType() == typeof(ControlledApplication))
                        _eventSender = (ControlledApplication)value;
                    else if (value.GetType() == typeof(Application))
                        _eventSender = (Application)value;
                }
            }
        }
        public object EventArgs { get; set; }

        public string EngineConfigs;

        public bool RefreshEngine;
        public bool ConfigMode;
        public bool DebugMode;
        public bool ExecutedFromUI;

        /// <summary>
        /// When set, the engine cache key (<see cref="ScriptEngine.TypeId"/>) ignores
        /// <see cref="ScriptData.CommandExtension"/> so every caller that opts in shares one
        /// engine for the lifetime of the current session load, instead of each getting its own.
        /// Used by the C# session loader for its own trusted entry/startup scripts; regular
        /// command execution never sets this and keeps today's per-extension engine caching.
        /// </summary>
        public bool SharedSessionEngine;

        public void Dispose() {
            CommandData = null;
            SelectedElements = null;
            SearchPaths = null;
            Arguments = null;
            Variables = null;
            LogFilePath = null;
            SuppressOutput = false;
            EventSender = null;
            EventArgs = null;
        }
    }

    public class ScriptRuntime : IDisposable {
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();
        private const string ConfigScriptTitlePostfix = "\u25CF";

        // app handles
        private UIApplication _uiApp = null;
        private Application _app = null;

        // output stream
        private WeakReference<ScriptConsole> _scriptOutput = new WeakReference<ScriptConsole>(null);
        private WeakReference<ScriptIO> _outputStream = new WeakReference<ScriptIO>(null);
        private ScriptOutput _outputService;

        // dict for command result data
        private Dictionary<string, string> _resultsDict = null;

        public ScriptRuntime(ScriptData scriptData, ScriptRuntimeConfigs scriptRuntimeCfg) {
            // setup a new id and timestamp
            ExecId = CommonUtils.NewShortUUID();
            ExecTimestamp = Telemetry.GetTelemetryTimeStamp();

            ScriptOutputUi.CaptureHostUiThread();

            // set data
            ScriptData = scriptData;
            ScriptRuntimeConfigs = scriptRuntimeCfg;

            //env
            // get the state of variables before command execution; the command could potentially change the values
            EnvDict = new EnvDictionary();

            // apply application override hooks if given
            if (ScriptRuntimeConfigs.ControlledApp != null)
                ControlledApp = ScriptRuntimeConfigs.ControlledApp;
            if (ScriptRuntimeConfigs.App != null)
                App = ScriptRuntimeConfigs.App;
            if (ScriptRuntimeConfigs.UIControlledApp != null)
                UIControlledApp = ScriptRuntimeConfigs.UIControlledApp;
            if (ScriptRuntimeConfigs.UIApp != null)
                UIApp = ScriptRuntimeConfigs.UIApp;

            // determine event sender type
            if (ScriptRuntimeConfigs.EventSender != null) {
                // detemine sender type
                if (ScriptRuntimeConfigs.EventSender.GetType() == typeof(UIControlledApplication))
                    UIControlledApp = (UIControlledApplication)ScriptRuntimeConfigs.EventSender;
                else if (ScriptRuntimeConfigs.EventSender.GetType() == typeof(UIApplication))
                    UIApp = (UIApplication)ScriptRuntimeConfigs.EventSender;
                else if (ScriptRuntimeConfigs.EventSender.GetType() == typeof(ControlledApplication))
                    ControlledApp = (ControlledApplication)ScriptRuntimeConfigs.EventSender;
                else if (ScriptRuntimeConfigs.EventSender.GetType() == typeof(Application))
                    App = (Application)ScriptRuntimeConfigs.EventSender;
            }

            RevitAppResolver.SeedSessionUIApplication(
                ScriptRuntimeConfigs.CommandData != null
                    ? ScriptRuntimeConfigs.CommandData.Application
                    : ScriptRuntimeConfigs.UIApp);

            // prepare results
            ExecutionResult = ScriptExecutorResultCodes.Succeeded;
            TraceMessage = string.Empty;
            _outputService = ScriptOutput.GetForRuntime(this);
        }

        public ScriptData ScriptData { get; private set; }
        public ScriptRuntimeConfigs ScriptRuntimeConfigs { get; private set; }
        public bool IsDisposed { get; private set; }
        public ScriptLoggerService LoggerService =>
            ScriptLoggerService.GetForRuntime(this);
        internal ScriptOutput ExistingOutputService => _outputService;
        public ScriptOutput OutputService {
            get {
                if (_outputService == null)
                    _outputService = ScriptOutput.GetForRuntime(this);
                return _outputService;
            }
        }

        // target script
        public string ScriptSourceFile {
            get {
                if (ScriptRuntimeConfigs.ConfigMode && (ScriptData.ConfigScriptPath != null || ScriptData.ConfigScriptPath != string.Empty))
                    return ScriptData.ConfigScriptPath;
                else
                    return ScriptData.ScriptPath;
            }
        }

        public string ScriptSourceFileSignature {
            get {
                return CommonUtils.GetFileSignature(ScriptSourceFile);
            }
        }

        public ScriptRuntimeType RuntimeType {
            get {
                if (ScriptRuntimeConfigs.EventSender != null || ScriptRuntimeConfigs.EventArgs != null)
                    return ScriptRuntimeType.EventHandler;

                return ScriptRuntimeType.ExternalCommand;
            }
        }

        public ScriptEngineType EngineType {
            get {
                // determine engine necessary to run this script
                var engineTypeFromConfig = GetEngineTypeFromConfigs();
                if (engineTypeFromConfig != null)
                    return engineTypeFromConfig.Value;


                if (PyRevitScript.IsType(ScriptSourceFile, PyRevitScriptTypes.Python)) {
                    string firstLine = "";
                    if (File.Exists(ScriptSourceFile)) {
                        using (StreamReader reader = new StreamReader(ScriptSourceFile)) {
                            firstLine = reader.ReadLine();

                            if (firstLine != null && (firstLine.Contains("python3") || firstLine.Contains("cpython")))
                                return ScriptEngineType.CPython;
                            else
                                return ScriptEngineType.IronPython;
                        }
                    }
                }

                else if (PyRevitScript.IsType(ScriptSourceFile, PyRevitScriptTypes.CSharp)) {
                    return ScriptEngineType.CSharp;
                }

                else if (PyRevitScript.IsType(ScriptSourceFile, PyRevitScriptTypes.VisualBasic)) {
                    return ScriptEngineType.VisualBasic;
                }

                else if (PyRevitScript.IsType(ScriptSourceFile, PyRevitScriptTypes.Ruby)) {
                    return ScriptEngineType.IronRuby;
                }

                else if (PyRevitScript.IsType(ScriptSourceFile, PyRevitScriptTypes.Dynamo)) {
                    return ScriptEngineType.DynamoBIM;
                }

                else if (PyRevitScript.IsType(ScriptSourceFile, PyRevitScriptTypes.Grasshopper)) {
                    return ScriptEngineType.Grasshopper;
                }

                else if (PyRevitScript.IsType(ScriptSourceFile, PyRevitScriptTypes.RevitFamily)) {
                    return ScriptEngineType.Content;
                }

                if (ScriptData.CommandBundle != null) {
                    if (PyRevitBundle.IsType(ScriptData.CommandBundle, PyRevitBundleTypes.InvokeButton)) {
                        return ScriptEngineType.Invoke;
                    }
                    else if (PyRevitBundle.IsType(ScriptData.CommandBundle, PyRevitBundleTypes.URLButton)) {
                        return ScriptEngineType.HyperLink;
                    }
                }

                // if the script is deleted during runtime
                // ScriptSourceFile with be "" and runtime can not determine
                // the engine type
                return ScriptEngineType.Unknown;
            }
        }

        private ScriptEngineType? GetEngineTypeFromConfigs() {
            // Parse engine configs JSON to extract explicit engine type
            // Format: {"type":"CPython",...} or {"type":"IronPython",...}
            try {
                if (string.IsNullOrEmpty(ScriptRuntimeConfigs?.EngineConfigs))
                    return null;

                // Parse JSON using pyRevitLabs.Json (Newtonsoft.Json fork)
                var json = JObject.Parse(ScriptRuntimeConfigs.EngineConfigs);
                var engineTypeName = json["type"]?.Value<string>();

                if (string.IsNullOrEmpty(engineTypeName))
                    return null;

                // Only honor Python engine overrides for Python scripts
                if (!PyRevitScript.IsType(ScriptSourceFile, PyRevitScriptTypes.Python))
                    return null;

                // Map string to ScriptEngineType enum
                if (engineTypeName.Equals("CPython", StringComparison.OrdinalIgnoreCase))
                    return ScriptEngineType.CPython;

                if (engineTypeName.Equals("IronPython", StringComparison.OrdinalIgnoreCase)) {
                    // Backward-compat: older command generators always injected
                    // "type":"IronPython" even when user did not explicitly set it.
                    // In that case, allow runtime shebang detection to pick engine.
                    var typeExplicit = json["type_explicit"]?.Value<bool?>() ?? false;
                    if (!typeExplicit)
                        return null;

                    return ScriptEngineType.IronPython;
                }

                return null;
            }
            catch (Exception ex) {
                logger.Error(ex, "Failed to parse engine configs JSON: {0}", ScriptRuntimeConfigs.EngineConfigs);
                return null;
            }
        }

        public string EngineVersion {
            get {
                switch (EngineType) {
                    case ScriptEngineType.IronPython: return EnvDict.PyRevitIPYVersion;
                    case ScriptEngineType.CPython: return EnvDict.PyRevitCPYVersion;
                    case ScriptEngineType.CSharp: return EnvDict.PyRevitVersion;
                    case ScriptEngineType.Invoke: return EnvDict.PyRevitVersion;
                    case ScriptEngineType.VisualBasic: return EnvDict.PyRevitVersion;
                    case ScriptEngineType.IronRuby: return EnvDict.PyRevitVersion;
                    case ScriptEngineType.DynamoBIM: return EnvDict.PyRevitVersion;
                    case ScriptEngineType.Grasshopper: return EnvDict.PyRevitVersion;
                    case ScriptEngineType.Content: return EnvDict.PyRevitVersion;
                    default: return EnvDict.PyRevitVersion;
                }
            }
        }

        public Autodesk.Windows.RibbonItem UIControl {
            get {
                return ((UIFramework.RevitRibbonControl)Autodesk.Windows.ComponentManager.Ribbon).findRibbonItem(ScriptData.CommandControlId, false);
            }
        }

        /// <summary>
        /// The localized title of the command's ribbon button, in one line and without the
        /// config script dot; the command name for a command without a button.
        /// </summary>
        /// <remarks>Warning: reads the ribbon, so call it on the host's UI thread only.</remarks>
        public string CommandTitle {
            get {
                var text = string.IsNullOrEmpty(ScriptData.CommandControlId) ? null : UIControl?.Text;
                if (text == null)
                    return ScriptData.CommandName;
                var words = text.Replace(ConfigScriptTitlePostfix, string.Empty)
                    .Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                return words.Length > 0 ? string.Join(" ", words) : ScriptData.CommandName;
            }
        }

        // environment
        // pyrevit
        public EnvDictionary EnvDict { get; set; }

        public string PyRevitVersion {
            get {
                return EnvDict.PyRevitVersion;
            }
        }

        public string CloneName {
            get {
                return EnvDict.PyRevitClone;
            }
        }

        public string SessionUUID {
            get {
                return EnvDict.SessionUUID;
            }
        }

        // revit
        public string DocumentName {
            get {
                var uidoc = ActiveUIDocument;
                if (uidoc != null)
                    return uidoc.Document.Title;
                else
                    return string.Empty;
            }
        }

        public string DocumentPath {
            get {
                var uidoc = ActiveUIDocument;
                if (uidoc != null)
                    return uidoc.Document.PathName;
                else
                    return string.Empty;
            }
        }

        public ControlledApplication ControlledApp { get; set; }

        public Application App {
            get {
                if (ScriptRuntimeConfigs.CommandData != null)
                    return ScriptRuntimeConfigs.CommandData.Application.Application;
                else if (UIApp != null)
                    return UIApp.Application;
                else if (_app != null)
                    return _app;
                return null;
            }

            set {
                _app = value;
            }
        }

        public UIControlledApplication UIControlledApp { get; set; }

        /// <summary>
        /// The active <see cref="UIDocument"/> behind <see cref="UIApp"/>, or
        /// <c>null</c> when there is no usable UI document.
        /// </summary>
        /// <remarks>
        /// <b>Invariant:</b> never throws. Because <see cref="UIApp"/> is resolved
        /// for DB-only event hooks too, <c>UIApp.ActiveUIDocument</c> can now raise
        /// there where it used to be unreachable behind a null handle. Revit
        /// refusing an active document is the same condition as there not being
        /// one, so every consumer goes through here instead of reading
        /// <c>UIApp.ActiveUIDocument</c> directly.
        /// </remarks>
        public UIDocument ActiveUIDocument {
            get {
                try {
                    return UIApp != null ? UIApp.ActiveUIDocument : null;
                }
                catch (Exception ex) {
                    logger.Debug("No active UIDocument available | {0}", ex.Message);
                    return null;
                }
            }
        }

        /// <summary>
        /// UI application handle for this runtime, resolved from whichever
        /// application handle the runtime was handed. This is the value the
        /// <c>__revit__</c> builtin carries, so it is always a
        /// <see cref="UIApplication"/> or <c>null</c> - never a bare
        /// <see cref="Application"/>, <see cref="ControlledApplication"/> or
        /// <see cref="UIControlledApplication"/>.
        /// </summary>
        /// <remarks>
        /// <b>Warning:</b> in a DB-only <c>Application_*</c> event hook the handle
        /// is resolved by wrapping the event's <see cref="Application"/>, which
        /// Revit may leave without an <c>ActiveUIDocument</c> for the duration of
        /// the event. The handle is live regardless, and
        /// <see cref="ScriptRuntimeConfigs.EventSender"/> still holds the raw
        /// sender.
        ///
        /// <para>The resolved handle is cached for the lifetime of the runtime and
        /// is not re-resolved once the runtime is disposed. Null when no UI
        /// application can be reached, including before a session handle has
        /// been seeded during host startup.</para>
        /// </remarks>
        public UIApplication UIApp {
            get {
                if (ScriptRuntimeConfigs.CommandData != null)
                    return ScriptRuntimeConfigs.CommandData.Application;

                if (_uiApp == null && !IsDisposed)
                    _uiApp = RevitAppResolver.GetUIApplication(
                        (object)UIControlledApp ?? (object)ControlledApp ?? _app);

                return _uiApp;
            }

            set {
                _uiApp = value;
            }
        }

        // output
        /// <summary>
        /// This runtime's output window, created on first use.
        /// </summary>
        /// <remarks>
        /// Warning: returns null on any thread but the host's UI thread, whatever the state of the
        /// window. A <see cref="ScriptConsole"/> is WPF, so both constructing one and calling into
        /// one is illegal off that thread, and unhandled there it takes Revit down. Callers that
        /// run on background threads - the Routes HTTP workers, script-spawned threads - must treat
        /// null as "no window" and let <see cref="ScriptIO"/> buffer and hand the text over.
        /// <para>
        /// <see cref="ScriptOutputUiGate.CaptureHostUiThread"/> runs in this runtime's constructor
        /// because a runtime is only ever constructed on the host's UI thread; that is what lets
        /// the gate tell the UI thread apart from a worker.
        /// </para>
        /// </remarks>
        public ScriptConsole OutputWindow {
            get {
                if (!ScriptOutputUi.MayCreateOutputUi) {
                    ReportOutputUiUnavailable();
                    return null;
                }

                if (ScriptOutput.IsStartupRuntime(this)) {
                    ScriptOutput.ConfigureForRuntime(this);
                    return TrackOutputWindow(
                        ScriptOutput.GetDefault(UIApp, ScriptRuntimeConfigs.DebugMode).window);
                }

                ScriptConsole output;
                var re = _scriptOutput.TryGetTarget(out output);
                if (re && output != null && !output.ClosedByUser)
                    return TrackOutputWindow(output);
                var newOutput = new ScriptConsole(ScriptRuntimeConfigs.DebugMode, UIApp);
                newOutput.OutputTitle = CommandTitle;
                newOutput.OutputId = ScriptData.CommandUniqueId;
                newOutput.AppVersion = string.Format(
                    "{0}:{1}:{2}",
                    EnvDict.PyRevitVersion,
                    EngineType == ScriptEngineType.CPython ? EnvDict.PyRevitCPYVersion : EnvDict.PyRevitIPYVersion,
                    EnvDict.RevitVersion
                    );

                _scriptOutput = new WeakReference<ScriptConsole>(newOutput);
                return TrackOutputWindow(newOutput);
            }
        }

        private ScriptConsole TrackOutputWindow(ScriptConsole output) {
            _outputService?.TrackRuntimeWindow(output);
            return output;
        }

        /// <summary>
        /// The window a background hand-off may render into, without resurrecting one the user
        /// closed: <see cref="OutputWindow"/> builds a replacement, which would reopen it on the
        /// next write from a thread that is not the host UI thread.
        /// </summary>
        /// <returns>The window to render into, or null when the user closed it.</returns>
        public ScriptConsole OpenOutputWindow {
            get {
                if (!ScriptOutputUi.MayCreateOutputUi) {
                    ReportOutputUiUnavailable();
                    return null;
                }

                ScriptConsole output;
                var re = _scriptOutput.TryGetTarget(out output);
                if (!re || output == null)
                    return OutputWindow;
                return output.ClosedByUser ? null : TrackOutputWindow(output);
            }
        }

        private int _outputUiUnavailableReported;

        /// <summary>
        /// Record, once per runtime, that output arrived from a thread that may not touch the
        /// output window. Goes to the runtime log only: the record is about the output path
        /// failing, so it must not try to use it.
        /// </summary>
        private void ReportOutputUiUnavailable() {
            if (System.Threading.Interlocked.Exchange(ref _outputUiUnavailableReported, 1) != 0)
                return;

            ScriptOutputUiLog.Warn(
                "Output for runtime {0} ('{1}') was produced on {2} and is not shown in an output "
                    + "window; it is written to the runtime log instead. The output console is WPF "
                    + "and can only be created on the host UI thread.",
                ExecId,
                ScriptData?.CommandName,
                ScriptOutputUi.DescribeCallingThread());
        }

        public ScriptIO OutputStream {
            get {
                // get ScriptOutputStream from the weak reference
                ScriptIO outputStream;
                var re = _outputStream.TryGetTarget(out outputStream);
                if (re && outputStream != null)
                    return outputStream;
                else {
                    // Setup the output stream
                    ScriptIO newStream = new ScriptIO(this);
                    _outputStream = new WeakReference<ScriptIO>(newStream);
                    return newStream;
                }
            }
        }

        // execution
        public string ExecId { get; private set; }

        public string ExecTimestamp { get; private set; }

        public int ExecutionResult { get; set; }

        public string TraceMessage { get; set; }

        public Dictionary<string, string> GetResultsDictionary() {
            if (_resultsDict == null)
                _resultsDict = new Dictionary<string, string>();

            return _resultsDict;
        }

        // disposal
        public void Dispose() {
            IsDisposed = true;
            UIControlledApp = null;
            ControlledApp = null;
            _uiApp = null;
            _app = null;
            _scriptOutput = new WeakReference<ScriptConsole>(null);
            _outputStream = new WeakReference<ScriptIO>(null);
            _resultsDict = null;
        }
    }
}
