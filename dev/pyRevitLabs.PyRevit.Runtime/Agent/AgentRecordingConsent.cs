using System;

using pyRevitLabs.Json.Linq;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>How recordings start, from <c>[agent] recording_start</c>.</summary>
    internal enum AgentRecordingStart {
        /// <summary>Only the user starts a recording, in the agent panel.</summary>
        User,

        /// <summary>A start the CLI or an agent asks for begins recording at once.</summary>
        Auto,
    }

    /// <summary>
    /// How recordings start, in force for the Revit session; <c>user</c> is the stricter value,
    /// so <c>auto</c> needs the user's confirmation like a looser policy.
    /// </summary>
    internal sealed class AgentRecordingStartInForce : AgentSettingInForce<AgentRecordingStart> {
        public AgentRecordingStartInForce() : base((first, second) => first <= second ? first : second, AgentRecordingStart.User) { }
    }

    /// <summary>
    /// The user's consent to record what happens in Revit: how recordings start, the start the
    /// CLI or an agent is waiting on, and the last one the user declined. Pure logic with no
    /// Revit dependency; <see cref="AgentRecorder"/> connects it to the recorder.
    /// </summary>
    /// <remarks>
    /// A recording shows an agent what the user did in every open document, so it needs the
    /// user's consent apart from an agent session, which lets agents act in chosen documents.
    /// Invariants:
    /// <list type="bullet">
    /// <item>With <see cref="AgentRecordingStart.User"/>, a start asked for from outside Revit
    /// never starts a recording. It leaves a request, which only the user's click in Revit
    /// takes.</item>
    /// <item>Nothing that loosens that succeeds while an agent run executes, so run code can't
    /// let itself record: making recordings start automatically, or starting one as the
    /// user.</item>
    /// <item>A request's reason holds no control or format characters, so it can't reorder or
    /// hide the text of the consent card that shows it.</item>
    /// <item>A consent given a grant issuer allows a start only while recordings start
    /// automatically or for a caller that presents the user's grant, and raises
    /// <see cref="StartRefused"/> for any other caller.</item>
    /// <item>A consent given a confirmation makes recordings start automatically only when its
    /// first start mode says so, or the confirmation says yes.</item>
    /// </list>
    /// Every member but <see cref="SetStartMode"/> is safe to call from any thread. Events are
    /// raised on the thread that made the change, after the lock is released.
    /// </remarks>
    internal sealed class AgentRecordingConsent {
        private readonly object sync = new object();
        private readonly Func<bool> runExecuting;
        private readonly AgentUserGrant.Issuer grants;
        private readonly Func<bool> confirmAutomaticStart;
        private readonly AgentRecordingStartInForce startInForce = new AgentRecordingStartInForce();
        private AgentRecordingStart startMode = AgentRecordingStart.User;
        private AgentRecordingOptions pendingOptions;
        private JObject pendingRequest;
        private JObject lastDeclined;

        /// <param name="runExecuting">Whether an agent run executes now.</param>
        /// <param name="grants">
        /// Issuer of the user's grant, which a start then needs unless recordings start
        /// automatically; null when the consent isn't connected to the agent panel and needs none.
        /// </param>
        /// <param name="confirmAutomaticStart">
        /// Asks the user whether recordings may start automatically, when the start mode loosens
        /// after the first one; null when no confirmation is needed.
        /// </param>
        public AgentRecordingConsent(
            Func<bool> runExecuting, AgentUserGrant.Issuer grants = null, Func<bool> confirmAutomaticStart = null) {
            this.runExecuting = runExecuting ?? throw new ArgumentNullException(nameof(runExecuting));
            this.grants = grants;
            this.confirmAutomaticStart = confirmAutomaticStart;
        }

        public event Action Changed;

        /// <summary>
        /// Raised when a start was refused for a caller without the user's grant.
        /// </summary>
        public event Action StartRefused;

        public AgentRecordingStart StartMode {
            get {
                lock (sync)
                    return startMode;
            }
        }

        /// <summary>
        /// The limits the pending request asked for, or null when no request is pending.
        /// </summary>
        public AgentRecordingOptions PendingOptions {
            get {
                lock (sync)
                    return pendingOptions;
            }
        }

        /// <summary>
        /// Applies how recordings start. The first mode a consent is given is taken as it is.
        /// After that <see cref="AgentRecordingStart.Auto"/> takes effect only once the consent's
        /// confirmation says yes; a no is kept until the mode asked for changes.
        /// </summary>
        /// <remarks>
        /// Important: call it from one thread only, Revit's main thread in the host. The
        /// confirmation may show a prompt, so it runs outside the lock.
        /// </remarks>
        /// <exception cref="AgentException">
        /// <c>recording_locked</c> when making recordings start automatically while an agent run
        /// executes.
        /// </exception>
        public void SetStartMode(AgentRecordingStart configured) {
            lock (sync) {
                if (configured == AgentRecordingStart.Auto && startMode != AgentRecordingStart.Auto)
                    RefuseWhileRunExecutes("Recordings can't be made to start automatically while an agent run executes.");
            }
            var mode = startInForce.Start(configured, (inForce, wanted) => confirmAutomaticStart == null || confirmAutomaticStart());
            lock (sync) {
                if (startMode == mode)
                    return;
                startMode = mode;
            }
            Changed?.Invoke();
        }

        /// <summary>
        /// Makes recordings start in the agent panel at once, for an administrator pin of
        /// <c>user</c>. Never asks and is never refused, not even while an agent run executes,
        /// because a pin may only tighten.
        /// </summary>
        /// <remarks>
        /// Safe to call from any thread.
        /// Important: <see cref="SetStartMode"/> updates the mode in force outside the lock, so a
        /// tighten that races a reload can be lost. The host applies the pin again on every
        /// request, so the next request restores it.
        /// </remarks>
        public void TightenStartModeToUser() {
            lock (sync) {
                startInForce.Tighten(AgentRecordingStart.User);
                if (startMode == AgentRecordingStart.User)
                    return;
                startMode = AgentRecordingStart.User;
            }
            Changed?.Invoke();
        }

        /// <summary>
        /// Refuses a start unless recordings start automatically or the caller presents the
        /// user's grant, and raises <see cref="StartRefused"/> for it. A consent without a grant
        /// issuer refuses no one.
        /// </summary>
        /// <exception cref="AgentException"><c>recording_locked</c> for any other caller.</exception>
        public void RequireStartAllowed(AgentUserGrant grant) {
            if (grants == null || grants.IsIssued(grant) || StartMode == AgentRecordingStart.Auto)
                return;
            StartRefused?.Invoke();
            throw new AgentException("recording_locked",
                $"Only the user can {AgentGrantActions.Describe(AgentGrantActions.Record)}, in the agent panel in Revit.");
        }

        /// <summary>
        /// Records a request to start a recording with <paramref name="options"/>, replacing an
        /// earlier one. A new request also clears the last decline.
        /// </summary>
        /// <returns>The pending request as <see cref="Describe"/> reports it.</returns>
        public JObject Request(AgentRecordingOptions options, string reason, DateTime nowUtc) {
            if (options == null)
                throw new ArgumentNullException(nameof(options));
            var cleaned = AgentRequestText.Clean(reason);
            JObject requested;
            lock (sync) {
                pendingOptions = options;
                pendingRequest = new JObject {
                    ["reason"] = string.IsNullOrEmpty(cleaned) ? JValue.CreateNull() : new JValue(cleaned),
                    ["requested"] = nowUtc.ToString("o"),
                    ["options"] = options.ToJson(),
                };
                lastDeclined = null;
                requested = (JObject)pendingRequest.DeepClone();
            }
            Changed?.Invoke();
            return requested;
        }

        /// <summary>
        /// Declines the pending request, so the next status tells the caller the user said no.
        /// </summary>
        /// <returns>False when no request is pending.</returns>
        public bool Decline(DateTime nowUtc) {
            lock (sync) {
                if (pendingRequest == null)
                    return false;
                lastDeclined = (JObject)pendingRequest.DeepClone();
                lastDeclined["declined"] = nowUtc.ToString("o");
                pendingRequest = null;
                pendingOptions = null;
            }
            Changed?.Invoke();
            return true;
        }

        /// <summary>
        /// Forgets the pending request and the last decline, as when a recording starts or the
        /// host stops.
        /// </summary>
        public void Clear() {
            lock (sync) {
                if (pendingRequest == null && lastDeclined == null)
                    return;
                pendingRequest = null;
                pendingOptions = null;
                lastDeclined = null;
            }
            Changed?.Invoke();
        }

        /// <exception cref="AgentException"><c>recording_locked</c> while an agent run executes.</exception>
        public void RefuseWhileRunExecutes(string message) {
            if (runExecuting())
                throw new AgentException("recording_locked", message);
        }

        public JObject Describe() {
            lock (sync) {
                return new JObject {
                    ["start"] = startMode == AgentRecordingStart.Auto ? "auto" : "user",
                    ["pending_request"] = pendingRequest?.DeepClone(),
                    ["declined_request"] = lastDeclined?.DeepClone(),
                };
            }
        }
    }
}
