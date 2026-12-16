using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

using NUnit.Framework;

namespace pyRevitLabs.Common.Tests {
    /// <summary>
    ///     Staging and replace behavior of <c>CommonUtils.DownloadFile</c>: the download goes to a
    ///     temporary file next to the target, and only a complete download replaces the target.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    [Category("HostFree")]
    [Category("Integration")]
    public class DownloadFileTests {
        private HttpClient _originalClient;
        private Func<bool> _originalCheck;
        private string _dir;

        [SetUp]
        public void SetUp() {
            _originalClient = CommonUtils.HttpClient;
            _originalCheck = CommonUtils.InternetCheck;
            _dir = Path.Combine(Path.GetTempPath(), "pyrevit-download-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            CommonUtils.InternetCheck = () => true;
        }

        [TearDown]
        public void TearDown() {
            CommonUtils.HttpClient = _originalClient;
            CommonUtils.InternetCheck = _originalCheck;
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, true);
        }

        [Test]
        public void WithoutInternet_ThrowsNoInternetAndLeavesTheDirectoryEmpty() {
            CommonUtils.InternetCheck = () => false;

            Assert.Throws<pyRevitNoInternetConnectionException>(() => CommonUtils.DownloadFile("http://test.invalid/f", Path.Combine(_dir, "file.bin")));

            Assert.That(Directory.GetFileSystemEntries(_dir), Is.Empty);
        }

        [Test]
        public void FailedDownload_LeavesNoStagedFileAndNoTarget() {
            UseResponse(() => new HttpResponseMessage(HttpStatusCode.NotFound));
            var target = Path.Combine(_dir, "file.bin");

            Assert.Throws<HttpRequestException>(() => CommonUtils.DownloadFile("http://test.invalid/f", target));

            Assert.That(Directory.GetFileSystemEntries(_dir), Is.Empty);
        }

        [Test]
        public void FailedDownload_KeepsTheExistingTarget() {
            UseResponse(() => new HttpResponseMessage(HttpStatusCode.NotFound));
            var target = Path.Combine(_dir, "file.bin");
            File.WriteAllText(target, "old");

            Assert.Throws<HttpRequestException>(() => CommonUtils.DownloadFile("http://test.invalid/f", target));

            Assert.That(File.ReadAllText(target), Is.EqualTo("old"));
            Assert.That(Directory.GetFiles(_dir), Is.EqualTo(new[] { target }));
        }

        [Test]
        public void DownloadCutMidStream_LeavesTheTargetAndNoStagedFile() {
            UseResponse(() => new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StreamContent(new FailingStream()),
            });
            var target = Path.Combine(_dir, "file.bin");
            File.WriteAllText(target, "old");

            Assert.Throws<IOException>(() => CommonUtils.DownloadFile("http://test.invalid/f", target));

            Assert.That(File.ReadAllText(target), Is.EqualTo("old"));
            Assert.That(Directory.GetFiles(_dir), Is.EqualTo(new[] { target }));
        }

        [Test]
        public void FailedReplace_KeepsTheOriginalAndRemovesTheStagedFile() {
            UseResponse(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("new") });
            var target = Path.Combine(_dir, "file.bin");
            File.WriteAllText(target, "old");

            using (new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.Throws<IOException>(() => CommonUtils.DownloadFile("http://test.invalid/f", target));

            Assert.That(File.ReadAllText(target), Is.EqualTo("old"));
            Assert.That(Directory.GetFiles(_dir), Is.EqualTo(new[] { target }));
        }

        [Test]
        public void Success_ReplacesTheExistingTarget() {
            UseResponse(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("new") });
            var target = Path.Combine(_dir, "file.bin");
            File.WriteAllText(target, "old");

            var result = CommonUtils.DownloadFile("http://test.invalid/f", target);

            Assert.That(result, Is.EqualTo(target));
            Assert.That(File.ReadAllText(target), Is.EqualTo("new"));
            Assert.That(Directory.GetFiles(_dir), Is.EqualTo(new[] { target }));
        }

        [Test]
        public void Success_CreatesAMissingTarget() {
            UseResponse(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("new") });
            var target = Path.Combine(_dir, "file.bin");

            CommonUtils.DownloadFile("http://test.invalid/f", target);

            Assert.That(File.ReadAllText(target), Is.EqualTo("new"));
            Assert.That(Directory.GetFiles(_dir), Is.EqualTo(new[] { target }));
        }

        private static void UseResponse(Func<HttpResponseMessage> response) {
            CommonUtils.HttpClient = new HttpClient(new StubHandler(response));
        }

        private sealed class StubHandler : HttpMessageHandler {
            private readonly Func<HttpResponseMessage> _response;

            public StubHandler(Func<HttpResponseMessage> response) {
                _response = response;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
                return Task.FromResult(_response());
            }
        }

        private sealed class FailingStream : Stream {
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new IOException("connection cut");
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
