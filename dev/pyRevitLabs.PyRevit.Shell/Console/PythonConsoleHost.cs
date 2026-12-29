// Copyright (c) 2010 Joe Moorhouse

using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using IronPython.Hosting;
using IronPython.Runtime;
using Microsoft.Scripting.Hosting;
using Microsoft.Scripting.Hosting.Providers;
using Microsoft.Scripting.Hosting.Shell;

namespace PythonConsoleControl
{
    public delegate void ConsoleCreatedEventHandler(object sender, EventArgs e);


    /// <summary>
    /// Hosts the python console.
    /// </summary>
    public class PythonConsoleHost : ConsoleHost, IDisposable
    {
        Thread thread;
        PythonTextEditor textEditor;
        PythonConsole pythonConsole;
        int disposed;
        readonly TaskCompletionSource<bool> cleanupCompleted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        public event ConsoleCreatedEventHandler ConsoleCreated;

        public PythonConsoleHost(PythonTextEditor textEditor)
        {
            this.textEditor = textEditor;
        }

        public PythonConsole Console
        {
            get { return pythonConsole; }
        }

        public PythonTextEditor Editor
        {
            get { return textEditor; }
        }

        /// <summary>
        /// Gets a task that completes when background cleanup finishes.
        /// </summary>
        internal Task CleanupCompleted => cleanupCompleted.Task;

        protected override Type Provider
        {
            get { return typeof(PythonContext); }
        }

        /// <summary>
        /// Runs the console host in its own thread.
        /// </summary>
        public void Run()
        {
            thread = new Thread(RunConsole);
            thread.IsBackground = true;
            thread.Start();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            pythonConsole?.Dispose();
            textEditor.Dispose();
            new Thread(() =>
            {
                try
                {
                    var timeout = TimeSpan.FromSeconds(10);
                    if (thread != null && !thread.Join(timeout))
                    {
                        Trace.TraceWarning("Python shell console worker did not exit within {0}.", timeout);
                        thread.Join();
                    }
                    if (pythonConsole != null && !pythonConsole.WaitForExit(timeout))
                    {
                        Trace.TraceWarning("Python shell dispatcher cleanup did not finish within {0}.", timeout);
                        while (!pythonConsole.WaitForExit(timeout)) { }
                    }
                    if (!textEditor.WaitForExit(timeout))
                    {
                        Trace.TraceWarning("Python shell completion worker did not exit within {0}.", timeout);
                        while (!textEditor.WaitForExit(timeout)) { }
                    }
                    Runtime?.Shutdown();
                }
                catch (Exception exception)
                {
                    Trace.TraceError("Python shell cleanup failed: {0}", exception);
                }
                finally
                {
                    cleanupCompleted.TrySetResult(true);
                }
            }) { IsBackground = true, Name = "Python shell cleanup" }.Start();
        }


        protected override CommandLine CreateCommandLine()
        {
            return new PythonCommandLine();
        }

        protected override OptionsParser CreateOptionsParser()
        {
            return new PythonOptionsParser();
        }

        /// <remarks>
        /// Redirects the runtime's output and error streams to the console, which needs the runtime
        /// to exist. IronPython 3 names its streams earlier, through <c>Utf8StreamsScriptHost</c>.
        /// </remarks>
        protected override IConsole CreateConsole(ScriptEngine engine, CommandLine commandLine, ConsoleOptions options)
        {
            SetOutput(new PythonOutputStream(textEditor));
            pythonConsole = new PythonConsole(textEditor, commandLine);
            if (Volatile.Read(ref disposed) != 0) pythonConsole.Dispose();
            if (ConsoleCreated != null) ConsoleCreated(this, EventArgs.Empty);
            return pythonConsole;
        }

        public void WhenConsoleCreated(Action<PythonConsoleHost> action)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            if (pythonConsole != null)
            {
                pythonConsole.WhenConsoleInitialized(() =>
                {
                    if (Volatile.Read(ref disposed) == 0) action(this);
                });
            }
            else
            {
                ConsoleCreated += (sender, args) => WhenConsoleCreated(action);
            }
        }

        protected virtual void SetOutput(PythonOutputStream stream)
        {
            Runtime.IO.SetOutput(stream, PythonOutputStream.TextEncoding);
            Runtime.IO.SetErrorOutput(stream, PythonOutputStream.TextEncoding);
        }

        /// <summary>
        /// Runs the console.
        /// </summary>
        void RunConsole()
        {
            this.Run(new string[] { "-X:FullFrames" });
        }

        protected override ScriptRuntimeSetup CreateRuntimeSetup()
        {
            ScriptRuntimeSetup srs = ScriptRuntimeSetup.ReadConfiguration();
            foreach (var langSetup in srs.LanguageSetups)
            {
                if (langSetup.FileExtensions.Contains(".py"))
                {
                    langSetup.Options["SearchPaths"] = new string[0];
                }
            }
#if IPY342
            srs.HostType = typeof(Utf8StreamsScriptHost);
#endif
            return srs;
        }

        protected override void ParseHostOptions(string/*!*/[]/*!*/ args)
        {
            // Python doesn't want any of the DLR base options.
            foreach (string s in args)
            {
                Options.IgnoredArgs.Add(s);
            }
        }

        protected override void ExecuteInternal()
        {
            var pc = HostingHelpers.GetLanguageContext(Engine) as PythonContext;
            pc.SetModuleState(typeof(ScriptEngine), Engine);
            base.ExecuteInternal();
        }
    }

#if IPY342
    /// <summary>
    /// Gives the runtime UTF-8 standard streams before its engine is created.
    /// </summary>
    /// <remarks>
    /// Important: IronPython 3 fixes the encoding name of <c>sys.stdout</c>, <c>sys.stderr</c> and
    /// <c>sys.stdin</c> while the engine is created. Revit has no console, so the name would be
    /// <c>codepage___0</c> and every write would fail. Redirecting the streams later does not rename it.
    /// </remarks>
    internal sealed class Utf8StreamsScriptHost : ScriptHost
    {
        protected override void RuntimeAttached()
        {
            Runtime.IO.SetOutput(Stream.Null, Encoding.UTF8);
            Runtime.IO.SetErrorOutput(Stream.Null, Encoding.UTF8);
            Runtime.IO.SetInput(Stream.Null, Encoding.UTF8);
        }
    }
#endif
}
