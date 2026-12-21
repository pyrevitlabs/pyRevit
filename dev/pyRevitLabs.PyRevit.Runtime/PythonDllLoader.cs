using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace PyRevitLabs.PyRevit.Runtime {
    /// <summary>
    /// Makes the CPython DLL loadable by pythonnet when its path has characters the Windows ANSI
    /// code page cannot represent.
    /// </summary>
    /// <remarks>
    /// <para>
    /// pythonnet loads the DLL named by <c>Runtime.PythonDLL</c> through an ANSI <c>LoadLibrary</c>
    /// import. A path with characters outside the system code page (a pyRevit folder under a
    /// Cyrillic or CJK user name on a Western Windows, for example) reaches Windows with other
    /// characters in their place, the load fails inside pythonnet's type initializer, and no
    /// CPython command can run until Revit restarts.
    /// </para>
    /// <para>
    /// Important: <see cref="Prepare"/> has to run before anything touches pythonnet's native
    /// functions, because a failed type initializer is never retried in the process.
    /// </para>
    /// </remarks>
    internal static class PythonDllLoader {
        /// <summary>
        /// Returns the value to assign to <c>Runtime.PythonDLL</c> for <paramref name="dllPath"/>.
        /// </summary>
        /// <param name="dllPath">Full path of the CPython DLL of the configured engine.</param>
        /// <returns>
        /// <paramref name="dllPath"/> when the ANSI code page represents it. Otherwise the DLL's file
        /// name, after the DLL was loaded here by its full path: Windows resolves a load by bare name
        /// to a module that is already in the process, so pythonnet's own load finds this one.
        /// </returns>
        /// <exception cref="Win32Exception">Windows could not load the DLL by its full path.</exception>
        internal static string Prepare(string dllPath) {
            if (SurvivesAnsiMarshaling(dllPath))
                return dllPath;
            if (LoadLibraryW(dllPath) == IntPtr.Zero) {
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    string.Format("Could not load the Python DLL at {0}", dllPath));
            }
            return Path.GetFileName(dllPath);
        }

        /// <summary>
        /// Tells whether <paramref name="runtimeValue"/>, a value <see cref="Prepare"/> returned
        /// earlier in this process, stands for the DLL at <paramref name="configuredPath"/>.
        /// </summary>
        /// <remarks>
        /// A bare file name is compared with the file name of <paramref name="configuredPath"/>,
        /// which is enough to tell Python versions apart: each has its own DLL name.
        /// </remarks>
        internal static bool Matches(string configuredPath, string runtimeValue) {
            var expected = Path.IsPathRooted(runtimeValue) ? configuredPath : Path.GetFileName(configuredPath);
            return string.Equals(expected, runtimeValue, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool SurvivesAnsiMarshaling(string text) {
            var ansi = Marshal.StringToHGlobalAnsi(text);
            try {
                return string.Equals(Marshal.PtrToStringAnsi(ansi), text, StringComparison.Ordinal);
            }
            finally {
                Marshal.FreeHGlobal(ansi);
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr LoadLibraryW(string path);
    }
}
