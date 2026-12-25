using System;
using System.IO;

namespace pyRevitLabs.PyRevit.Tests {
    /// <summary>
    /// Covers the type of an installed extension, which decides the config section its settings are written to (#4547).
    /// </summary>
    [TestFixture]
    [Category("HostFree")]
    [Category("Integration")]
    public class PyRevitExtensionTypeTests {
        private string _root;

        [SetUp]
        public void SetUp() => _root = Path.Combine(Path.GetTempPath(), $"exttype_{Guid.NewGuid():N}");

        [TearDown]
        public void TearDown() => Directory.Delete(_root, true);

        private PyRevitExtension Install(string folderName, string definition = null) {
            var folder = Directory.CreateDirectory(Path.Combine(_root, folderName)).FullName;
            if (definition != null)
                File.WriteAllText(PyRevitExtension.GetExtensionDefFilePath(folder), definition);
            return new PyRevitExtension(folder);
        }

        [TestCase("Tool.extension", PyRevitExtensionTypes.UIExtension)]
        [TestCase("Tool.lib", PyRevitExtensionTypes.LibraryExtension)]
        [Category("Regression")]
        public void Type_WithoutDefinition_ComesFromTheFolderPostfix(string folderName, PyRevitExtensionTypes expected) {
            var extension = Install(folderName);

            Assert.That(extension.Type, Is.EqualTo(expected));
            Assert.That(extension.ConfigName, Is.EqualTo(folderName));
        }

        [Test]
        [Category("Regression")]
        public void Type_WhenTheDefinitionNamesNone_ComesFromTheFolderPostfix() {
            var extension = Install("Tool.extension", "{ \"name\": \"Tool\" }");

            Assert.That(extension.Type, Is.EqualTo(PyRevitExtensionTypes.UIExtension));
        }

        [Test]
        public void Type_WhenTheDefinitionNamesOne_ComesFromTheDefinition() {
            var extension = Install("Tool.extension", "{ \"name\": \"Tool\", \"type\": \"lib\" }");

            Assert.That(extension.Type, Is.EqualTo(PyRevitExtensionTypes.LibraryExtension));
        }
    }
}
