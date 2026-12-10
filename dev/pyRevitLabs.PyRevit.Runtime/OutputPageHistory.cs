using System;
using System.Collections.Generic;

namespace PyRevitLabs.PyRevit.Runtime {
    /// <summary>
    /// The page an output window shows and the scripts that built it up, in
    /// order, so a replacement view can be written back to the same state. The
    /// scripts are safe to record from any thread.
    /// </summary>
    /// <remarks>
    /// Printed output is capped, so a long running script cannot grow the host's
    /// memory without limit. The scripts that set up the page are always kept.
    /// </remarks>
    internal sealed class OutputPageHistory {
        internal const int DefaultOutputCapacity = 32 * 1024 * 1024;

        private readonly object _lock = new object();
        private readonly Queue<LinkedListNode<string>> _output = new Queue<LinkedListNode<string>>();
        private readonly int _outputCapacity;
        private long _outputLength;
        private readonly LinkedList<string> _scripts = new LinkedList<string>();
        private readonly Dictionary<string, LinkedListNode<string>> _latestByState =
            new Dictionary<string, LinkedListNode<string>>();

        internal OutputPageHistory(int outputCapacity = DefaultOutputCapacity) {
            _outputCapacity = outputCapacity;
        }

        /// <summary>True once printed output was dropped to stay within the capacity.</summary>
        internal bool IsTruncated { get; private set; }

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
        /// Records a script that printed output. Beyond the capacity, in
        /// characters, the oldest output is dropped; the newest is always kept.
        /// </summary>
        internal void RecordOutput(string script) {
            lock (_lock) {
                _output.Enqueue(_scripts.AddLast(script));
                _outputLength += script.Length;
                while (_outputLength > _outputCapacity && _output.Count > 1) {
                    var oldest = _output.Dequeue();
                    _outputLength -= oldest.Value.Length;
                    _scripts.Remove(oldest);
                    IsTruncated = true;
                }
            }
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
                _output.Clear();
                _outputLength = 0;
                IsTruncated = false;
                PageUrl = null;
            }
        }
    }
}
