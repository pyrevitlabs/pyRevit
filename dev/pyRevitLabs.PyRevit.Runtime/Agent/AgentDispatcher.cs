using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

using Autodesk.Revit.UI;

using pyRevitLabs.Json.Linq;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>
    /// Queues agent work from the pipe thread and runs it on the Revit main thread through
    /// one ExternalEvent.
    /// </summary>
    /// <remarks>
    /// Modeled on the shell's <c>ShellExternalEventDispatcher</c>: callers block on a task
    /// instead of spinning on <see cref="ExternalEvent.IsPending"/>, and every queued item is
    /// drained in order, so concurrent requests can never overwrite each other.
    /// </remarks>
    internal sealed class AgentDispatcher : IExternalEventHandler {
        public const string RunHungCode = "run_hung";

        private static readonly TimeSpan DefaultHungGrace = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan HungPollInterval = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan DefaultModalGrace = TimeSpan.FromSeconds(1.5);
        private static readonly TimeSpan StartPollInterval = TimeSpan.FromMilliseconds(250);

        private readonly object queueLock = new object();
        private readonly Queue<AgentWorkItem> queue = new Queue<AgentWorkItem>();
        private readonly TimeSpan hungGrace;
        private readonly TimeSpan modalGrace;
        private readonly Func<bool> modalDialogOpen;
        private readonly Func<IList<string>> openDialogs;
        private ExternalEvent externalEvent;
        private long runningSinceTicks;
        private ScriptDeadline currentScript;

        public AgentDispatcher() : this(DefaultHungGrace) {
        }

        internal AgentDispatcher(TimeSpan hungGrace) : this(hungGrace, AgentWindows.IsModalDialogOpen, DefaultModalGrace) {
        }

        internal AgentDispatcher(TimeSpan hungGrace, Func<bool> modalDialogOpen, TimeSpan modalGrace)
            : this(hungGrace, modalDialogOpen, modalGrace, () => AgentWindows.OpenDialogs()) {
        }

        internal AgentDispatcher(TimeSpan hungGrace, Func<bool> modalDialogOpen, TimeSpan modalGrace, Func<IList<string>> openDialogs) {
            this.openDialogs = openDialogs;
            this.hungGrace = hungGrace;
            this.modalDialogOpen = modalDialogOpen;
            this.modalGrace = modalGrace;
        }

        public void Attach(ExternalEvent ev) {
            externalEvent = ev;
        }

        /// <summary>
        /// Runs <paramref name="work"/> on the main thread and waits for its result.
        /// </summary>
        /// <exception cref="AgentException">
        /// <c>revit_busy</c> (see <see cref="AgentException.NotRun"/>) when Revit refuses the
        /// ExternalEvent or does not become idle within <paramref name="startTimeout"/>. The work
        /// is then removed from the queue and never runs. With <paramref name="failFastOnModalDialog"/>
        /// the same error is raised as soon as a modal dialog has kept Revit from starting the work
        /// for the modal grace period, instead of after <paramref name="startTimeout"/>. Once the
        /// work has started, the call
        /// waits for it to finish, because it can't be aborted safely, unless its script passes
        /// the deadline set by <see cref="BeginScript"/> by more than the grace period.
        /// </exception>
        /// <exception cref="AgentException">
        /// <c>run_hung</c> with outcome <c>unknown</c> when the script is stuck past its deadline
        /// in a call its timeout can't interrupt. The work keeps running on the main thread and
        /// finishes, and is recorded, whenever that call returns; the caller just stops waiting,
        /// so the pipe can answer later requests.
        /// </exception>
        public JToken Invoke(Func<UIApplication, JToken> work, TimeSpan startTimeout, bool failFastOnModalDialog = false) {
            var item = new AgentWorkItem(work);
            lock (queueLock)
                queue.Enqueue(item);

            var response = externalEvent.Raise();
            if (response == ExternalEventRequest.Denied || response == ExternalEventRequest.TimedOut) {
                if (TryRemove(item))
                    throw AgentException.NotRun("Revit rejected the agent request: " + response + ".");
            }

            if (!WaitForStart(item, startTimeout, failFastOnModalDialog, out var waited, out var blockedByModalDialog)
                && TryRemove(item))
                throw AgentException.NotRun(BusyMessage(waited, blockedByModalDialog));

            var completion = new Task[] { item.Completion.Task };
            while (Task.WaitAny(completion, HungPollInterval) < 0) {
                var stuck = OverdueScript();
                if (stuck != null)
                    throw RunHung(stuck);
            }
            return item.Completion.Task.GetAwaiter().GetResult();
        }

        /// <summary>
        /// Queues <paramref name="work"/> for the main thread and returns without waiting.
        /// </summary>
        /// <remarks>
        /// For callers on the main thread itself, such as the agent panel, which must not block
        /// the thread the work needs. The work runs in order with requests from the pipe and must
        /// handle its own errors; nothing observes them.
        /// </remarks>
        /// <returns>False when Revit refused the ExternalEvent, so the work will never run.</returns>
        public bool Post(Action<UIApplication> work) {
            var item = new AgentWorkItem(app => {
                work(app);
                return null;
            });
            lock (queueLock)
                queue.Enqueue(item);

            var response = externalEvent.Raise();
            if (response == ExternalEventRequest.Denied || response == ExternalEventRequest.TimedOut)
                return !TryRemove(item);
            return true;
        }

        /// <summary>
        /// Marks the script of the work running now as due to end within
        /// <paramref name="timeLimit"/>, until the returned object is disposed.
        /// </summary>
        /// <remarks>
        /// Called on the main thread around the script only, so time spent waiting for the
        /// user's approval never counts. Disposing restores the previous deadline, so a nested run
        /// can't clear the deadline of the run that started it. <paramref name="runId"/> and
        /// <paramref name="requestId"/> go into the <c>run_hung</c> error.
        /// </remarks>
        public IDisposable BeginScript(TimeSpan timeLimit, string runId, string requestId) {
            var script = new ScriptDeadline(this, timeLimit, runId, requestId);
            script.Previous = Interlocked.Exchange(ref currentScript, script);
            return script;
        }

        private ScriptDeadline OverdueScript() {
            var script = Volatile.Read(ref currentScript);
            return script != null && script.Overdue > hungGrace ? script : null;
        }

        private static AgentException RunHung(ScriptDeadline script) {
            var exception = new AgentException(
                RunHungCode,
                string.Format(
                    "The script is still running {0:0}s past its time limit, stuck in a call its timeout "
                    + "can't interrupt, such as a long Revit API call, Thread.Sleep, or a printer or window "
                    + "waiting for input. Revit stays busy, and later requests that need it fail with "
                    + "revit_busy, until that call returns; the run then ends and is recorded as usual. Look "
                    + "it up by its request id before sending it again, and ask the user to check Revit.",
                    script.Overdue.TotalSeconds));
            exception.Details["outcome"] = "unknown";
            exception.Details["run_id"] = script.RunId;
            exception.Details["request_id"] = script.RequestId;
            return exception;
        }

        public void Execute(UIApplication app) {
            AgentWorkItem item;
            while (TryDequeue(out item)) {
                item.Started.Set();
                Interlocked.Exchange(ref runningSinceTicks, DateTime.UtcNow.Ticks);
                try {
                    item.Completion.TrySetResult(item.Work(app));
                }
                catch (Exception ex) {
                    item.Completion.TrySetException(ex);
                }
                finally {
                    Interlocked.Exchange(ref runningSinceTicks, 0);
                }
            }
        }

        private bool WaitForStart(
            AgentWorkItem item, TimeSpan startTimeout, bool failFastOnModalDialog,
            out TimeSpan waited, out bool blockedByModalDialog) {
            var clock = Stopwatch.StartNew();
            TimeSpan? blockedSince = null;
            blockedByModalDialog = false;
            while (true) {
                waited = clock.Elapsed;
                var remaining = startTimeout - waited;
                if (remaining <= TimeSpan.Zero)
                    return false;
                if (item.Started.Wait(remaining < StartPollInterval ? remaining : StartPollInterval))
                    return true;
                if (!failFastOnModalDialog)
                    continue;
                if (!modalDialogOpen()) {
                    blockedSince = null;
                    continue;
                }
                blockedSince = blockedSince ?? clock.Elapsed;
                waited = clock.Elapsed;
                if (waited - blockedSince.Value >= modalGrace) {
                    blockedByModalDialog = true;
                    return false;
                }
            }
        }

        private string BusyMessage(TimeSpan waited, bool blockedByModalDialog) {
            var message = string.Format(CultureInfo.InvariantCulture, "Revit did not become idle within {0:0.#}s.", waited.TotalSeconds);
            if (blockedByModalDialog)
                message += " A modal dialog is open and keeps Revit from starting the request.";
            var since = Interlocked.Read(ref runningSinceTicks);
            var stuck = OverdueScript();
            if (since != 0 && stuck != null)
                return message + string.Format(
                    " An earlier agent run is stuck {0:0}s past its time limit in a call its timeout can't "
                    + "interrupt; Revit stays busy until that call returns.",
                    stuck.Overdue.TotalSeconds);
            var dialogs = openDialogs();
            if (since != 0)
                message += string.Format(
                    CultureInfo.InvariantCulture,
                    " An earlier agent request has been running for {0:0}s; Revit stays busy until it finishes{1}.",
                    TimeSpan.FromTicks(DateTime.UtcNow.Ticks - since).TotalSeconds,
                    dialogs.Count > 0 ? ", and it may be waiting on one of the open windows" : "");
            if (dialogs.Count > 0)
                message += " Open Revit windows: " + string.Join(", ", dialogs)
                    + ". A modal dialog (for example Revit's save reminder) blocks every request until it is answered: "
                    + "ask the user to answer it. Don't close Revit windows yourself; closing one can cancel work.";
            return message;
        }

        public string GetName() {
            return "pyRevit Agent";
        }

        private bool TryDequeue(out AgentWorkItem item) {
            lock (queueLock) {
                if (queue.Count == 0) {
                    item = null;
                    return false;
                }
                item = queue.Dequeue();
                return true;
            }
        }

        private bool TryRemove(AgentWorkItem item) {
            lock (queueLock) {
                if (item.Started.IsSet || !queue.Contains(item))
                    return false;
                var remaining = new Queue<AgentWorkItem>();
                foreach (var queued in queue)
                    if (!ReferenceEquals(queued, item))
                        remaining.Enqueue(queued);
                queue.Clear();
                foreach (var queued in remaining)
                    queue.Enqueue(queued);
                return true;
            }
        }

        private sealed class ScriptDeadline : IDisposable {
            private readonly AgentDispatcher owner;
            private readonly long dueTimestamp;
            private int disposed;

            public ScriptDeadline(AgentDispatcher owner, TimeSpan timeLimit, string runId, string requestId) {
                this.owner = owner;
                dueTimestamp = Stopwatch.GetTimestamp() + (long)(timeLimit.TotalSeconds * Stopwatch.Frequency);
                RunId = runId;
                RequestId = requestId;
            }

            public string RunId { get; }
            public string RequestId { get; }
            public ScriptDeadline Previous { get; set; }

            public TimeSpan Overdue =>
                TimeSpan.FromSeconds((double)(Stopwatch.GetTimestamp() - dueTimestamp) / Stopwatch.Frequency);

            public void Dispose() {
                if (Interlocked.Exchange(ref disposed, 1) == 0)
                    Interlocked.Exchange(ref owner.currentScript, Previous);
            }
        }

        private sealed class AgentWorkItem {
            public AgentWorkItem(Func<UIApplication, JToken> work) {
                Work = work;
            }

            public Func<UIApplication, JToken> Work { get; }
            public ManualResetEventSlim Started { get; } = new ManualResetEventSlim(false);
            public TaskCompletionSource<JToken> Completion { get; } =
                new TaskCompletionSource<JToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
