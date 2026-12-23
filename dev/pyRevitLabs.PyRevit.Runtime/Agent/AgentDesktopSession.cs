using System;
using System.Runtime.InteropServices;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>
    /// Tells whether the Windows session of this process shows the user's windows, so
    /// <see cref="AgentCapture"/> doesn't take the lock screen for a view.
    /// </summary>
    /// <remarks>
    /// Invariant: only a session known to be locked or disconnected counts as not showing the
    /// windows. A failed query, an unexpected <c>WTSINFOEXW</c> level or unknown flags don't.
    /// Windows 7 and Windows Server 2008 R2 report the lock flags reversed; no supported Revit
    /// runs there.
    /// </remarks>
    internal static class AgentDesktopSession {
        internal const int StateActive = 0;
        internal const int StateDisconnected = 4;
        internal const int FlagsUnknown = -1;
        internal const int FlagsLocked = 0;
        internal const int FlagsUnlocked = 1;

        private const int CurrentSession = -1;
        private const int SessionInfoEx = 25;
        private const int SessionInfoExLevel = 1;

        [StructLayout(LayoutKind.Explicit)]
        private struct SessionInfo {
            [FieldOffset(0)]
            internal int Level;
            [FieldOffset(12)]
            internal int State;
            [FieldOffset(16)]
            internal int Flags;
        }

        /// <summary>
        /// Returns false when the session of this process is locked or disconnected.
        /// </summary>
        internal static bool ShowsUserWindows() {
            if (!WTSQuerySessionInformationW(IntPtr.Zero, CurrentSession, SessionInfoEx, out var buffer, out _))
                return true;
            try {
                var info = (SessionInfo)Marshal.PtrToStructure(buffer, typeof(SessionInfo));
                return info.Level != SessionInfoExLevel || ShowsUserWindows(info.State, info.Flags);
            }
            finally {
                WTSFreeMemory(buffer);
            }
        }

        /// <summary>
        /// Decides from a <c>WTS_CONNECTSTATE_CLASS</c> value and the <c>WTS_SESSIONSTATE_*</c>
        /// flags whether the session shows the user's windows.
        /// </summary>
        internal static bool ShowsUserWindows(int state, int flags) =>
            state != StateDisconnected && flags != FlagsLocked;

        [DllImport("wtsapi32.dll")]
        private static extern bool WTSQuerySessionInformationW(
            IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytesReturned);

        [DllImport("wtsapi32.dll")]
        private static extern void WTSFreeMemory(IntPtr memory);
    }
}
