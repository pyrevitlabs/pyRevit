using System;
using System.Runtime.InteropServices;

namespace PyRevitLabs.PyRevit.Runtime {
    [StructLayout(LayoutKind.Sequential)]
    internal struct ScreenRect {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public ScreenRect(int left, int top, int right, int bottom) {
            Left = left;
            Top = top;
            Right = right;
            Bottom = bottom;
        }

        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    /// <summary>
    /// Window placement across monitors in Win32 screen pixels. WPF's <c>Left</c> and <c>Top</c>
    /// are scaled by the DPI of the monitor the window is on now, so they cannot address a
    /// position on a monitor with a different scale.
    /// </summary>
    internal static class ScriptConsolePlacement {
        private const uint MonitorDefaultToNearest = 2;
        private const uint SetWindowPosNoSize = 0x0001;
        private const uint SetWindowPosNoZOrder = 0x0004;
        private const uint SetWindowPosNoActivate = 0x0010;

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo {
            public int Size;
            public ScreenRect Monitor;
            public ScreenRect WorkArea;
            public uint Flags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr windowHandle, uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorInfo(IntPtr monitorHandle, ref MonitorInfo monitorInfo);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr windowHandle, out ScreenRect rect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(
            IntPtr windowHandle, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

        /// <summary>
        /// Centers a window on the work area of the monitor that holds most of the anchor window.
        /// Returns false, leaving the caller to place the window, when either handle is unusable.
        /// </summary>
        internal static bool CenterOnMonitorOf(IntPtr windowHandle, IntPtr anchorHandle) {
            if (windowHandle == IntPtr.Zero || anchorHandle == IntPtr.Zero)
                return false;

            var monitorInfo = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (!GetMonitorInfo(MonitorFromWindow(anchorHandle, MonitorDefaultToNearest), ref monitorInfo))
                return false;

            var workArea = monitorInfo.WorkArea;
            if (!MoveOntoMonitorSoWindowTakesItsScale(windowHandle, workArea))
                return false;

            ScreenRect current;
            if (!GetWindowRect(windowHandle, out current))
                return false;

            var target = CenterWithin(workArea, current.Width, current.Height);
            return SetWindowPos(
                windowHandle, IntPtr.Zero, target.Left, target.Top, target.Width, target.Height,
                SetWindowPosNoZOrder | SetWindowPosNoActivate);
        }

        /// <summary>
        /// A rectangle of the given size centered in the area, shrunk to the area where it is
        /// larger so the title bar stays reachable.
        /// </summary>
        internal static ScreenRect CenterWithin(ScreenRect area, int width, int height) {
            var fittedWidth = Math.Min(width, area.Width);
            var fittedHeight = Math.Min(height, area.Height);
            var left = area.Left + (area.Width - fittedWidth) / 2;
            var top = area.Top + (area.Height - fittedHeight) / 2;
            return new ScreenRect(left, top, left + fittedWidth, top + fittedHeight);
        }

        private static bool MoveOntoMonitorSoWindowTakesItsScale(IntPtr windowHandle, ScreenRect workArea) {
            return SetWindowPos(
                windowHandle, IntPtr.Zero, workArea.Left, workArea.Top, 0, 0,
                SetWindowPosNoSize | SetWindowPosNoZOrder | SetWindowPosNoActivate);
        }
    }
}
