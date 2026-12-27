using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

using Microsoft.Win32.SafeHandles;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>
    /// A command running in a Windows pseudoconsole: its output arrives as terminal text, and
    /// input is written as the characters a terminal sends.
    /// </summary>
    /// <remarks>
    /// Invariant: the process and everything it starts belong to a job that Windows kills when
    /// its last handle closes, so nothing outlives <see cref="Dispose"/> or the Revit process.
    /// Both callbacks arrive on background threads; the exit callback comes after the last
    /// output, and neither comes after <see cref="Dispose"/>.
    /// Needs Windows 10 1809 or later; see <see cref="IsSupported"/>.
    /// </remarks>
    internal sealed class AgentTerminalProcess : IDisposable {
        private const int ReadBufferSize = 4096;
        private const uint ExtendedStartupInfoPresent = 0x00080000;
        private const uint CreateSuspended = 0x00000004;
        private const int StartfUseStdHandles = 0x00000100;
        private const int JobObjectExtendedLimitInformation = 9;
        private const uint JobObjectLimitKillOnJobClose = 0x00002000;
        private const uint Infinite = 0xFFFFFFFF;
        private static readonly IntPtr ProcThreadAttributePseudoConsole = (IntPtr)0x00020016;

        private readonly object sync = new object();
        private readonly Action<string> onOutput;
        private readonly Action<int> onExit;
        private FileStream input;
        private FileStream output;
        private IntPtr console;
        private IntPtr job;
        private IntPtr process;
        private volatile bool disposed;

        private AgentTerminalProcess(Action<string> onOutput, Action<int> onExit) {
            this.onOutput = onOutput;
            this.onExit = onExit;
        }

        /// <summary>Whether this Windows has pseudoconsoles.</summary>
        public static bool IsSupported =>
            GetProcAddress(GetModuleHandle("kernel32.dll"), "CreatePseudoConsole") != IntPtr.Zero;

        public int Id { get; private set; }

        /// <summary>
        /// Starts <paramref name="commandLine"/> in a new pseudoconsole of
        /// <paramref name="columns"/> by <paramref name="rows"/> cells, with Revit's environment.
        /// </summary>
        /// <remarks>
        /// Clears the calling process's flag that ignores Ctrl+C first, because the command
        /// would inherit it and Ctrl+C in the terminal would do nothing.
        /// </remarks>
        /// <exception cref="Win32Exception">When Windows can't create the console or the process.</exception>
        public static AgentTerminalProcess Start(
                string commandLine, string workingDirectory, int columns, int rows,
                Action<string> onOutput, Action<int> onExit) {
            var terminal = new AgentTerminalProcess(onOutput, onExit);
            try {
                terminal.Launch(commandLine, workingDirectory, Size(columns, rows));
                return terminal;
            }
            catch {
                terminal.CloseHandles();
                throw;
            }
        }

        public void Write(string text) {
            var bytes = Encoding.UTF8.GetBytes(text);
            lock (sync) {
                if (input == null)
                    return;
                try {
                    input.Write(bytes, 0, bytes.Length);
                    input.Flush();
                }
                catch (IOException) {
                }
            }
        }

        public void Resize(int columns, int rows) {
            lock (sync) {
                if (console != IntPtr.Zero)
                    ResizePseudoConsole(console, Size(columns, rows));
            }
        }

        /// <summary>Kills the process tree without waiting for it.</summary>
        public void Dispose() {
            lock (sync) {
                disposed = true;
                input?.Dispose();
                input = null;
                Close(ref job);
            }
        }

        private static Coord Size(int columns, int rows) {
            return new Coord {
                X = (short)Math.Max(1, Math.Min(columns, short.MaxValue)),
                Y = (short)Math.Max(1, Math.Min(rows, short.MaxValue)),
            };
        }

        private void Launch(string commandLine, string workingDirectory, Coord size) {
            SafeFileHandle consoleInput = null, consoleOutput = null;
            var attributes = IntPtr.Zero;
            var information = new ProcessInformation();
            try {
                Check(CreatePipe(out consoleInput, out var inputWriter, IntPtr.Zero, 0));
                input = new FileStream(inputWriter, FileAccess.Write);
                Check(CreatePipe(out var outputReader, out consoleOutput, IntPtr.Zero, 0));
                output = new FileStream(outputReader, FileAccess.Read);
                var result = CreatePseudoConsole(size, consoleInput, consoleOutput, 0, out console);
                if (result != 0)
                    Marshal.ThrowExceptionForHR(result);

                attributes = PseudoConsoleAttributes(console);
                var startup = new StartupInfoEx { AttributeList = attributes };
                startup.StartupInfo.Size = Marshal.SizeOf<StartupInfoEx>();
                startup.StartupInfo.Flags = StartfUseStdHandles;

                job = CreateKillOnCloseJob();
                SetConsoleCtrlHandler(IntPtr.Zero, false);
                Check(CreateProcess(
                    null, new StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero, false,
                    ExtendedStartupInfoPresent | CreateSuspended, IntPtr.Zero, workingDirectory,
                    ref startup, out information));
                process = information.Process;
                Id = information.ProcessId;
                if (!AssignProcessToJobObject(job, process)) {
                    var error = Marshal.GetLastWin32Error();
                    TerminateProcess(process, 1);
                    throw new Win32Exception(error);
                }
                ResumeThread(information.Thread);
            }
            finally {
                if (information.Thread != IntPtr.Zero)
                    CloseHandle(information.Thread);
                if (attributes != IntPtr.Zero) {
                    DeleteProcThreadAttributeList(attributes);
                    Marshal.FreeHGlobal(attributes);
                }
                consoleInput?.Dispose();
                consoleOutput?.Dispose();
            }

            var reader = new Thread(ReadOutput) { IsBackground = true, Name = "pyRevit agent terminal output" };
            reader.Start();
            new Thread(() => WaitForExit(reader)) { IsBackground = true, Name = "pyRevit agent terminal exit" }.Start();
        }

        private void ReadOutput() {
            var decoder = Encoding.UTF8.GetDecoder();
            var bytes = new byte[ReadBufferSize];
            var chars = new char[Encoding.UTF8.GetMaxCharCount(ReadBufferSize)];
            try {
                int count;
                while ((count = output.Read(bytes, 0, bytes.Length)) > 0) {
                    var length = decoder.GetChars(bytes, 0, count, chars, 0);
                    if (length > 0 && !disposed)
                        onOutput(new string(chars, 0, length));
                }
            }
            catch (IOException) {
            }
            catch (ObjectDisposedException) {
            }
        }

        /// <remarks>
        /// Closing the pseudoconsole flushes what is left of the output and ends the reader, and
        /// blocks on older Windows until the reader has taken it, so it runs on this thread.
        /// </remarks>
        private void WaitForExit(Thread reader) {
            WaitForSingleObject(process, Infinite);
            GetExitCodeProcess(process, out var exitCode);
            IntPtr closing;
            lock (sync) {
                closing = console;
                console = IntPtr.Zero;
            }
            if (closing != IntPtr.Zero)
                ClosePseudoConsole(closing);
            reader.Join();
            CloseHandles();
            if (!disposed)
                onExit(unchecked((int)exitCode));
        }

        private void CloseHandles() {
            lock (sync) {
                input?.Dispose();
                input = null;
                output?.Dispose();
                if (console != IntPtr.Zero)
                    ClosePseudoConsole(console);
                console = IntPtr.Zero;
                Close(ref job);
                Close(ref process);
            }
        }

        private static void Close(ref IntPtr handle) {
            if (handle != IntPtr.Zero)
                CloseHandle(handle);
            handle = IntPtr.Zero;
        }

        private static void Check(bool succeeded) {
            if (!succeeded)
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        private static IntPtr PseudoConsoleAttributes(IntPtr console) {
            var size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            var attributes = Marshal.AllocHGlobal(size);
            if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref size)) {
                var error = Marshal.GetLastWin32Error();
                Marshal.FreeHGlobal(attributes);
                throw new Win32Exception(error);
            }
            if (!UpdateProcThreadAttribute(
                    attributes, 0, ProcThreadAttributePseudoConsole, console, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero)) {
                var error = Marshal.GetLastWin32Error();
                DeleteProcThreadAttributeList(attributes);
                Marshal.FreeHGlobal(attributes);
                throw new Win32Exception(error);
            }
            return attributes;
        }

        private static IntPtr CreateKillOnCloseJob() {
            var job = CreateJobObject(IntPtr.Zero, null);
            Check(job != IntPtr.Zero);
            var limits = new ExtendedLimitInformation();
            limits.BasicLimitInformation.LimitFlags = JobObjectLimitKillOnJobClose;
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref limits, Marshal.SizeOf<ExtendedLimitInformation>())) {
                var error = Marshal.GetLastWin32Error();
                CloseHandle(job);
                throw new Win32Exception(error);
            }
            return job;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Coord {
            public short X;
            public short Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfo {
            public int Size;
            public IntPtr Reserved;
            public IntPtr Desktop;
            public IntPtr Title;
            public int X;
            public int Y;
            public int XSize;
            public int YSize;
            public int XCountChars;
            public int YCountChars;
            public int FillAttribute;
            public int Flags;
            public short ShowWindow;
            public short Reserved2Size;
            public IntPtr Reserved2;
            public IntPtr StdInput;
            public IntPtr StdOutput;
            public IntPtr StdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfoEx {
            public StartupInfo StartupInfo;
            public IntPtr AttributeList;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInformation {
            public IntPtr Process;
            public IntPtr Thread;
            public int ProcessId;
            public int ThreadId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicLimitInformation {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimitInformation {
            public BasicLimitInformation BasicLimitInformation;
            public IoCounters IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CreatePipe(out SafeFileHandle readPipe, out SafeFileHandle writePipe, IntPtr attributes, int size);

        [DllImport("kernel32.dll")]
        private static extern int CreatePseudoConsole(Coord size, SafeFileHandle input, SafeFileHandle output, uint flags, out IntPtr console);

        [DllImport("kernel32.dll")]
        private static extern int ResizePseudoConsole(IntPtr console, Coord size);

        [DllImport("kernel32.dll")]
        private static extern void ClosePseudoConsole(IntPtr console);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool UpdateProcThreadAttribute(
            IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previousValue, IntPtr returnSize);

        [DllImport("kernel32.dll")]
        private static extern void DeleteProcThreadAttributeList(IntPtr list);

        [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcess(
            string applicationName, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
            bool inheritHandles, uint creationFlags, IntPtr environment, string currentDirectory,
            ref StartupInfoEx startupInfo, out ProcessInformation processInformation);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr attributes, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(IntPtr job, int informationClass, ref ExtendedLimitInformation information, int length);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll")]
        private static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);

        [DllImport("kernel32.dll")]
        private static extern uint ResumeThread(IntPtr thread);

        [DllImport("kernel32.dll")]
        private static extern bool TerminateProcess(IntPtr process, uint exitCode);

        [DllImport("kernel32.dll")]
        private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

        [DllImport("kernel32.dll")]
        private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string moduleName);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
        private static extern IntPtr GetProcAddress(IntPtr module, string procedureName);
    }
}
