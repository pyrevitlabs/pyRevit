using System;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace PyRevitLabs.PyRevit.WebView2 {
    /// <summary>
    /// Keeps WebView2's message pump running on a host thread that discards posted messages.
    /// </summary>
    /// <remarks>
    /// <para>
    /// WebView2's in-process client runs a Chromium message pump on the thread that owns the
    /// control. The pump schedules its work by posting one message to its own message-only window
    /// and posts no further one until that message arrives. Revit 2021-2024 remove posted messages
    /// without dispatching them while a family loads. When the pump's message is among them the
    /// pump never runs again, and controller creation, navigation and scripts of every output
    /// window on that thread stay pending until Revit exits.
    /// </para>
    /// <para>
    /// While a renderer holds the watchdog, a timer posts that message again every
    /// <see cref="Interval"/>. A healthy pump answers the extra message with one work iteration
    /// that finds nothing to do. A timer is not a posted message, so the host cannot lose it for
    /// good.
    /// </para>
    /// <para>
    /// Invariant: <see cref="PumpWindowClass"/> and <see cref="HaveWorkMessage"/> are Chromium's,
    /// from <c>base/message_loop/message_pump_win.cc</c>: the class of its message window and
    /// <c>kMsgHaveWork</c>. Nothing here pumps, because a nested dispatcher frame during session
    /// load terminates the host.
    /// </para>
    /// </remarks>
    internal sealed class MessagePumpWatchdog : IDisposable {
        internal const string PumpWindowClass = "Chrome_MessageWindow";
        internal const uint HaveWorkMessage = 0x0401;
        internal static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);

        private static readonly IntPtr MessageOnlyWindows = new IntPtr(-3);

        [ThreadStatic]
        private static DispatcherTimer _timer;
        [ThreadStatic]
        private static int _holders;

        private bool _released;

        private MessagePumpWatchdog() {
        }

        /// <summary>
        /// Starts the watchdog on the calling thread, or joins the one already running there.
        /// </summary>
        /// <returns>The hold to dispose, on the same thread, when its renderer goes away.</returns>
        internal static MessagePumpWatchdog Acquire() {
            if (_holders++ == 0) {
                _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = Interval };
                _timer.Tick += OnTick;
                _timer.Start();
            }
            return new MessagePumpWatchdog();
        }

        /// <summary>Releases this hold and stops the timer with the last one on the thread.</summary>
        public void Dispose() {
            if (_released)
                return;
            _released = true;
            if (--_holders > 0 || _timer == null)
                return;
            _timer.Stop();
            _timer.Tick -= OnTick;
            _timer = null;
        }

        /// <summary>Posts the pump's work message to every pump window of the calling thread.</summary>
        /// <returns>The number of windows the message was posted to.</returns>
        internal static int Nudge() {
            var thread = GetCurrentThreadId();
            var posted = 0;
            var window = IntPtr.Zero;
            while ((window = FindWindowEx(MessageOnlyWindows, window, PumpWindowClass, null)) != IntPtr.Zero) {
                uint process;
                if (GetWindowThreadProcessId(window, out process) != thread)
                    continue;
                if (PostMessage(window, HaveWorkMessage, IntPtr.Zero, IntPtr.Zero))
                    posted++;
            }
            return posted;
        }

        private static void OnTick(object sender, EventArgs e) {
            Nudge();
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();
    }
}
