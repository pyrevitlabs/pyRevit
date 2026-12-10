using System.Collections.Generic;

namespace PyRevitLabs.PyRevit.Runtime {
    /// <summary>
    /// The scripts that built an output page, in order, so a replacement view
    /// can be written back to the same state. Safe to use from any thread.
    /// </summary>
    internal sealed class OutputPageHistory {
        private readonly object _lock = new object();
        private readonly LinkedList<string> _scripts = new LinkedList<string>();
        private readonly Dictionary<string, LinkedListNode<string>> _latestByState =
            new Dictionary<string, LinkedListNode<string>>();

        /// <summary>
        /// Records a script. Scripts sharing a <paramref name="stateKey"/> set the
        /// same piece of page state, so only the first, which may create the
        /// element, and the latest are kept.
        /// </summary>
        internal void Record(string script, string stateKey = null) {
            lock (_lock) {
                if (stateKey == null) {
                    _scripts.AddLast(script);
                    return;
                }

                LinkedListNode<string> latest;
                if (!_latestByState.TryGetValue(stateKey, out latest)) {
                    _scripts.AddLast(script);
                    _latestByState[stateKey] = null;
                    return;
                }

                if (latest != null)
                    _scripts.Remove(latest);
                _latestByState[stateKey] = _scripts.AddLast(script);
            }
        }

        /// <summary>The recorded scripts, oldest first, as of this call.</summary>
        internal string[] Snapshot() {
            lock (_lock) {
                var scripts = new string[_scripts.Count];
                _scripts.CopyTo(scripts, 0);
                return scripts;
            }
        }

        internal void Clear() {
            lock (_lock) {
                _scripts.Clear();
                _latestByState.Clear();
            }
        }
    }
}
