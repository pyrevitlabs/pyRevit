using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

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
        private const int PathCapacity = 32768;

        private const string HandedOverKey = "PyRevitCPythonHandedOverDll";

        /// <summary>
        /// The value <see cref="Prepare"/> handed to pythonnet, then the full path it stands for.
        /// </summary>
        /// <remarks>
        /// A Reload can load a new copy of this assembly, whose statics start empty, while the
        /// interpreter the value selected keeps running. The pair therefore lives in AppDomain data,
        /// which every copy of this assembly reads and writes alike.
        /// </remarks>
        private static string[] HandedOver {
            get { return AppDomain.CurrentDomain.GetData(HandedOverKey) as string[]; }
            set { AppDomain.CurrentDomain.SetData(HandedOverKey, value); }
        }

        /// <summary>
        /// Returns the value to assign to <c>Runtime.PythonDLL</c> for <paramref name="dllPath"/>.
        /// </summary>
        /// <param name="dllPath">Full path of the CPython DLL of the configured engine.</param>
        /// <returns>
        /// <paramref name="dllPath"/> when the ANSI code page represents it. Otherwise the DLL is
        /// loaded here by its full path and the result is a name pythonnet's own load resolves to
        /// that module: the file name while no other loaded module has it, or the short (8.3) path,
        /// since Windows does not say which module a bare name selects once several share it.
        /// </returns>
        /// <exception cref="Win32Exception">Windows could not load the DLL by its full path.</exception>
        /// <exception cref="InvalidOperationException">
        /// Another module of the same file name is loaded and the volume has no short path for
        /// <paramref name="dllPath"/>, so no ANSI name selects the configured DLL. The message names
        /// both DLLs.
        /// </exception>
        /// <remarks>
        /// The DLL stays loaded only when a value is returned: any failure after the load releases it.
        /// </remarks>
        internal static string Prepare(string dllPath) {
            if (SurvivesAnsiMarshaling(dllPath))
                return dllPath;

            var loaded = LoadLibraryW(dllPath);
            if (loaded == IntPtr.Zero) {
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    string.Format("Could not load the Python DLL at {0}", dllPath));
            }

            try {
                return HandOver(AnsiNameSelecting(dllPath, loaded), dllPath);
            }
            catch {
                FreeLibrary(loaded);
                throw;
            }
        }

        /// <summary>
        /// Tells whether <paramref name="runtimeValue"/>, a value <see cref="Prepare"/> returned
        /// earlier in this process, stands for the DLL at <paramref name="configuredPath"/>.
        /// </summary>
        /// <remarks>
        /// A bare name or a short path that <see cref="Prepare"/> handed over compares as the full
        /// path it was handed over for, also after a Reload, because Windows does not say which
        /// module a bare name finds once several of that name are loaded. Any other value is
        /// resolved to the module it names, and compared as text when it names none: by file name
        /// when it is one, which still tells Python versions apart.
        /// </remarks>
        internal static bool Matches(string configuredPath, string runtimeValue) {
            var handedOver = HandedOver;
            var running = handedOver != null
                    && string.Equals(runtimeValue, handedOver[0], StringComparison.OrdinalIgnoreCase)
                ? handedOver[1]
                : LoadedModulePath(runtimeValue) ?? runtimeValue;
            if (!Path.IsPathRooted(running)) {
                return string.Equals(
                    Path.GetFileName(configuredPath), running, StringComparison.OrdinalIgnoreCase);
            }
            return string.Equals(LongPath(configuredPath), LongPath(running), StringComparison.OrdinalIgnoreCase);
        }

        private static string AnsiNameSelecting(string dllPath, IntPtr loaded) {
            var fileName = Path.GetFileName(dllPath);
            var sameNamed = OtherLoadedModuleNamed(fileName, loaded);
            if (sameNamed == null)
                return fileName;

            var shortPath = WithBuffer(buffer => GetShortPathNameW(dllPath, buffer, (uint)buffer.Capacity));
            if (shortPath != null && SurvivesAnsiMarshaling(shortPath))
                return shortPath;

            throw new InvalidOperationException(string.Format(
                "Another {0} is already loaded in this process from {1}, and the configured one at {2} "
                    + "has no name the Windows code page can represent.",
                fileName, sameNamed, dllPath));
        }

        private static string HandOver(string value, string dllPath) {
            HandedOver = new[] { value, dllPath };
            return value;
        }

        private static string OtherLoadedModuleNamed(string fileName, IntPtr module) {
            using (var process = Process.GetCurrentProcess()) {
                foreach (ProcessModule candidate in process.Modules) {
                    if (candidate.BaseAddress != module
                            && string.Equals(candidate.ModuleName, fileName, StringComparison.OrdinalIgnoreCase))
                        return candidate.FileName;
                }
            }
            return null;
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

        private static string LoadedModulePath(string nameOrPath) {
            var module = GetModuleHandleW(nameOrPath);
            if (module == IntPtr.Zero)
                return null;
            return WithBuffer(buffer => GetModuleFileNameW(module, buffer, (uint)buffer.Capacity));
        }

        private static string LongPath(string path) {
            return WithBuffer(buffer => GetLongPathNameW(path, buffer, (uint)buffer.Capacity)) ?? path;
        }

        private static string WithBuffer(Func<StringBuilder, uint> fill) {
            var buffer = new StringBuilder(PathCapacity);
            var length = fill(buffer);
            return length == 0 || length >= buffer.Capacity ? null : buffer.ToString();
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr LoadLibraryW(string path);

        [DllImport("kernel32.dll")]
        private static extern bool FreeLibrary(IntPtr module);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr GetModuleHandleW(string nameOrPath);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint GetModuleFileNameW(IntPtr module, StringBuilder path, uint capacity);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint GetShortPathNameW(string path, StringBuilder shortPath, uint capacity);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint GetLongPathNameW(string path, StringBuilder longPath, uint capacity);
    }
}
