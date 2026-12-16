using System;
using System.IO;
using System.Text;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    /// <summary>
    /// Writes a run file so that readers see all of it or none of it.
    /// </summary>
    /// <remarks>
    /// Invariant: after <see cref="WriteAllText"/> returns, the file holds all of the text; after
    /// it throws, no file exists at the path and no temporary file is left. <c>get_run</c> pages
    /// any <c>result.json</c> it finds, so a file cut short by a failed write would pass for a result.
    /// </remarks>
    internal static class AgentAtomicFile {
        internal const string TempSuffix = ".tmp";

        /// <summary>
        /// Writes <paramref name="text"/> to a temporary file beside <paramref name="path"/> and
        /// renames it into place.
        /// </summary>
        /// <exception cref="IOException">The write or the rename failed.</exception>
        /// <exception cref="UnauthorizedAccessException">The folder can't be written.</exception>
        public static void WriteAllText(string path, string text, Encoding encoding) {
            Write(path, temp => File.WriteAllText(temp, text, encoding));
        }

        /// <summary>
        /// Runs <paramref name="writeTemp"/> on the temporary path, then renames the file into
        /// place; on any failure deletes the temporary file and rethrows.
        /// </summary>
        internal static void Write(string path, Action<string> writeTemp) {
            var temp = path + TempSuffix;
            try {
                writeTemp(temp);
                File.Move(temp, path);
            }
            catch {
                TryDelete(temp);
                throw;
            }
        }

        private static void TryDelete(string path) {
            try {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (IOException) {
            }
            catch (UnauthorizedAccessException) {
            }
        }
    }
}
