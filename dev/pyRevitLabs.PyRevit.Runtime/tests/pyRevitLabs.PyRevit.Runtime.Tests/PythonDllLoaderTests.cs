using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

using NUnit.Framework;

using PyRevitLabs.PyRevit.Runtime;

namespace pyRevitLabs.PyRevit.Runtime.Tests {
    /// <summary>
    /// Verifies that the CPython DLL stays loadable through pythonnet's ANSI import when pyRevit sits
    /// in a folder the Windows code page cannot represent (pyRevit#4334).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    [Category("HostFree")]
    [Category("Integration")]
    [Category("Regression")]
    public class PythonDllLoaderTests {
        private const string FolderNoLegacyCodePageRepresents =
            "\u043a\u043b\u043e\u043d-\u514b\u9686-\u0e44\u0e17\u0e22-\u05e2\u05d1\u05e8";

        private string _root = null!;

        /// <summary>Creates a folder whose name mixes Cyrillic, CJK, Thai and Hebrew.</summary>
        [SetUp]
        public void CreateFolder() {
            _root = Path.Combine(Path.GetTempPath(), "pyrevit-dll-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_root, FolderNoLegacyCodePageRepresents));
        }

        /// <summary>Removes the folder once the copied DLLs are unloaded.</summary>
        [TearDown]
        public void RemoveFolder() {
            try {
                Directory.Delete(_root, true);
            }
            catch (IOException) {
            }
            catch (UnauthorizedAccessException) {
            }
        }

        /// <summary>A path the code page represents is handed to pythonnet unchanged and untouched.</summary>
        [Test]
        public void Prepare_KeepsAPathTheCodePageRepresents() {
            const string path = @"C:\Program Files\pyRevit\bin\cengines\CPY3123\python312.dll";

            Assert.That(PythonDllLoader.Prepare(path), Is.EqualTo(path));
        }

        /// <summary>
        /// The value handed to pythonnet loads the DLL from the folder through an ANSI import, which
        /// is how pythonnet loads it.
        /// </summary>
        [Test]
        public void Prepare_LetsAnAnsiImportLoadTheDll_FromAFolderOutsideTheCodePage() {
            var dll = CopyDll(FolderNoLegacyCodePageRepresents, UniqueDllName());

            var prepared = PythonDllLoader.Prepare(dll);
            var module = LoadLibraryThroughAnsiImport(prepared);
            try {
                Assert.That(module, Is.Not.EqualTo(IntPtr.Zero), "the ANSI import could not load \"" + prepared + "\"");
                Assert.That(ModulePath(module), Is.EqualTo(dll).IgnoreCase);
                if (!PythonDllLoader.SurvivesAnsiMarshaling(dll))
                    Assert.That(prepared, Is.EqualTo(Path.GetFileName(dll)));
            }
            finally {
                Unload(dll);
            }
        }

        /// <summary>
        /// With another DLL of the same file name loaded first, the value handed to pythonnet still
        /// selects the configured DLL, or no value is handed over at all.
        /// </summary>
        [Test]
        public void Prepare_NeverSelectsAnotherLoadedDllOfTheSameName() {
            var name = UniqueDllName();
            var other = CopyDll("other", name);
            var configured = CopyDll(FolderNoLegacyCodePageRepresents, name);
            Assert.That(LoadLibraryW(other), Is.Not.EqualTo(IntPtr.Zero));
            try {
                string prepared;
                try {
                    prepared = PythonDllLoader.Prepare(configured);
                }
                catch (InvalidOperationException collision) {
                    Assert.That(collision.Message, Does.Contain(configured));
                    Assert.That(collision.Message, Does.Contain(other).IgnoreCase);
                    Assert.That(GetModuleHandleW(configured), Is.EqualTo(IntPtr.Zero), "the rejected DLL stayed loaded");
                    return;
                }

                var module = LoadLibraryThroughAnsiImport(prepared);
                Assert.That(module, Is.Not.EqualTo(IntPtr.Zero), "the ANSI import could not load \"" + prepared + "\"");
                Assert.That(ModulePath(module), Is.EqualTo(configured).IgnoreCase);
            }
            finally {
                Unload(configured);
                Unload(other);
            }
        }

        /// <summary>
        /// With another DLL of the same file name loaded after the configured one, the bare file
        /// name is not handed over: Windows does not say which of the two it selects.
        /// </summary>
        [Test]
        public void Prepare_NeverHandsOverAFileNameTwoLoadedDllsShare() {
            var name = UniqueDllName();
            var configured = CopyDll(FolderNoLegacyCodePageRepresents, name);
            var other = CopyDll("other", name);
            if (PythonDllLoader.SurvivesAnsiMarshaling(configured)) {
                Assert.That(PythonDllLoader.Prepare(configured), Is.EqualTo(configured));
                return;
            }

            try {
                Assert.That(PythonDllLoader.Prepare(configured), Is.EqualTo(name));
                Assert.That(LoadLibraryW(other), Is.Not.EqualTo(IntPtr.Zero));

                string prepared;
                try {
                    prepared = PythonDllLoader.Prepare(configured);
                }
                catch (InvalidOperationException collision) {
                    Assert.That(collision.Message, Does.Contain(other).IgnoreCase);
                    return;
                }

                Assert.That(prepared, Is.Not.EqualTo(name));
                Assert.That(ModulePath(LoadLibraryThroughAnsiImport(prepared)), Is.EqualTo(configured).IgnoreCase);
            }
            finally {
                Unload(configured);
                Unload(other);
            }
        }

        /// <summary>A DLL Windows cannot load fails with its path, unless the path needed no help.</summary>
        [Test]
        public void Prepare_NamesThePath_WhenTheDllIsMissing() {
            var missing = Path.Combine(_root, FolderNoLegacyCodePageRepresents, "missing.dll");

            if (PythonDllLoader.SurvivesAnsiMarshaling(missing)) {
                Assert.That(PythonDllLoader.Prepare(missing), Is.EqualTo(missing));
                return;
            }

            var failure = Assert.Throws<System.ComponentModel.Win32Exception>(() => PythonDllLoader.Prepare(missing));
            Assert.That(failure!.Message, Does.Contain(missing));
        }

        /// <summary>Values that name no loaded module compare as text, by file name for a bare name.</summary>
        [TestCase(@"C:\pyRevit\bin\cengines\CPY3123\python312.dll", @"c:\pyrevit\bin\cengines\cpy3123\PYTHON312.DLL", true)]
        [TestCase(@"C:\pyRevit\bin\cengines\CPY3123\python312.dll", "python312.dll", true)]
        [TestCase(@"C:\pyRevit\bin\cengines\CPY3133\python313.dll", "python312.dll", false)]
        [TestCase(@"C:\pyRevit\bin\cengines\CPY3133\python313.dll", @"C:\pyRevit\bin\cengines\CPY3123\python312.dll", false)]
        public void Matches_ComparesWhatPrepareReturned(string configuredPath, string runtimeValue, bool expected) {
            Assert.That(PythonDllLoader.Matches(configuredPath, runtimeValue), Is.EqualTo(expected));
        }

        /// <summary>
        /// A bare name stands for the DLL it loaded, so the same file name in another folder is a
        /// different DLL and still raises the restart warning.
        /// </summary>
        [Test]
        public void Matches_TellsFoldersApart_ForAValueThatNamesALoadedDll() {
            var name = UniqueDllName();
            var running = CopyDll(FolderNoLegacyCodePageRepresents, name);
            var elsewhere = CopyDll("elsewhere", name);

            var prepared = PythonDllLoader.Prepare(running);
            var module = LoadLibraryThroughAnsiImport(prepared);
            try {
                Assert.That(module, Is.Not.EqualTo(IntPtr.Zero));
                Assert.That(PythonDllLoader.Matches(running, prepared), Is.True);
                Assert.That(PythonDllLoader.Matches(elsewhere, prepared), Is.False);
            }
            finally {
                Unload(running);
            }
        }

        /// <summary>
        /// A Reload can load a new copy of the runtime assembly while the interpreter keeps running.
        /// The copy compares a handed-over value as the DLL it was handed over for, without asking
        /// Windows which module has that file name by then.
        /// </summary>
        [Test]
        public void Matches_KeepsWhatWasHandedOver_InANewCopyOfTheAssembly() {
            var name = UniqueDllName();
            var running = CopyDll(FolderNoLegacyCodePageRepresents, name);
            var elsewhere = CopyDll("elsewhere", name);

            var prepared = PythonDllLoader.Prepare(running);
            Unload(running);

            var copy = Assembly.Load(File.ReadAllBytes(typeof(PythonDllLoader).Assembly.Location));
            var matches = copy.GetType(typeof(PythonDllLoader).FullName!)!
                .GetMethod(nameof(PythonDllLoader.Matches), BindingFlags.Static | BindingFlags.NonPublic)!;

            Assert.That(copy, Is.Not.SameAs(typeof(PythonDllLoader).Assembly));
            Assert.That(matches.Invoke(null, new object[] { running, prepared }), Is.True);
            Assert.That(matches.Invoke(null, new object[] { elsewhere, prepared }), Is.False);
        }

        private static string UniqueDllName() {
            return "pyrevit-probe-" + Guid.NewGuid().ToString("N") + ".dll";
        }

        private string CopyDll(string folder, string name) {
            var directory = Path.Combine(_root, folder);
            Directory.CreateDirectory(directory);
            var dll = Path.Combine(directory, name);
            File.Copy(Path.Combine(Environment.SystemDirectory, "msimg32.dll"), dll);
            return dll;
        }

        private static string ModulePath(IntPtr module) {
            var buffer = new StringBuilder(1024);
            GetModuleFileNameW(module, buffer, (uint)buffer.Capacity);
            var longPath = new StringBuilder(1024);
            return GetLongPathNameW(buffer.ToString(), longPath, (uint)longPath.Capacity) == 0
                ? buffer.ToString()
                : longPath.ToString();
        }

        private static void Unload(string dll) {
            for (var attempt = 0; attempt < 4; attempt++) {
                var module = GetModuleHandleW(dll);
                if (module == IntPtr.Zero)
                    return;
                FreeLibrary(module);
            }
        }

        [DllImport("kernel32.dll", EntryPoint = "LoadLibrary", SetLastError = true)]
        private static extern IntPtr LoadLibraryThroughAnsiImport(string dllToLoad);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr LoadLibraryW(string path);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint GetModuleFileNameW(IntPtr module, StringBuilder path, uint size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint GetLongPathNameW(string path, StringBuilder longPath, uint size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr GetModuleHandleW(string path);

        [DllImport("kernel32.dll")]
        private static extern bool FreeLibrary(IntPtr module);
    }
}
