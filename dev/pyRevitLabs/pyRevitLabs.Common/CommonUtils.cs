using OpenMcdf;
using System;
using System.ComponentModel;
using System.Text;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

using pyRevitLabs.NLog;
using System.Threading;

namespace pyRevitLabs.Common {
    public static class CommonUtils {
        // private static object ProgressLock = new object();
        // private static int lastReport;

        private static readonly Logger logger = LogManager.GetCurrentClassLogger();

        private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(30);

        /// <summary>HTTP client used by every request; internal so tests can swap it, never reassigned by production code.</summary>
        internal static HttpClient HttpClient;
        /// <summary>Connectivity check used by every request; internal so tests can stub it, never reassigned by production code.</summary>
        internal static Func<bool> InternetCheck = CheckInternetConnection;
        private static readonly HttpClient ConnectivityClient;

        static CommonUtils() {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            HttpClient = new HttpClient();
            HttpClient.DefaultRequestHeaders.UserAgent.ParseAdd("pyrevit-cli");
            ConnectivityClient = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        }

        [DllImport("ole32.dll")]
        private static extern int StgIsStorageFile([MarshalAs(UnmanagedType.LPWStr)] string pwcsName);

        public static bool VerifyFile(string filePath) {
            if (filePath != null && filePath != string.Empty)
                return System.IO.File.Exists(filePath);
            return false;
        }

        public static bool VerifyPath(string path) {
            if (path != null && path != string.Empty)
                return Directory.Exists(path);
            return false;
        }

        /// <summary>
        /// Expands %VAR% tokens in a user-supplied path (e.g. --dest=%LOCALAPPDATA%\pyRevit).
        /// Repeats until stable so nested values like TEMP=%LOCALAPPDATA%\Temp resolve fully.
        /// </summary>
        public static string ExpandEnvironmentPath(string path) {
            if (string.IsNullOrWhiteSpace(path))
                return path;
            return ExpandEnvironmentPathRecursive(path.Trim());
        }

        /// <summary>
        /// User temp directory with environment variables expanded (handles TEMP=%LOCALAPPDATA%\Temp).
        /// </summary>
        public static string GetUserTempDirectory() {
            var temp = Environment.GetEnvironmentVariable("TEMP");
            var candidate = !string.IsNullOrWhiteSpace(temp)
                ? ExpandEnvironmentPathRecursive(temp.Trim())
                : ExpandEnvironmentPathRecursive("%TEMP%");
            if (IsConcreteExpandedPath(candidate))
                return candidate;
            return Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static bool IsConcreteExpandedPath(string path) {
            return !string.IsNullOrWhiteSpace(path) && path.IndexOf('%') < 0;
        }

        private static string ExpandEnvironmentPathRecursive(string path) {
            var expanded = path;
            for (int pass = 0; pass < 8; pass++) {
                var next = Environment.ExpandEnvironmentVariables(expanded).Trim();
                if (string.Equals(next, expanded, StringComparison.OrdinalIgnoreCase))
                    break;
                expanded = next;
            }
            return expanded;
        }

        public static bool VerifyPythonScript(string path) {
            return VerifyFile(path) && path.ToLower().EndsWith(".py");
        }

        /// <summary>
        /// Deletes a folder with everything in it, including read-only files. Does nothing when it doesn't exist.
        /// </summary>
        /// <remarks>
        /// Important: links and junctions are removed without touching what they point to, whether the folder
        /// itself is one or they are inside it. Developers link the working folder of an extension into a clone
        /// or an extensions folder, and deleting those must not delete their work.
        /// </remarks>
        /// <exception cref="PyRevitException">A file or folder could not be deleted; the rest may be gone.</exception>
        public static void DeleteDirectory(string targetDir, bool verbose = true) {
            if (CommonUtils.VerifyPath(targetDir)) {
                if (verbose)
                    logger.Debug("Recursive deleting directory \"{0}\"", targetDir);

                try {
                    if (!File.GetAttributes(targetDir).HasFlag(FileAttributes.ReparsePoint))
                        DeleteDirectoryContents(targetDir);
                    Directory.Delete(targetDir, false);
                }
                catch (Exception ex) {
                    throw new PyRevitException(string.Format("Error recursive deleting directory \"{0}\" | {1}",
                                                             targetDir, ex.Message));
                }
            }
        }

        /// <summary>
        /// Deletes everything in a folder and keeps the folder. Does nothing when it doesn't exist.
        /// </summary>
        /// <remarks>
        /// Unlike <see cref="DeleteDirectory"/>, it empties the target when the folder itself is a link, as for a
        /// cache folder that was redirected to another drive. Links inside the folder are removed without
        /// touching what they point to.
        /// </remarks>
        public static void DeleteDirectoryContents(string targetDir) {
            if (!VerifyPath(targetDir))
                return;

            foreach (string file in Directory.GetFiles(targetDir)) {
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
            }

            foreach (string dir in Directory.GetDirectories(targetDir))
                DeleteDirectory(dir, verbose: false);
        }

        // helper for copying a directory recursively
        // @handled @logs
        public static void CopyDirectory(string sourceDir, string destDir) {
            EnsurePath(destDir);
            logger.Debug("Copying \"{0}\" to \"{1}\"", sourceDir, destDir);
            try {
                // create all of the directories
                foreach (string dirPath in Directory.GetDirectories(sourceDir, "*",
                    SearchOption.AllDirectories))
                    Directory.CreateDirectory(dirPath.Replace(sourceDir, destDir));

                // copy all the files & Replaces any files with the same name
                foreach (string newPath in Directory.GetFiles(sourceDir, "*.*",
                    SearchOption.AllDirectories))
                    System.IO.File.Copy(newPath, newPath.Replace(sourceDir, destDir), true);
            }
            catch (Exception ex) {
                throw new PyRevitException(
                    string.Format("Error copying \"{0}\" to \"{1}\" | {2}", sourceDir, destDir, ex.Message)
                    );
            }
        }

        public static void EnsurePath(string path) {
            Directory.CreateDirectory(path);
        }

        public static void EnsureFile(string filePath) {
            EnsurePath(Path.GetDirectoryName(filePath));
            if (!System.IO.File.Exists(filePath)) {
                var file = System.IO.File.CreateText(filePath);
                file.Close();
            }
        }

        public static string EnsureFileExtension(string filepath, string extension) => Path.ChangeExtension(filepath, extension);

        public static bool EnsureFileNameIsUnique(string targetDir, string fileName) {
            foreach (var subdir in Directory.GetDirectories(targetDir))
                if (Path.GetFileNameWithoutExtension(subdir).ToLower() == fileName.ToLower())
                    return false;

            foreach (var subFile in Directory.GetFiles(targetDir))
                if (Path.GetFileNameWithoutExtension(subFile).ToLower() == fileName.ToLower())
                    return false;

            return true;
        }

        public static string GetFileSignature(string filepath) {
            return Math.Abs(System.IO.File.GetLastWriteTimeUtc(filepath).GetHashCode()).ToString();
        }

        public static HttpResponseMessage GetHttpResponse(string url) {
            logger.Debug("Building HTTP request for: \"{0}\"", url);
            if (!InternetCheck())
                throw new pyRevitNoInternetConnectionException();

            return HttpClient.GetAsync(url).GetAwaiter().GetResult();
        }

        public static HttpResponseMessage SendHttpRequest(HttpRequestMessage request) {
            if (!InternetCheck())
                throw new pyRevitNoInternetConnectionException();

            return HttpClient.SendAsync(request).GetAwaiter().GetResult();
        }

        public static void CopyHttpContentToFile(HttpContent content, string destPath) {
            using (var stream = content.ReadAsStreamAsync().GetAwaiter().GetResult())
            using (var fileStream = File.Create(destPath))
                stream.CopyTo(fileStream);
        }

        public static string DownloadFile(string url, string destPath) {
            if (!InternetCheck())
                throw new pyRevitNoInternetConnectionException();

            var partialPath = destPath + "." + Guid.NewGuid().ToString("N") + ".download";
            var partialCreated = false;
            try {
                logger.Debug("Downloading \"{0}\"", url);
                using (var cancellation = new CancellationTokenSource(DownloadTimeout))
                using (var response = HttpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellation.Token).GetAwaiter().GetResult()) {
                    response.EnsureSuccessStatusCode();
                    using (var stream = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                    using (var fileStream = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write)) {
                        partialCreated = true;
                        stream.CopyToAsync(fileStream, 81920, cancellation.Token).GetAwaiter().GetResult();
                    }
                }

                if (File.Exists(destPath))
                    File.Replace(partialPath, destPath, null);
                else
                    File.Move(partialPath, destPath);
            }
            catch (Exception dlEx) {
                logger.Debug("Error downloading file. | {0}", dlEx.Message);
                if (partialCreated && File.Exists(partialPath))
                    File.Delete(partialPath);
                throw;
            }

            return destPath;
        }

        //private static void Client_DownloadProgressChanged(object sender, DownloadProgressChangedEventArgs e) {
        //    lock (ProgressLock) {
        //        if (e.ProgressPercentage > lastReport) {
        //            lastReport = e.ProgressPercentage;

        //            // build progress bar and print
        //            // =====>
        //            var pbar = string.Concat(Enumerable.Repeat("=", (int)((lastReport / 100.0) * 50.0))) + ">";
        //            // 4.57 KB/27.56 KB
        //            var sizePbar = string.Format("{0}/{1}", e.BytesReceived.CleanupSize(), e.TotalBytesToReceive.CleanupSize());

        //            // Downloading [==========================================>       ] 23.26 KB/27.56 KB
        //            string message = "";
        //            if (lastReport == 100) {
        //                if (e.UserState != null)
        //                    message = string.Format("\r{1}: Download complete ({0})", e.TotalBytesToReceive.CleanupSize(), (string)e.UserState);
        //                else
        //                    message = string.Format("\rDownload complete ({0})", e.TotalBytesToReceive.CleanupSize());
        //                Console.WriteLine("{0,-120}", message);
        //            }
        //            else {
        //                if (e.UserState != null)
        //                    message = string.Format("\r{2}: Downloading [{0,-50}] {1}", pbar, sizePbar, (string)e.UserState);
        //                else
        //                    message = string.Format("\rDownloading [{0,-50}] {1}", pbar, sizePbar);
        //                Console.Write("{0,-120}", message);
        //            }
        //        }
        //    }
        //}

        public static bool CheckInternetConnection() {
            try {
                using (var response = ConnectivityClient.GetAsync("http://clients3.google.com/generate_204")
                    .GetAwaiter().GetResult()) {
                    return response.IsSuccessStatusCode;
                }
            }
            catch {
                return false;
            }
        }

        public static byte[] GetStructuredStorageStream(string filePath, string streamName) {
            logger.Debug("Attempting to read \"{0}\" stream from structured storage file at \"{1}\"",
                         streamName, filePath);
            int res = StgIsStorageFile(filePath);

            if (res == 0) {
                using (var root = RootStorage.OpenRead(filePath)) {
                    logger.Debug("Opened structured storage root at \"{0}\"", filePath);
                    if (root.TryOpenStream(streamName, out CfbStream foundStream)) {
                        using (foundStream) {
                            long len = foundStream.Length;
                            if (len > int.MaxValue)
                                throw new NotSupportedException(
                                    string.Format("Structured storage stream \"{0}\" in \"{1}\" exceeds maximum supported size.",
                                                  streamName, filePath));
                            foundStream.Seek(0, SeekOrigin.Begin);
                            byte[] buffer = new byte[(int)len];
                            int offset = 0;
                            int remaining = buffer.Length;
                            while (remaining > 0) {
                                int read = foundStream.Read(buffer, offset, remaining);
                                if (read == 0)
                                    throw new InvalidDataException(
                                        string.Format("Structured storage stream \"{0}\" in \"{1}\" ended before declared length.",
                                                      streamName, filePath));
                                offset += read;
                                remaining -= read;
                            }
                            return buffer;
                        }
                    }
                    logger.Debug("Stream \"{0}\" not found in structured storage file \"{1}\"", streamName, filePath);
                    return null;
                }
            }
            else {
                throw new NotSupportedException("File is not a structured storage file");
            }
        }

        internal static ProcessStartInfo CreateShellStartInfo(string target) {
            return new ProcessStartInfo(target.Trim()) { UseShellExecute = true };
        }

        internal static ProcessStartInfo CreateUrlStartInfo(string url) {
            url = url.Trim();
            if (!Regex.IsMatch(url, @"^https?://", RegexOptions.IgnoreCase))
                url = "http://" + url;
            return CreateShellStartInfo(url);
        }

        /// <summary>
        /// Opens <paramref name="target"/> (URL, file path or any URI scheme) with its shell-associated handler, unchanged.
        /// </summary>
        /// <remarks>
        /// The target is started through the shell, which .NET 8 and later no longer do by default.
        /// Logs an error instead of throwing when <paramref name="target"/> is empty or no handler can open it.
        /// </remarks>
        public static void OpenWithShell(string target, string logErrMsg = null) {
            if (string.IsNullOrWhiteSpace(target)) {
                logger.Error(string.Format("{0}. Nothing to open.", logErrMsg ?? "Error opening target"));
                return;
            }

            StartShell(CreateShellStartInfo(target), logErrMsg);
        }

        private static void StartShell(ProcessStartInfo startInfo, string logErrMsg) {
            logger.Debug("Opening {0}", startInfo.FileName);
            try {
                Process.Start(startInfo);
            }
            catch (Win32Exception ex) {
                logger.Error(string.Format("{0}. {1}",
                                           logErrMsg ?? string.Format("Error opening \"{0}\"", startInfo.FileName),
                                           ex.Message));
            }
        }

        /// <summary>
        /// Opens <paramref name="url"/> in the default browser, prefixing <c>http://</c> when no scheme is given.
        /// </summary>
        /// <remarks>
        /// Logs an error instead of opening when <paramref name="url"/> is empty, no internet connection is detected
        /// or no handler can open it. Use <see cref="OpenWithShell"/> for local paths and other URI schemes.
        /// </remarks>
        public static void OpenUrl(string url, string logErrMsg = null) {
            if (string.IsNullOrWhiteSpace(url)) {
                logger.Error(string.Format("{0}. No url given.", logErrMsg ?? "Error opening url"));
                return;
            }

            if (InternetCheck()) {
                StartShell(CreateUrlStartInfo(url), logErrMsg);
            }
            else {
                if (logErrMsg is null)
                    logErrMsg = string.Format("Error opening url \"{0}\"", url);

                logger.Error(string.Format("{0}. No internet connection detected.", logErrMsg));
            }
        }

        public static bool VerifyUrl(string url) {
            if (!InternetCheck())
                return true;

            try {
                using (var response = GetHttpResponse(url)) {
                    return true;
                }
            }
            catch (Exception ex) {
                logger.Debug(ex);
                return false;
            }
        }

        public static void OpenInExplorer(string resourcePath) {
            Process.Start("explorer.exe", resourcePath);
        }

        // public static void AddShortcut(string shortCutName,
        //                                string appName,
        //                                string pathToExe,
        //                                string args,
        //                                string workingDir,
        //                                string iconPath,
        //                                string description,
        //                                bool allUsers = false) {
        //     string commonStartMenuPath = Environment.GetFolderPath(
        //         allUsers ? Environment.SpecialFolder.CommonStartMenu : Environment.SpecialFolder.StartMenu
        //         );
        //     string appStartMenuPath = Path.Combine(commonStartMenuPath, "Programs", appName);

        //     EnsurePath(appStartMenuPath);

        //     string shortcutLocation = Path.Combine(appStartMenuPath, shortCutName + ".lnk");
        //     WshShell shell = new WshShell();
        //     IWshShortcut shortcut = (IWshShortcut)shell.CreateShortcut(shortcutLocation);

        //     shortcut.Description = "Test App Description";
        //     //shortcut.IconLocation = @"C:\Program Files (x86)\TestApp\TestApp.ico"; //uncomment to set the icon of the shortcut
        //     shortcut.TargetPath = pathToExe;
        //     shortcut.Arguments = args;
        //     shortcut.Description = description;
        //     shortcut.IconLocation = iconPath;
        //     shortcut.WorkingDirectory = workingDir;
        //     shortcut.Save();
        // }

        public static string NewShortUUID() {
            return Convert.ToBase64String(Guid.NewGuid().ToByteArray());
        }

        // https://en.wikipedia.org/wiki/ISO_8601
        // https://stackoverflow.com/a/27321188/2350244
        public static string GetISOTimeStamp(DateTime dtimeValue) => dtimeValue.ToString("yyyy-MM-ddTHH:mm:ssK");

        public static string GetISOTimeStampNow() => GetISOTimeStamp(DateTime.Now.ToUniversalTime());

        public static string GetISOTimeStampLocalNow() => GetISOTimeStamp(DateTime.Now);

        public static Encoding GetUTF8NoBOMEncoding() {
            // https://coderwall.com/p/o59zug/encoding-multiply-files-to-utf8-without-bom-with-c
            return new System.Text.UTF8Encoding(false);
        }

        public static int FindBytes(byte[] src, byte[] find) {
            int index = -1;
            int matchIndex = 0;
            // handle the complete source array
            for (int i = 0; i < src.Length; i++) {
                if (src[i] == find[matchIndex]) {
                    if (matchIndex == (find.Length - 1)) {
                        index = i - matchIndex;
                        break;
                    }
                    matchIndex++;
                }
                else if (src[i] == find[0]) {
                    matchIndex = 1;
                }
                else {
                    matchIndex = 0;
                }

            }
            return index;
        }

        public static byte[] ReplaceBytes(byte[] src, byte[] search, byte[] repl) {
            byte[] dst = null;
            int index = FindBytes(src, search);
            if (index >= 0) {
                dst = new byte[src.Length - search.Length + repl.Length];
                // before found array
                Buffer.BlockCopy(src, 0, dst, 0, index);
                // repl copy
                Buffer.BlockCopy(repl, 0, dst, index, repl.Length);
                // rest of src array
                Buffer.BlockCopy(
                    src,
                    index + search.Length,
                    dst,
                    index + repl.Length,
                    src.Length - (index + search.Length));
                return dst;
            }
            return src;
        }

        // https://stackoverflow.com/a/49922533/2350244
        public static string GenerateRandomName(int len = 16) {
            Random r = new Random();
            string[] consonants = { "b", "c", "d", "f", "g", "h", "j", "k", "l", "m", "l", "n", "p", "q", "r", "s", "sh", "zh", "t", "v", "w", "x" };
            string[] vowels = { "a", "e", "i", "o", "u", "ae", "y" };
            string Name = "";
            Name += consonants[r.Next(consonants.Length)].ToUpperInvariant();
            Name += vowels[r.Next(vowels.Length)];
            int b = 2; //b tells how many times a new letter has been added. It's 2 right now because the first two letters are already in the name.
            while (b < len) {
                Name += consonants[r.Next(consonants.Length)];
                b++;
                Name += vowels[r.Next(vowels.Length)];
                b++;
            }
            return Name;
        }

        public static string GetProcessFileName() => Process.GetCurrentProcess().MainModule.FileName;
        public static string GetProcessPath() => Path.GetDirectoryName(GetProcessFileName());
        public static string GetAssemblyPath<T>() => Path.GetDirectoryName(typeof(T).Assembly.Location);
    }
}

