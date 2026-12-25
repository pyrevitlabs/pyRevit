// Copyright (c) 2010 Joe Moorhouse

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Microsoft.Scripting.Hosting.Shell;
using System.Windows.Input;
using Microsoft.Scripting;
using Microsoft.Scripting.Hosting;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Document;
using Style = Microsoft.Scripting.Hosting.Shell.Style;

namespace PythonConsoleControl
{
    public delegate void ConsoleInitializedEventHandler(object sender, EventArgs e);

    /// <summary>
    /// Interactive Python console with command history and completion.
    /// </summary>
    public class PythonConsole : IConsole, IDisposable
    {

        Action<Action> commandDispatcher;
        public Action<Action> GetCommandDispatcherSafe()
        {
            if (commandDispatcher == null)
            {
                try
                {
                    var languageContext = Microsoft.Scripting.Hosting.Providers.HostingHelpers.GetLanguageContext(commandLine.ScriptScope.Engine);
                    var pythonContext = (IronPython.Runtime.PythonContext)languageContext;
                    commandDispatcher = pythonContext.GetSetCommandDispatcher(null);
                    pythonContext.GetSetCommandDispatcher(commandDispatcher);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("Failed to get dispatcher: " + ex.Message);
                    commandDispatcher = action => action();
                }
            }
            return commandDispatcher;
        }

        bool allowFullAutocompletion = true;
        public bool AllowFullAutocompletion
        {
            get { return allowFullAutocompletion; }
            set { allowFullAutocompletion = value; }
        }

        bool disableAutocompletionForCallables = true;
        public bool DisableAutocompletionForCallables
        {
            get { return disableAutocompletionForCallables; }
            set
            {
                if (textEditor.CompletionProvider != null) textEditor.CompletionProvider.ExcludeCallables = value;
                disableAutocompletionForCallables = value;
            }
        }

        bool allowCtrlSpaceAutocompletion = true;
        public bool AllowCtrlSpaceAutocompletion
        {
            get { return allowCtrlSpaceAutocompletion; }
            set { allowCtrlSpaceAutocompletion = value; }
        }

        PythonTextEditor textEditor;
        int lineReceivedEventIndex = 0;
        ManualResetEvent lineReceivedEvent = new ManualResetEvent(false);
        ManualResetEvent disposedEvent = new ManualResetEvent(false);
        WaitHandle[] waitHandles;
        int promptLength = 4;
        List<string> previousLines = new List<string>();
        CommandLine commandLine;
        CommandLineHistory commandLineHistory = new CommandLineHistory();

        bool executing => execution.IsRunning;
        readonly PythonExecution execution = new PythonExecution { FlushStreamsAfterRun = true };
        int disposed;

        // The dedicated dispatcher allows commands to be interrupted without blocking the REPL or control.
        Thread dispatcherThread;
        public Dispatcher dispatcher;
        Dispatcher ownedDispatcher;

        string scriptText = String.Empty;
        bool consoleInitialized = false;
        string prompt;

        public event ConsoleInitializedEventHandler ConsoleInitialized;

        public ScriptScope ScriptScope
        {
            get { return commandLine.ScriptScope; }
        }

        public PythonConsole(PythonTextEditor textEditor, CommandLine commandLine)
        {
            using var dispatcherReady = new ManualResetEventSlim();
            waitHandles = new WaitHandle[] { lineReceivedEvent, disposedEvent };

            this.commandLine = commandLine;
            this.textEditor = textEditor;
            textEditor.CompletionProvider = new PythonConsoleCompletionDataProvider(commandLine) { ExcludeCallables = disableAutocompletionForCallables };
            textEditor.PreviewKeyDown += textEditor_PreviewKeyDown;
            textEditor.TextEntering += textEditor_TextEntering;
            dispatcherThread = new Thread(() =>
            {
                dispatcher = Dispatcher.CurrentDispatcher;
                ownedDispatcher = dispatcher;
                dispatcherReady.Set();
                DispatcherThreadStartingPoint();
            });
            dispatcherThread.SetApartmentState(ApartmentState.STA);
            dispatcherThread.IsBackground = true;
            dispatcherThread.Start();
            dispatcherReady.Wait();

            prompt = ">>> ";

            this.textEditor.textArea.Dispatcher.Invoke(new Action(delegate()
            {
                CommandBinding pasteBinding = null;
                execution.StopWindow = new PythonStatementStopWindow();
                this.textEditor.textArea.Loaded += TextEditorLoaded;
                TextEditorLoaded(null, null);
                CommandBinding copyBinding = null;
                CommandBinding cutBinding = null;
                CommandBinding undoBinding = null;
                CommandBinding deleteBinding = null;
                foreach (CommandBinding commandBinding in (this.textEditor.textArea.CommandBindings))
                {
                    if (commandBinding.Command == ApplicationCommands.Paste) pasteBinding = commandBinding;
                    if (commandBinding.Command == ApplicationCommands.Copy) copyBinding = commandBinding;
                    if (commandBinding.Command == ApplicationCommands.Cut) cutBinding = commandBinding;
                    if (commandBinding.Command == ApplicationCommands.Undo) undoBinding = commandBinding;
                    if (commandBinding.Command == ApplicationCommands.Delete) deleteBinding = commandBinding;
                }
                // Replace bindings per control without changing shared command behavior.
                if (pasteBinding != null) this.textEditor.textArea.CommandBindings.Remove(pasteBinding);
                if (copyBinding != null) this.textEditor.textArea.CommandBindings.Remove(copyBinding);
                if (cutBinding != null) this.textEditor.textArea.CommandBindings.Remove(cutBinding);
                if (undoBinding != null) this.textEditor.textArea.CommandBindings.Remove(undoBinding);
                if (deleteBinding != null) this.textEditor.textArea.CommandBindings.Remove(deleteBinding);
                this.textEditor.textArea.CommandBindings.Add(new CommandBinding(ApplicationCommands.Paste, OnPaste, CanPaste));
                this.textEditor.textArea.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, OnCopy, CanCopy));
                this.textEditor.textArea.CommandBindings.Add(new CommandBinding(ApplicationCommands.Cut, PythonEditingCommandHandler.OnCut, CanCut));
                this.textEditor.textArea.CommandBindings.Add(new CommandBinding(ApplicationCommands.Undo, OnUndo, CanUndo));
                this.textEditor.textArea.CommandBindings.Add(new CommandBinding(ApplicationCommands.Delete, PythonEditingCommandHandler.OnDelete(ApplicationCommands.NotACommand), CanDeleteCommand));

            }));
            WhenConsoleInitialized(delegate
            {
                SetCommandDispatcher(DispatchCommand);
            });
        }

        void TextEditorLoaded(object sender, RoutedEventArgs args)
        {
            var source = PresentationSource.FromVisual(textEditor.textArea) as System.Windows.Interop.HwndSource;
            execution.StopWindow.SetAnchor(source?.Handle ?? IntPtr.Zero);
        }

        public Action<Action> GetCommandDispatcher()
        {
            var languageContext = Microsoft.Scripting.Hosting.Providers.HostingHelpers.GetLanguageContext(commandLine.ScriptScope.Engine);
            var pythonContext = (IronPython.Runtime.PythonContext)languageContext;
            var result = pythonContext.GetSetCommandDispatcher(null);
            pythonContext.GetSetCommandDispatcher(result);
            return result;
        }

        /// <summary>
        /// Registers the statement dispatcher for this console.
        /// </summary>
        /// <remarks>
        /// Important: register the Revit API dispatcher after the constructor's console-initialized handler; later registrations replace earlier dispatchers.
        /// </remarks>
        public void SetCommandDispatcher(Action<Action> newDispatcher)
        {
            commandDispatcher = newDispatcher;
            var languageContext = Microsoft.Scripting.Hosting.Providers.HostingHelpers.GetLanguageContext(commandLine.ScriptScope.Engine);
            var pythonContext = (IronPython.Runtime.PythonContext)languageContext;
            pythonContext.GetSetCommandDispatcher(command =>
            {
                try
                {
                    execution.Run(ScriptScope.Engine, command, newDispatcher, textEditor.IsInterruptKeyPressed);
                }
                catch (KeyboardInterruptException exception)
                {
                    textEditor.Write(ScriptScope.Engine.GetService<ExceptionOperations>().FormatException(exception) + Environment.NewLine);
                    textEditor.WritePrompt(prompt);
                }
            });
        }

        protected void DispatchCommand(Delegate command)
        {
            if (command != null)
            {
                Exception error = null;
                var operation = dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                {
                    try { command.DynamicInvoke(); }
                    catch (System.Reflection.TargetInvocationException exception) { error = exception.InnerException; }
                    catch (Exception exception) { error = exception; }
                }));
                while (operation.Status != DispatcherOperationStatus.Completed
                    && operation.Status != DispatcherOperationStatus.Aborted)
                    operation.Wait(TimeSpan.FromSeconds(1));
                if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            }
        }

        /// <summary>
        /// Perform action only after the console was initialized.
        /// </summary>
        public void WhenConsoleInitialized(Action action)
        {
            if (consoleInitialized)
            {
                action();
            }
            else
            {
                ConsoleInitialized += (sender, args) => action();
            }
        }

        private void DispatcherThreadStartingPoint()
        {
            if (Volatile.Read(ref disposed) != 0)
            {
                ownedDispatcher.InvokeShutdown();
                return;
            }
            Dispatcher.Run();
        }

        public void SetDispatcher(Dispatcher dispatcher)
        {
            this.dispatcher = dispatcher;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            execution.Dispose();
            disposedEvent.Set();
            Action detachEditor = () =>
            {
                textEditor.textArea.Loaded -= TextEditorLoaded;
                textEditor.PreviewKeyDown -= textEditor_PreviewKeyDown;
                textEditor.TextEntering -= textEditor_TextEntering;
            };
            if (textEditor.textArea.Dispatcher.CheckAccess()) detachEditor();
            else textEditor.textArea.Dispatcher.BeginInvoke(detachEditor);
            ownedDispatcher?.BeginInvoke(new Action(() => ownedDispatcher.InvokeShutdown()), DispatcherPriority.Send);
        }

        internal bool WaitForExit(TimeSpan timeout)
        {
            var stopWindowExited = execution.StopWindow.WaitForExit(TimeSpan.FromSeconds(2));
            if (!dispatcherThread.Join(timeout) || !stopWindowExited) return false;
            lineReceivedEvent.Dispose();
            disposedEvent.Dispose();
            return true;
        }

        public TextWriter Output
        {
            get { return null; }
            set { }
        }

        public TextWriter ErrorOutput
        {
            get { return null; }
            set { }
        }

        #region CommandHandling
        protected void CanPaste(object target, CanExecuteRoutedEventArgs args)
        {
            if (IsInReadOnlyRegion)
            {
                args.CanExecute = false;
            }
            else
                args.CanExecute = true;
        }

        protected void CanCut(object target, CanExecuteRoutedEventArgs args)
        {
            if (!CanDelete)
            {
                args.CanExecute = false;
            }
            else
                PythonEditingCommandHandler.CanCutOrCopy(target, args);
        }

        protected void CanDeleteCommand(object target, CanExecuteRoutedEventArgs args)
        {
            if (!CanDelete)
            {
                args.CanExecute = false;
            }
            else
                PythonEditingCommandHandler.CanDelete(target, args);
        }

        protected void CanUndo(object target, CanExecuteRoutedEventArgs args)
        {
            args.CanExecute = false;
        }

        protected void OnPaste(object target, ExecutedRoutedEventArgs args)
        {
            if (target != textEditor.textArea) return;
            TextArea textArea = textEditor.textArea;
            if (textArea != null && textArea.Document != null)
            {
                Debug.WriteLine(Clipboard.GetText(TextDataFormat.Html));

                string newLine = TextUtilities.GetNewLineFromDocument(textArea.Document, textArea.Caret.Line);
                string text = TextUtilities.NormalizeNewLines(Clipboard.GetText(), newLine);
                string[] commands = text.Split(new String[] { newLine }, StringSplitOptions.None);
                string scriptText = "";
                if (commands.Length > 1)
                {
                    text = newLine;
                    foreach (string command in commands)
                    {
                        text += "... " + command + newLine;
                        scriptText += command.Replace("\t", "   ") + newLine;
                    }
                }

                if (!string.IsNullOrEmpty(text))
                {
                    bool fullLine = textArea.Options.CutCopyWholeLine && Clipboard.ContainsData(LineSelectedType);
                    bool rectangular = Clipboard.ContainsData(RectangleSelection.RectangularSelectionDataType);
                    if (fullLine)
                    {
                        DocumentLine currentLine = textArea.Document.GetLineByNumber(textArea.Caret.Line);
                        if (textArea.ReadOnlySectionProvider.CanInsert(currentLine.Offset))
                        {
                            textArea.Document.Insert(currentLine.Offset, text);
                        }
                    }
                    else if (rectangular && textArea.Selection.IsEmpty)
                    {
                        if (!RectangleSelection.PerformRectangularPaste(textArea, textArea.Caret.Position, text, false))
                            textEditor.Write(text, false, false);
                    }
                    else
                    {
                        textEditor.Write(text, false, false);
                    }
                }
                textArea.Caret.BringCaretToView();
                args.Handled = true;

                if (commands.Length > 1)
                {
                    lock (this.scriptText)
                    {
                        this.scriptText = scriptText;
                    }
                    dispatcher.BeginInvoke(new Action(delegate() { ExecuteStatements(); }));
                }
            }
        }

        protected void OnCopy(object target, ExecutedRoutedEventArgs args)
        {
            if (target != textEditor.textArea) return;
            args.Handled = true;
            HandleCopyShortcut(PythonExecution.InputTimestamp);
        }

        protected void CanCopy(object target, CanExecuteRoutedEventArgs args)
        {
            if (target != textEditor.textArea) return;
            args.CanExecute = executing || textEditor.SelectionLength > 0
                || textEditor.textArea.Options.CutCopyWholeLine;
            args.Handled = true;
        }

        void HandleCopyShortcut(int inputTimestamp)
        {
            if (execution.IsInterruptedInput(inputTimestamp)) return;
            if (textEditor.SelectionLength == 0 && executing)
            {
                execution.Interrupt(inputTimestamp);
            }
            else if (textEditor.SelectionLength > 0)
                PythonEditingCommandHandler.CopySelectedText(textEditor.textArea);
            else if (textEditor.textArea.Options.CutCopyWholeLine)
                PythonEditingCommandHandler.CopyWholeLine(textEditor.textArea,
                    textEditor.textArea.Document.GetLineByNumber(textEditor.textArea.Caret.Line));
        }

        // Clipboard format used by Visual Studio to identify whole-line copies.
        const string LineSelectedType = "MSDEVLineSelect";

        protected void OnUndo(object target, ExecutedRoutedEventArgs args)
        {
        }
        #endregion

        /// <summary>
        /// Executes externally supplied statements.
        /// </summary>
        /// <param name="statements"></param>
        public void RunStatements(string statements)
        {
            MoveToHomePosition();
            lock (this.scriptText)
            {
                this.scriptText = statements;
            }
            dispatcher.BeginInvoke(new Action(delegate() { ExecuteStatements(); }));
        }

        /// <summary>
        /// Executes pending statements on the statement dispatcher.
        /// </summary>
        void ExecuteStatements()
        {
            if (execution.IsRunning)
            {
                textEditor.Write("A Python statement is already running. Interrupt it or wait before running editor code.\r\n");
                return;
            }
            lock (scriptText)
            {
                textEditor.EndInput();
                textEditor.Write("\r\n");
                ScriptSource scriptSource = commandLine.ScriptScope.Engine.CreateScriptSourceFromString(scriptText, SourceCodeKind.Statements);
                string error = "";
                try
                {
                    var errors = new ErrorReporter();
                    var command = scriptSource.Compile(errors);
                    if (command == null)
                    {
                        error = "Syntax Error: " + string.Join("\nSyntax Error: ", errors.Errors) + "\n";
                    }
                    else
                    {
                        if (!execution.TryRun(commandLine.ScriptScope.Engine,
                            () => command.Execute(commandLine.ScriptScope),
                            GetCommandDispatcherSafe(), textEditor.IsInterruptKeyPressed))
                        {
                            textEditor.Write("A Python statement is already running. Interrupt it or wait before running editor code.\r\n");
                            return;
                        }
                    }
                }
                catch (Microsoft.Scripting.SyntaxErrorException exception)
                {
                    ExceptionOperations eo;
                    eo = commandLine.ScriptScope.Engine.GetService<ExceptionOperations>();
                    error = eo.FormatException(exception);
                }
                catch (Exception exception)
                {
                    ExceptionOperations eo;
                    eo = commandLine.ScriptScope.Engine.GetService<ExceptionOperations>();
                    error = eo.FormatException(exception) + System.Environment.NewLine;
                }
                if (error != "") textEditor.Write(error);
                textEditor.WritePrompt(prompt);
            }
        }

        /// <summary>
        /// Returns the next line typed in by the console user. If no line is available this method
        /// will block.
        /// </summary>
        public string ReadLine(int autoIndentSize)
        {
            string indent = String.Empty;
            if (autoIndentSize > 0)
            {
                indent = String.Empty.PadLeft(autoIndentSize);
                Write(indent, Style.Prompt);
            }

            string line = ReadLineFromTextEditor();
            if (line != null)
            {
                return indent + line;
            }
            return null;
        }

        /// <summary>
        /// Writes text to the console.
        /// </summary>
        public void Write(string text, Style style)
        {
            if (style != Style.Prompt)
            {
                textEditor.Write(text);
                return;
            }
            textEditor.WritePrompt(text);
            promptLength = text.Length;
            if (!consoleInitialized)
            {
                consoleInitialized = true;
                if (ConsoleInitialized != null) ConsoleInitialized(this, EventArgs.Empty);
            }
        }

        /// <summary>
        /// Writes text followed by a newline to the console.
        /// </summary>
        public void WriteLine(string text, Style style)
        {
            Write(text + Environment.NewLine, style);
        }

        /// <summary>
        /// Writes an empty line to the console.
        /// </summary>
        public void WriteLine()
        {
            Write(Environment.NewLine, Style.Out);
        }

        /// <summary>
        /// Indicates whether there is a line already read by the console and waiting to be processed.
        /// </summary>
        public bool IsLineAvailable
        {
            get
            {
                lock (previousLines)
                {
                    return previousLines.Count > 0;
                }
            }
        }

        /// <summary>
        /// Gets the text that is yet to be processed from the console. This is the text that is being
        /// typed in by the user who has not yet pressed the enter key.
        /// </summary>
        public string GetCurrentLine()
        {
            string fullLine = GetLastTextEditorLine();
            return fullLine.Substring(promptLength);
        }

        /// <summary>
        /// Gets the lines that have not been returned by the ReadLine method. This does not
        /// include the current line.
        /// </summary>
        public string[] GetUnreadLines()
        {
            return previousLines.ToArray();
        }

        string GetLastTextEditorLine()
        {
            return textEditor.GetLine(textEditor.TotalLines - 1);
        }

        string ReadLineFromTextEditor()
        {
            if (Volatile.Read(ref disposed) != 0) return null;
            int result = WaitHandle.WaitAny(waitHandles);
            if (Volatile.Read(ref disposed) != 0) return null;
            if (result == lineReceivedEventIndex)
            {
                lock (previousLines)
                {
                    string line = previousLines[0];
                    previousLines.RemoveAt(0);
                    if (previousLines.Count == 0)
                    {
                        lineReceivedEvent.Reset();
                    }
                    return line;
                }
            }
            return null;
        }

        /// <summary>
        /// Processes characters entered into the text editor by the user.
        /// </summary>
        void textEditor_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control
                && (executing || textEditor.SelectionLength == 0))
            {
                e.Handled = true;
                if (!e.IsRepeat) HandleCopyShortcut(e.Timestamp);
                return;
            }
            switch (e.Key)
            {
                case Key.Delete:
                    if (!CanDelete) e.Handled = true;
                    return;
                case Key.Tab:
                    if (IsInReadOnlyRegion) e.Handled = true;
                    return;
                case Key.Back:
                    if (!CanBackspace) e.Handled = true;
                    return;
                case Key.Home:
                    MoveToHomePosition();
                    e.Handled = true;
                    return;
                case Key.Down:
                    if (!IsInReadOnlyRegion) MoveToNextCommandLine();
                    e.Handled = true;
                    return;
                case Key.Up:
                    if (!IsInReadOnlyRegion) MoveToPreviousCommandLine();
                    e.Handled = true;
                    return;
            }
        }

        /// <summary>
        /// Processes characters entering into the text editor by the user.
        /// </summary>
        void textEditor_TextEntering(object sender, TextCompositionEventArgs e)
        {
            if (e.Text.Length > 0)
            {
                if (!char.IsLetterOrDigit(e.Text[0]) || e.Text[0] == '_')
                {
                    textEditor.RequestCompletioninsertion(e);
                }
            }

            if (IsInReadOnlyRegion)
            {
                e.Handled = true;
            }
            else
            {
                if (e.Text[0] == '\n')
                {
                    OnEnterKeyPressed();
                }

                if (e.Text[0] == '.' && allowFullAutocompletion)
                {
                    textEditor.ShowCompletionWindow();
                }

                if ((e.Text[0] == ' ') && (Keyboard.Modifiers == ModifierKeys.Control))
                {
                    e.Handled = true;
                    if (allowCtrlSpaceAutocompletion) textEditor.ShowCompletionWindow();
                }
            }
        }

        /// <summary>
        /// Move cursor to the end of the line before retrieving the line.
        /// </summary>
        void OnEnterKeyPressed()
        {
            textEditor.StopCompletion();
            if (textEditor.WriteInProgress) return;
            lock (previousLines)
            {
                textEditor.Column = GetLastTextEditorLine().Length + 1;

                string currentLine = GetCurrentLine();
                previousLines.Add(currentLine);
                textEditor.EndInput();
                commandLineHistory.Add(currentLine);

                lineReceivedEvent.Set();
            }
        }

        /// <summary>
        /// Returns true if the cursor is in a readonly text editor region.
        /// </summary>
        bool IsInReadOnlyRegion
        {
            get { return IsCurrentLineReadOnly || IsInPrompt; }
        }

        /// <summary>
        /// Only the last line in the text editor is not read only.
        /// </summary>
        bool IsCurrentLineReadOnly
        {
            get { return textEditor.Line < textEditor.TotalLines; }
        }

        /// <summary>
        /// Determines whether the current cursor position is in a prompt.
        /// </summary>
        bool IsInPrompt
        {
            get { return textEditor.Column - promptLength - 1 < 0; }
        }

        /// <summary>
        /// Returns true if the user can delete at the current cursor position.
        /// </summary>
        bool CanDelete
        {
            get
            {
                if (textEditor.SelectionLength > 0) return SelectionIsDeletable;
                else return !IsInReadOnlyRegion;
            }
        }

        /// <summary>
        /// Returns true if the user can backspace at the current cursor position.
        /// </summary>
        bool CanBackspace
        {
            get
            {
                if (textEditor.SelectionLength > 0) return SelectionIsDeletable;
                else
                {
                    int cursorIndex = textEditor.Column - promptLength - 1;
                    return !IsCurrentLineReadOnly && (cursorIndex > 0 || (cursorIndex == 0 && textEditor.SelectionLength > 0));
                }
            }
        }

        bool SelectionIsDeletable
        {
            get
            {
                return (!textEditor.SelectionIsMultiline
                    && !IsCurrentLineReadOnly
                    && (textEditor.SelectionStartColumn - promptLength - 1 >= 0)
                    && (textEditor.SelectionEndColumn - promptLength - 1 >= 0));
            }
        }

        /// <summary>
        /// The home position is at the start of the line after the prompt.
        /// </summary>
        void MoveToHomePosition()
        {
            textEditor.Line = textEditor.TotalLines;
            textEditor.Column = promptLength + 1;
        }

        /// <summary>
        /// Shows the previous command line in the command line history.
        /// </summary>
        void MoveToPreviousCommandLine()
        {
            if (commandLineHistory.MovePrevious())
            {
                ReplaceCurrentLineTextAfterPrompt(commandLineHistory.Current);
            }
        }

        /// <summary>
        /// Shows the next command line in the command line history.
        /// </summary>
        void MoveToNextCommandLine()
        {
            textEditor.Line = textEditor.TotalLines;
            if (commandLineHistory.MoveNext())
            {
                ReplaceCurrentLineTextAfterPrompt(commandLineHistory.Current);
            }
        }

        /// <summary>
        /// Replaces the current line text after the prompt with the specified text.
        /// </summary>
        void ReplaceCurrentLineTextAfterPrompt(string text)
        {
            string currentLine = GetCurrentLine();
            textEditor.Replace(promptLength, currentLine.Length, text);

            textEditor.Column = promptLength + text.Length + 1;
        }
    }

    public class ErrorReporter : ErrorListener
    {
        public List<String> Errors = new List<string>();

        public override void ErrorReported(ScriptSource source, string message, SourceSpan span, int errorCode, Severity severity)
        {
            Errors.Add(string.Format("{0} (line {1})", message, span.Start.Line));
        }

        public int Count
        {
            get { return Errors.Count; }
        }
    }
}
