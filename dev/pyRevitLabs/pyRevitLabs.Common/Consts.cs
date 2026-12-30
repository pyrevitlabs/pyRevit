using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace pyRevitLabs.Common {
    public class PyRevitLabsConsts {
        /// <summary>
        /// Replaces the pyRevit appdata folder. Without <see cref="PyRevitProgramDataPathOverrideEnvVar"/> it also
        /// moves the programdata folder to its <see cref="ProgramDataOverrideSubfolder"/>, so the real all-users
        /// config is neither read nor used to seed the user config.
        /// </summary>
        public const string PyRevitPathOverrideEnvVar = "PYREVIT_PATH_OVERRIDE";

        /// <summary>Replaces the pyRevit programdata folder that holds the all-users config.</summary>
        public const string PyRevitProgramDataPathOverrideEnvVar = "PYREVIT_PROGRAMDATA_PATH_OVERRIDE";

        /// <summary>
        /// Folder under <see cref="PyRevitPathOverrideEnvVar"/> that stands in for the programdata folder when only
        /// the appdata folder is overridden.
        /// </summary>
        public const string ProgramDataOverrideSubfolder = "ProgramData";
        public const string PyRevitAgentDirOverrideEnvVar = "PYREVIT_AGENT_DIR";
        public const string PyRevitRoutesDirOverrideEnvVar = "PYREVIT_ROUTES_DIR";
        public const string PyRevitIgnoreLocalConfigEnvVar = "PYREVIT_IGNORE_LOCAL_CONFIG";
        // product
        public const string ProductName = "pyRevit";

        // urls
        public const string RootDomain = @"pyrevitlabs.io";
        public const string RouterUrl = @"." + RootDomain;

        public const string WikiUrl = DocsUrl;
        public const string BlogsUrl = "https://" + RootDomain + "/posts/";
        public const string DocsUrl = "https://docs" + RouterUrl + "/";
        public const string YoutubeUrl = "https://www.youtube.com/pyrevit";
        public const string SupportUrl = "https://opencollective.com/pyrevitlabs";

        public const string SourceRepoUrl = "https://github.com/pyrevitlabs/pyRevit";
        public const string IssuesUrl = SourceRepoUrl + "/issues";
        public const string ReleasesUrl = SourceRepoUrl + "/releases";

        public const string LicenseUrl = SourceRepoUrl + "/blob/master/LICENSE.txt";
        public const string CreditsUrl = DocsUrl + "CREDITS/";

        // repo
        public const string DefaultGitDirName = ".git";
        public const string DefaultRemoteName = "origin";
        public const string OriginalRepoDefaultBranch = "master";

        public const string TargetBranch = OriginalRepoDefaultBranch;
        //public const string TargetBranch = @"develop/newexec";

        public static readonly string[] SupportedCiBinBranches = { "develop", "master" };

        /// <summary>Branch used only for downloading pyrevit-hosts.json (develop has latest host data).</summary>
        public const string HostsFileBranch = "develop";

        // consts for the official pyRevit repo
        public const string OriginalRepoName = ProductName;
        public static string OriginalRepoId = string.Format(@"pyrevitlabs/{0}", ProductName);
        public static string OriginalRepoBasePath = string.Format(@"https://github.com/{0}", OriginalRepoId);
        public static string OriginalRepoGitPath = OriginalRepoBasePath + DefaultGitDirName;

        // consts for recording pyrevit.exe config in the pyRevit configuration file
        public const string AppdataDirName = ProductName;
        public const string AppdataCacheDirName = "Cache";
        public const string AppdataLogsDirName = "Logs";

        // install scope marker (all-users installer creates this under %ProgramData%\pyRevit\)
        public const string InstallAllUsersMarkerFileName = "install_all_users";
        public const string DefaultConfigsFileName = "pyRevit_config.ini";

        // pyRevit %appdata% path
        // @reviewed
        public static string PyRevitPath {
            get {
                string pathOverride = Environment.GetEnvironmentVariable(PyRevitPathOverrideEnvVar);
                if (!string.IsNullOrWhiteSpace(pathOverride))
                    return pathOverride;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppdataDirName);
            }
        }

        /// <summary>
        /// Folder holding agent instance records, run records and captures. Follows the pyRevit
        /// appdata path unless <see cref="PyRevitAgentDirOverrideEnvVar"/> pins it, which lets a
        /// session with its own appdata path keep registering where clients look for sessions.
        /// </summary>
        public static string AgentPath {
            get {
                string pathOverride = Environment.GetEnvironmentVariable(PyRevitAgentDirOverrideEnvVar);
                if (!string.IsNullOrWhiteSpace(pathOverride))
                    return pathOverride;
                return Path.Combine(PyRevitPath, "agent");
            }
        }

        /// <summary>
        /// Folder under which Routes servers register, one subfolder per Revit year. Follows the pyRevit
        /// appdata path unless <see cref="PyRevitRoutesDirOverrideEnvVar"/> pins it, which lets a
        /// session with its own appdata path see the ports other sessions took.
        /// </summary>
        public static string RoutesRegistryPath {
            get {
                string pathOverride = Environment.GetEnvironmentVariable(PyRevitRoutesDirOverrideEnvVar);
                if (!string.IsNullOrWhiteSpace(pathOverride))
                    return pathOverride;
                return PyRevitPath;
            }
        }

        /// <summary>
        /// Folder holding the all-users config and the all-users install marker.
        /// </summary>
        /// <remarks>
        /// Invariant: with <see cref="PyRevitPathOverrideEnvVar"/> set and <see cref="PyRevitProgramDataPathOverrideEnvVar"/>
        /// unset, this never resolves to the real <c>%ProgramData%\pyRevit</c>, so an appdata override alone is
        /// hermetic. A caller that must keep the real folder, such as an isolated launch, sets the programdata
        /// override explicitly.
        /// </remarks>
        // @reviewed
        public static string PyRevitProgramDataPath {
            get {
                string pathOverride = Environment.GetEnvironmentVariable(PyRevitProgramDataPathOverrideEnvVar);
                if (!string.IsNullOrWhiteSpace(pathOverride))
                    return pathOverride;
                string appdataOverride = Environment.GetEnvironmentVariable(PyRevitPathOverrideEnvVar);
                if (!string.IsNullOrWhiteSpace(appdataOverride))
                    return Path.Combine(appdataOverride, ProgramDataOverrideSubfolder);
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), AppdataDirName);
            }
        }

        // pyrevit general cache folder 
        public static string CacheDirectory => Path.Combine(PyRevitPath, AppdataCacheDirName);

        // pyrevit logs folder 
        public static string LogsDirectory => Path.Combine(PyRevitPath, AppdataLogsDirName);

    }
}
