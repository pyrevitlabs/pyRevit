using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

using pyRevitLabs.Common;

using pyRevitLabs.Json.Linq;
using pyRevitLabs.NLog;

namespace pyRevitLabs.PyRevit {
    public enum PyRevitExtensionTypes {
        Unknown,
        UIExtension,
        LibraryExtension,
    }

    public struct PyRevitExtensionMetaData {
        public string Name;
        public PyRevitExtensionTypes Type;
        public string Description;
        public string Author;
        public string AuthorProfile;
        public string Url;
        public string Website;
        public string ImageUrl;
        public List<PyRevitExtensionMetaData> Dependencies;

        public bool DefaultEnabled;
        public bool RocketModeCompatible;
    }

    public class PyRevitExtensionDefinition {
        private dynamic _jsonObj;

        public PyRevitExtensionDefinition(JObject jsonObj) {
            _jsonObj = jsonObj;
            if (_jsonObj is null)
                throw new PyRevitException("jsonObj can not be null.");
        }

        public PyRevitExtensionDefinition(string extDefJsonFile) {
            _jsonObj = JObject.Parse(File.ReadAllText(extDefJsonFile));
            if (_jsonObj is null)
                throw new PyRevitException("jsonObj can not be null.");
        }

        public override string ToString() {
            return string.Format("Name: \"{0}\" | Type: \"{1}\" | Repo: \"{2}\"", Name, Type, Url);
        }

        public bool BuiltIn { get { return ParseJsonBool(_jsonObj.builtin, false); } }

        public bool DefaultEnabled { get { return ParseJsonBool(_jsonObj.default_enabled, true); } }

        public bool RocketModeCompatible { get { return ParseJsonBool(_jsonObj.rocket_mode_compatible, false); } }

        private static bool ParseJsonBool(dynamic value, bool defaultValue) {
            if (value == null)
                return defaultValue;
            try {
                return Convert.ToString(value).Equals("true", StringComparison.OrdinalIgnoreCase);
            }
            catch {
                return defaultValue;
            }
        }

        public string Name { get { return _jsonObj.name; } }

        public PyRevitExtensionTypes Type {
            get {
                switch ("." + _jsonObj.type) {
                    case PyRevitConsts.ExtensionUIPostfix: return PyRevitExtensionTypes.UIExtension;
                    case PyRevitConsts.ExtensionLibraryPostfix: return PyRevitExtensionTypes.LibraryExtension;
                    default: return PyRevitExtensionTypes.Unknown;
                }
            }
        }

        public string Description { get { return _jsonObj.description; } }

        public string Author { get { return _jsonObj.author; } }

        public string AuthorProfile { get { return _jsonObj.author_url; } }

        public string Url { get { return _jsonObj.url; } }

        public string Website { get { return _jsonObj.website; } }

        public string ImageUrl { get { return _jsonObj.image; } }

        public dynamic Templates { get { return _jsonObj.templates; } }

        public dynamic Dependencies { get { return _jsonObj.dependencies; } }
    }

    public class PyRevitExtension {
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();

        public PyRevitExtension(string extensionPath) {
            InstallPath = extensionPath;
            var extDefFile = GetExtensionDefFilePath(InstallPath);
            if (CommonUtils.VerifyFile(extDefFile))
                Definition = new PyRevitExtensionDefinition(extDefFile);
            // Without extension.json, leave Definition null; Name/Type/Url use path + git origin.
            // Avoid FindRegisteredExtension(Name) here — it downloads the global extensions.json
            // and made CLI commands like `env` stall on network I/O.
        }

        public string InstallPath { get; private set; }

        public PyRevitExtensionDefinition Definition { get; private set; } = null;

        public override string ToString() {
            return string.Format("{0} | Type: {1} | Repo: \"{2}\" | Installed: \"{3}\"",
                                 Name, Type, Url, InstallPath);
        }

        // grab parameters from definition or set to default
        public bool BuiltIn => Definition != null ? Definition.BuiltIn : false;
        public bool RocketModeCompatible => Definition != null ? Definition.RocketModeCompatible : false;
        // grab name from path if def does not exist
        public string Name => Definition != null ? Definition.Name : GetExtensionNameFromInstall(InstallPath);
        /// <summary>
        /// The type <c>extension.json</c> names, else the one the folder postfix of <see cref="InstallPath"/>
        /// stands for.
        /// </summary>
        public PyRevitExtensionTypes Type {
            get {
                var declared = Definition?.Type ?? PyRevitExtensionTypes.Unknown;
                return declared != PyRevitExtensionTypes.Unknown ? declared : GetExtensionTypeFromDirExt(InstallPath);
            }
        }
        public string Description => Definition != null ? Definition.Description : "";
        public string Author => Definition != null ? Definition.Author : "";
        public string AuthorProfile => Definition != null ? Definition.AuthorProfile : "";
        public string Url {
            get {
                // try to get origin url from repo
                string originUrl = "";
                try {
                    originUrl = Origin;
                }
                catch {
                    // if not found return url from definition
                    return Definition != null ? Definition.Url : "";
                }

                return originUrl ?? Definition?.Url ?? "";
            }
        }
        public string Website => Definition != null ? Definition.Website : "";
        public string ImageUrl => Definition != null ? Definition.ImageUrl : "";
        public dynamic Templates => Definition != null ? Definition.Templates : null;
        public dynamic Dependencies => Definition != null ? Definition.Dependencies : null;

        /// <summary>
        /// Section of this extension in the config: the name of its folder. The loader and the Extension Manager look
        /// for that one, and the metadata can be missing or have another name.
        /// </summary>
        public string ConfigName =>
            Path.GetFileName(InstallPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        // repo origin
        public string Origin => GetOrigin(InstallPath);

        /// <summary>
        /// Points the extension at another repository. A stored credential that has no host yet stays with the
        /// one it was used for until now, and is not sent to the new one.
        /// </summary>
        /// <exception cref="PyRevitException">
        /// The url could not be changed, or it was left as it is because the host of the credential could not be
        /// stored.
        /// </exception>
        public void SetOrigin(string originUrl) {
            if (originUrl != null)
                PyRevitExtensions.TieCredentialToCurrentHost(this);
            SetOrigin(InstallPath, originUrl);
        }

        // find a run command
        public List<PyRevitRunnerCommand> GetCommands() => GetCommands(InstallPath);
        public PyRevitRunnerCommand GetCommand(string commandName) => GetCommand(InstallPath, commandName);

        // static methods ============================================================================================
        private static string GetExtensionNameFromInstall(string extPath) {
            string extName = Path.GetFileName(extPath);
            foreach (string extPostFix in GetAllExtentionDirExts())
                if (extPostFix != null && extName.EndsWith(extPostFix, StringComparison.Ordinal))
                    return extName.Substring(0, extName.Length - extPostFix.Length);
            return extName;
        }

        public static string GetExtensionDefFilePath(string extPath) =>
            Path.Combine(extPath, PyRevitConsts.ExtensionDefFileName);

        public static List<PyRevitRunnerCommand> GetCommands(string extPath) {
            var commands = new List<PyRevitRunnerCommand>();
            string commandsDir = Path.Combine(extPath, PyRevitConsts.ExtensionUICommandsDirName);
            if (CommonUtils.VerifyPath(commandsDir)) {
                foreach (var cmdPath in Directory.GetFiles(commandsDir)) {
                    if (CommonUtils.VerifyPythonScript(cmdPath)
                            && cmdPath.ToLower().EndsWith(PyRevitConsts.ExtensionUICommandPostfix))
                        commands.Add(new PyRevitRunnerCommand(cmdPath));
                }
            }
            return commands;
        }

        public static PyRevitRunnerCommand GetCommand(string extPath, string commandName) {
            foreach (var command in GetCommands(extPath)) {
                if (command.Name.ToLower() == commandName.ToLower())
                    return command;
            }
            throw new PyRevitException(string.Format("Run command \"{0}\" does not exist.", commandName));
        }

        // get origin remote url
        // @handled @logs
        public static string GetOrigin(string installPath) {
            return GitInstaller.GetRemoteUrl(installPath, PyRevitConsts.DefaultExtensionRemoteName);
        }

        // set origin url to new url
        // @handled @logs
        public static void SetOrigin(string installPath, string originUrl) {
            if (originUrl != null)
                GitInstaller.SetRemoteUrl(installPath, PyRevitConsts.DefaultExtensionRemoteName, originUrl);
        }

        public static string MakeConfigName(string extName, PyRevitExtensionTypes extType) {
            return extName + GetExtensionDirExt(extType);
        }

        public static bool IsExtensionDirectory(string path) {
            foreach (string extPostFix in GetAllExtentionDirExts())
                if (path.EndsWith(extPostFix))
                    return true;
            return false;
        }

        public static List<PyRevitExtensionTypes> GetAllExtensionTypes() {
            var allExtTypes = new List<PyRevitExtensionTypes>();
            foreach (PyRevitExtensionTypes extType in Enum.GetValues(typeof(PyRevitExtensionTypes)))
                if (extType != PyRevitExtensionTypes.Unknown)
                    allExtTypes.Add(extType);
            return allExtTypes;
        }

        public static string GetExtensionDirExt(PyRevitExtensionTypes extType) {
            switch (extType) {
                case PyRevitExtensionTypes.UIExtension: return PyRevitConsts.ExtensionUIPostfix;
                case PyRevitExtensionTypes.LibraryExtension: return PyRevitConsts.ExtensionLibraryPostfix;
                default: return null;
            }
        }

        public static List<string> GetAllExtentionDirExts() {
            var extPostfixes = new List<string>();
            foreach (var extType in GetAllExtensionTypes())
                extPostfixes.Add(GetExtensionDirExt(extType));
            return extPostfixes;
        }

        public static PyRevitExtensionTypes GetExtensionTypeFromDirExt(string dirExt) {
            foreach (var extType in GetAllExtensionTypes())
                if (dirExt.EndsWith(GetExtensionDirExt(extType)))
                    return extType;
            return PyRevitExtensionTypes.Unknown;
        }
    }
}
