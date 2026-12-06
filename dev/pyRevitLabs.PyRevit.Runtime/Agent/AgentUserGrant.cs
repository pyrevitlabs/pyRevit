using System;
using System.Threading;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>
    /// Proof that a call acts on the user's click in the agent panel: the right to start or resume
    /// an agent session, add a document to one, and start a recording.
    /// </summary>
    /// <remarks>
    /// One grant exists per Revit process. <see cref="Issuer.IssueOnce"/> gives it to the agent
    /// panel when pyRevit first loads, before any agent request can run, and refuses every later
    /// caller.
    /// Invariant: no public member of the runtime gives agents access, and the internal ones that
    /// do take this grant, so a plain call can't, whether it comes from an agent run or from code
    /// a run left behind to act after it.
    /// Warning: this is a consent step, not a security boundary. Code in Revit's process can
    /// reach non-public state through reflection, the grant included.
    /// </remarks>
    internal sealed class AgentUserGrant {
        /// <summary>The issuer of the one grant the agent panel holds.</summary>
        internal static readonly Issuer ForPanel = new Issuer();

        private AgentUserGrant() { }

        /// <summary>
        /// Gives out one grant, once, and tells it apart from every other object.
        /// </summary>
        internal sealed class Issuer {
            private AgentUserGrant issued;

            /// <exception cref="InvalidOperationException">The grant was already given out.</exception>
            public AgentUserGrant IssueOnce() {
                var grant = new AgentUserGrant();
                if (Interlocked.CompareExchange(ref issued, grant, null) != null)
                    throw new InvalidOperationException("The agent panel's grant was already issued.");
                return grant;
            }

            /// <summary>Whether <paramref name="grant"/> is the one this issuer gave out.</summary>
            public bool IsIssued(AgentUserGrant grant) {
                return grant != null && ReferenceEquals(grant, Volatile.Read(ref issued));
            }
        }
    }
}
