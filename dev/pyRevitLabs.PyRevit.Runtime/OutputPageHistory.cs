using System;
using System.Collections.Generic;

namespace PyRevitLabs.PyRevit.Runtime {
    /// <summary>
    /// The page an output window shows and the scripts that built it up, in
    /// order, so a replacement view can be written back to the same state. The
    /// scripts are safe to record from any thread.
    /// </summary>
    internal sealed class OutputPageHistory {
        private readonly object _lock = new object();
        private readonly LinkedList<string> _scripts = new LinkedList<string>();
        private readonly Dictionary<string, LinkedListNode<string>> _latestByState =
            new Dictionary<string, LinkedListNode<string>>();

        /// <summary>
        /// The page navigated to in place of the initial output page, or null
        /// while the window still shows the initial one.
        /// </summary>
        internal string PageUrl { get; private set; }

        /// <summary>
        /// Whether navigating to <paramref name="url"/> replaces the page in the
        /// window. Every other navigation is cancelled and leaves the page as it is.
        /// </summary>
        internal static bool LoadsInWindow(string url) {
            return url.StartsWith("about:", StringComparison.OrdinalIgnoreCase)
                || url.StartsWith("file", StringComparison.OrdinalIgnoreCase)
                || url.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Starts the history over on <paramref name="url"/> if it loads in the window.
        /// </summary>
        internal void Navigated(string url) {
            if (!LoadsInWindow(url))
                return;
            Clear();
            PageUrl = url;
        }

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
                PageUrl = null;
            }
        }
    }
}
