using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

using NUnit.Framework;

using PyRevitLabs.PyRevit.Runtime;

namespace pyRevitLabs.PyRevit.Runtime.Tests {
    /// <summary>
    /// Verifies that the CPython DLL stays loadable through pythonnet's ANSI import when pyRevit sits
    /// in a folder the Windows code page cannot represent.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    [Category("HostFree")]
    [Category("Unit")]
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

        /// <summary>Removes the folder once the copied DLL is unloaded.</summary>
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
            var dll = Path.Combine(_root, FolderNoLegacyCodePageRepresents, "pyrevit-probe-" + Guid.NewGuid().ToString("N") + ".dll");
            File.Copy(Path.Combine(Environment.SystemDirectory, "msimg32.dll"), dll);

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

        /// <summary>Windows cannot load a missing DLL, and the failure names the path.</summary>
        [Test]
        public void Prepare_NamesThePath_WhenTheDllIsMissing() {
            var missing = Path.Combine(_root, FolderNoLegacyCodePageRepresents, "missing.dll");
            Assume.That(PythonDllLoader.SurvivesAnsiMarshaling(missing), Is.False, "the code page represents every character");

            var failure = Assert.Throws<System.ComponentModel.Win32Exception>(() => PythonDllLoader.Prepare(missing));

            Assert.That(failure!.Message, Does.Contain(missing));
        }

        /// <summary>The version check compares full paths, or file names once a bare name was handed over.</summary>
        [TestCase(@"C:\pyRevit\bin\cengines\CPY3123\python312.dll", @"c:\pyrevit\bin\cengines\cpy3123\PYTHON312.DLL", true)]
        [TestCase(@"C:\pyRevit\bin\cengines\CPY3123\python312.dll", "python312.dll", true)]
        [TestCase(@"C:\pyRevit\bin\cengines\CPY3133\python313.dll", "python312.dll", false)]
        [TestCase(@"C:\pyRevit\bin\cengines\CPY3133\python313.dll", @"C:\pyRevit\bin\cengines\CPY3123\python312.dll", false)]
        public void Matches_ComparesWhatPrepareReturned(string configuredPath, string runtimeValue, bool expected) {
            Assert.That(PythonDllLoader.Matches(configuredPath, runtimeValue), Is.EqualTo(expected));
        }

        private static string ModulePath(IntPtr module) {
            var buffer = new StringBuilder(1024);
            GetModuleFileNameW(module, buffer, (uint)buffer.Capacity);
            return buffer.ToString();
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

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint GetModuleFileNameW(IntPtr module, StringBuilder path, uint size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr GetModuleHandleW(string path);

        [DllImport("kernel32.dll")]
        private static extern bool FreeLibrary(IntPtr module);
    }
}
