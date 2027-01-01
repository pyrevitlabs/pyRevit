using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace pyRevitLabs.Common {
    // ERROR CODES ===================================================================================================
    // error codes are to be used for non-critical, non-breaking errors

    // available error codes
    public enum ErrorCodes {
        NoErrors,
        DefaultedToAllUsersConfigFile,
        MoreThanOneItemMatched,
    }

    // error handling singleton
    // >>> Errors.LatestError = ErrorCodes.OccuredErrorCode;
    public sealed class Errors {
        private static Errors instance = null;
        private static readonly object padlock = new object();

        Errors() {
        }

        public static Errors Instance {
            get {
                lock (padlock) {
                    if (instance is null) {
                        instance = new Errors();
                    }
                    return instance;
                }
            }
        }

        public static ErrorCodes LatestError { get; set; } = ErrorCodes.NoErrors;
    }

    // EXCEPTIONS ====================================================================================================
    // exceptions to be used for all breaking, critical errors

    // base exception
    public class PyRevitException : Exception {
        public PyRevitException() { }

        public PyRevitException(string message) : base(message) { }

        public PyRevitException(string message, Exception innerException) : base(message, innerException) { }
    }

    /// <summary>
    /// A clone was not moved to its rewritten remote branch, because that would overwrite a file the user edited or
    /// added. Its branch still has the old commit.
    /// </summary>
    public class PyRevitFilesInTheWayException : PyRevitException {
        /// <summary>Creates the exception for the clone in <paramref name="repoPath"/>.</summary>
        public PyRevitFilesInTheWayException(string repoPath, Exception innerException)
            : base(string.Format(
                "\"{0}\" was not updated: its remote branch was rewritten, and a file you edited or added is in the way. "
                + "Save a copy of your files, then install it again.",
                repoPath), innerException) {
        }
    }

    /// <summary>Raised when a setting an administrator pinned is changed to a value the pin forbids.</summary>
    public class PyRevitSettingManagedException : PyRevitException {
        /// <summary>Creates the exception for <paramref name="settingName"/>.</summary>
        public PyRevitSettingManagedException(string settingName)
            : base($"\"{settingName}\" is managed by your administrator and cannot be changed.") {
            SettingName = settingName;
        }

        /// <summary>The setting that is pinned.</summary>
        public string SettingName { get; private set; }
    }

    // resource exceptions
    public class pyRevitResourceMissingException : PyRevitException {
        public pyRevitResourceMissingException() { }

        public pyRevitResourceMissingException(string resoucePath) { Path = resoucePath; }

        public string Path { get; private set; }

        public override string Message {
            get {
                return String.Format("\"{0}\" does not exist.", Path);
            }
        }
    }

    public class pyRevitNoInternetConnectionException : PyRevitException {
        public pyRevitNoInternetConnectionException() { }

        public override string Message {
            get {
                return "No internet connection detected.";
            }
        }

    }

    public class pyRevitInvalidURLException : PyRevitException {
        public pyRevitInvalidURLException(string url) { URL = url; }

        public string URL { get; private set; }

        public override string Message {
            get {
                return string.Format("Invalid URL {0}", URL);
            }
        }

    }

}
