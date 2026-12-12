using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

using pyRevitLabs.Common;
using pyRevitLabs.PyRevit;
using pyRevitLabs.Json.Linq;

namespace pyRevitCLI {
    /// <summary>
    /// A skill: task guidance for agents, stored as <c>&lt;name&gt;/SKILL.md</c> with
    /// <c>name</c> and <c>description</c> front matter (the Agent Skills layout).
    /// </summary>
    internal sealed class AgentSkill {
        public string Name { get; set; }
        public string Description { get; set; }
        public string Directory { get; set; }
        public string Source { get; set; }
        public string Hash { get; set; }
    }

    /// <summary>
    /// Loads the skills and the entry instructions the MCP server hands to agents. All LLM-facing
    /// guidance lives in markdown next to pyrevitlib, not in code.
    /// </summary>
    /// <remarks>
    /// Shipped skills live in <c>pyrevitlib/pyrevit/agent/skills</c> of the clone this CLI
    /// belongs to, or, for a standalone CLI install, of the first registered clone that has them. When enabled, skills in <c>%APPDATA%\pyRevit\agent\skills</c> are added so a firm
    /// can add its own standards without touching the clone; a user skill with the same name as a
    /// shipped skill is ignored, and an unreadable one is skipped. The entry text is <c>INSTRUCTIONS.md</c> with <c>{skills}</c> replaced by the
    /// generated skill list, so adding a skill folder needs no code change.
    /// Important: the search for the clone stops below the drive root. Any local user can create
    /// folders in <c>C:\</c>, so a skills folder there would hand them the agent's instructions.
    /// </remarks>
    internal static class PyRevitAgentSkills {
        private static readonly pyRevitLabs.NLog.Logger logger = pyRevitLabs.NLog.LogManager.GetCurrentClassLogger();

        public const string CoreSkill = "revit-scripting";
        public const string ShippedSource = "pyrevit";
        public const string UserSource = "user";
        private const string SkillFile = "SKILL.md";
        private const string InstructionsFile = "INSTRUCTIONS.md";
        private const int MaxParentLevels = 8;
        private const int MaxSkillBytes = 128 * 1024;
        private const int MaxUserDescriptionChars = 240;
        private static readonly Regex SkillName = new Regex("^[a-z0-9][a-z0-9-]{0,63}\\z", RegexOptions.Compiled);

        public static string UserSkillsDir => Path.Combine(PyRevitAgentClient.AgentDir, "skills");

        public static string ShippedSkillsDir {
            get {
                var directory = new DirectoryInfo(AppContext.BaseDirectory);
                for (var level = 0; directory?.Parent != null && level < MaxParentLevels; level++, directory = directory.Parent) {
                    var candidate = SkillsDirIn(directory.FullName);
                    if (System.IO.Directory.Exists(candidate))
                        return candidate;
                }

                try {
                    return PyRevitClones.GetRegisteredClones()
                        .Select(clone => SkillsDirIn(clone.ClonePath))
                        .FirstOrDefault(System.IO.Directory.Exists);
                }
                catch (Exception) {
                    return null;
                }
            }
        }

        internal static string SkillsDirIn(string root) {
            return Path.Combine(root, "pyrevitlib", "pyrevit", "agent", "skills");
        }

        public static List<AgentSkill> Load() {
            var skills = new Dictionary<string, AgentSkill>(StringComparer.OrdinalIgnoreCase);
            foreach (var (root, source) in SkillRoots()) {
                if (root == null || !System.IO.Directory.Exists(root))
                    continue;
                string[] skillDirs;
                try {
                    skillDirs = System.IO.Directory.GetDirectories(root);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
                    continue;
                }
                foreach (var skillDir in skillDirs.OrderBy(path => path, StringComparer.OrdinalIgnoreCase)) {
                    AgentSkill skill;
                    try {
                        skill = ReadSkill(skillDir, source);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
                        continue;
                    }
                    if (skill != null && !skills.ContainsKey(skill.Name))
                        skills[skill.Name] = skill;
                }
            }
            return skills.Values
                .OrderBy(skill => skill.Name == CoreSkill ? 0 : 1)
                .ThenBy(skill => skill.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// The skill's name, followed by its description when the skill is shipped with pyRevit.
        /// </summary>
        /// <remarks>
        /// Invariant: a user skill's description never reaches the server instructions or tool
        /// descriptions; agents read it through <c>list_skills</c>, which attributes it.
        /// </remarks>
        public static string Summary(AgentSkill skill) {
            return skill.Source == ShippedSource && !string.IsNullOrWhiteSpace(skill.Description)
                ? $"{skill.Name}: {skill.Description}"
                : skill.Name;
        }

        /// <summary>
        /// The server's instructions for the folder this process runs in: see
        /// <see cref="Instructions(List{AgentSkill}, bool)"/>, with the install hint shown when no
        /// installed copy is found. Never throws because of the hint.
        /// </summary>
        public static string Instructions(List<AgentSkill> skills) {
            return Instructions(skills, SuggestInstall());
        }

        private static bool SuggestInstall() {
            try {
                return !HasInstalledCopy(Environment.CurrentDirectory, PyRevitCLIAgentCmds.UserProfile(), ShippedSkillsDir);
            }
            catch (Exception ex) when (SkillFiles.IsRecoverable(ex)) {
                logger.Debug("Skipping the skills install hint: {0}", ex.Message);
                return false;
            }
        }

        /// <summary>
        /// The server's instructions: <c>INSTRUCTIONS.md</c> with <c>{skills}</c> replaced by the
        /// list of skills, and <c>{install_hint}</c> by a line pointing to <c>pyrevit agent skills install</c>
        /// when <paramref name="suggestInstall"/> is set, or by nothing.
        /// </summary>
        /// <remarks>
        /// Invariant: the template keeps <c>{skills}</c> last and everything before it within 4,096
        /// characters, because Claude Code keeps only that many characters of a server's
        /// instructions. A list cut short there loses nothing that <c>list_skills</c> can't return.
        /// The first 512 characters stay self-contained, because Codex keeps only those; the hint sits
        /// after them.
        /// </remarks>
        internal static string Instructions(List<AgentSkill> skills, bool suggestInstall) {
            var list = string.Join("\n", skills.Select(skill => $"- {Summary(skill)} ({skill.Source}, sha256:{skill.Hash})"));
            var shipped = ShippedSkillsDir;
            var template = shipped != null && File.Exists(Path.Combine(shipped, InstructionsFile))
                ? File.ReadAllText(Path.Combine(shipped, InstructionsFile))
                : "pyRevit MCP server for Revit. Call get_context, then get_skill(\"" + CoreSkill + "\"), then the skill for your task.\n\n{install_hint}Available skills:\n{skills}\n";
            var hint = suggestInstall ? "Skills are also available as files: run `pyrevit agent skills install`.\n\n" : string.Empty;
            return template.Replace("{install_hint}", hint).Replace("{skills}", list.Length > 0 ? list : "(no skills found)");
        }

        /// <summary>
        /// Whether pyRevit-owned copies of the shipped skills exist in the project folder or the user profile,
        /// stale or edited ones included. True when a scope cannot be read, so the hint is never shown on a guess.
        /// </summary>
        /// <remarks>Read-only: the server never writes outside <c>%APPDATA%\pyRevit</c>.</remarks>
        internal static bool HasInstalledCopy(string projectFolder, string home, string shippedDir) {
            return ScopeStatuses(projectFolder, home, shippedDir).Any(scope => scope.Report == null
                || scope.Report.Actions.Any(action => action.State == SkillState.Current
                    || action.State == SkillState.Stale
                    || action.State == SkillState.Edited
                    || action.State == SkillState.Failed));
        }

        /// <summary>
        /// The status of the shipped skills for the project scope and the user scope over every target.
        /// A scope that cannot be read has a null report, and does not stop the other scope.
        /// </summary>
        internal static List<(string Scope, SkillsReport Report)> ScopeStatuses(string projectFolder, string home, string shippedDir) {
            var statuses = new List<(string Scope, SkillsReport Report)>();
            foreach (var scope in new[] { "project", "user" }) {
                try {
                    var context = SkillContext.Create(string.Join(",", SkillTargets.TargetNames), scope, null, projectFolder, home, shippedDir);
                    statuses.Add((scope, PyRevitAgentSkillInstaller.Status(context)));
                }
                catch (Exception ex) when (SkillFiles.IsRecoverable(ex)) {
                    logger.Debug("Could not read the {0} skills status: {1}", scope, ex.Message);
                    statuses.Add((scope, null));
                }
            }
            return statuses;
        }

        /// <summary>
        /// Returns bounded, attributable metadata for the skills available to this MCP server.
        /// </summary>
        public static JArray List() {
            return new JArray(Load().Select(skill => new JObject {
                ["name"] = skill.Name,
                ["description"] = skill.Description,
                ["source"] = skill.Source,
                ["sha256"] = skill.Hash,
            }));
        }

        /// <summary>
        /// Returns a skill's SKILL.md, or another markdown file inside the same skill folder.
        /// </summary>
        /// <exception cref="AgentClientException">
        /// <c>skill_not_found</c> for an unknown skill, <c>invalid_params</c> for a file outside
        /// the skill folder or not markdown.
        /// </exception>
        public static string Read(string name, string file) {
            var skill = Load().FirstOrDefault(candidate => string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? throw new AgentClientException(
                    "skill_not_found",
                    $"No skill named '{name}'. Available: {string.Join(", ", Load().Select(candidate => candidate.Name))}.");

            var root = Path.GetFullPath(skill.Directory) + Path.DirectorySeparatorChar;
            var path = Path.GetFullPath(Path.Combine(skill.Directory, string.IsNullOrWhiteSpace(file) ? SkillFile : file));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || HasReparsePoint(skill.Directory, path))
                throw new AgentClientException("invalid_params", "'file' must be a markdown file inside the skill folder.");
            if (!File.Exists(path))
                throw new AgentClientException("skill_not_found", $"Skill '{skill.Name}' has no file '{file}'.");
            if (new FileInfo(path).Length > MaxSkillBytes)
                throw new AgentClientException("invalid_params", $"Skill file '{file}' exceeds the {MaxSkillBytes / 1024} KiB limit.");

            var text = File.ReadAllText(path);
            var others = MarkdownFiles(skill.Directory)
                .Select(other => Path.GetRelativePath(skill.Directory, other).Replace('\\', '/'))
                .Where(other => !string.Equals(Path.GetFullPath(Path.Combine(skill.Directory, other)), path, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (others.Count > 0)
                text += "\n\n---\nMore files in this skill (get_skill with file=...): " + string.Join(", ", others);
            return text;
        }

        internal static AgentSkill ReadSkill(string skillDir, string source) {
            var path = Path.Combine(skillDir, SkillFile);
            if (IsReparsePoint(skillDir) || !File.Exists(path) || new FileInfo(path).Length > MaxSkillBytes)
                return null;

            var frontMatter = ParseFrontMatter(File.ReadAllLines(path));

            var name = frontMatter.TryGetValue("name", out var declaredName) && declaredName.Length > 0 ? declaredName : Path.GetFileName(skillDir);
            if (!SkillName.IsMatch(name))
                return null;
            var description = frontMatter.TryGetValue("description", out var declaredDescription) ? declaredDescription : string.Empty;
            if (source == UserSource && description.Length > MaxUserDescriptionChars)
                description = description.Substring(0, MaxUserDescriptionChars - 3) + "...";
            return new AgentSkill {
                Name = name,
                Description = description,
                Directory = skillDir,
                Source = source,
                Hash = Hash(path),
            };
        }

        /// <summary>
        /// Reads the <c>key: value</c> lines between a leading <c>---</c> and the next <c>---</c>.
        /// </summary>
        /// <remarks>
        /// Only the flat one-line scalars skills use are understood. A value in single or double
        /// quotes loses its quotes, with <c>''</c> (single quotes) and the escapes <c>\\</c>, <c>\"</c>, <c>\/</c>, <c>\n</c>,
        /// <c>\t</c> and <c>\r</c> (double quotes) unescaped; other escapes are kept as written. A file whose front
        /// matter is never closed has none, so its body is never read as metadata.
        /// </remarks>
        internal static Dictionary<string, string> ParseFrontMatter(IReadOnlyList<string> lines) {
            var frontMatter = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (lines.Count == 0 || lines[0].Trim() != "---")
                return frontMatter;
            for (var index = 1; index < lines.Count; index++) {
                if (lines[index].Trim() == "---")
                    return frontMatter;
                var separator = lines[index].IndexOf(':');
                if (separator > 0)
                    frontMatter[lines[index].Substring(0, separator).Trim()] = Unquote(lines[index].Substring(separator + 1).Trim());
            }
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        private static string Unquote(string value) {
            if (value.Length >= 2 && value[0] == '\'' && value[value.Length - 1] == '\'')
                return value.Substring(1, value.Length - 2).Replace("''", "'");
            if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"')
                return UnescapeDoubleQuoted(value.Substring(1, value.Length - 2));
            return value;
        }

        private static string UnescapeDoubleQuoted(string text) {
            var result = new StringBuilder(text.Length);
            for (var index = 0; index < text.Length; index++) {
                if (text[index] != '\\' || index == text.Length - 1) {
                    result.Append(text[index]);
                    continue;
                }
                var escaped = text[++index];
                switch (escaped) {
                    case 'n': result.Append('\n'); break;
                    case 't': result.Append('\t'); break;
                    case 'r': result.Append('\r'); break;
                    case '\\':
                    case '"':
                    case '/': result.Append(escaped); break;
                    default: result.Append('\\').Append(escaped); break;
                }
            }
            return result.ToString();
        }

        private static IEnumerable<(string Root, string Source)> SkillRoots() {
            yield return (ShippedSkillsDir, ShippedSource);
            if (PyRevitConfigs.GetAgentUserSkillsEnabled())
                yield return (UserSkillsDir, UserSource);
        }

        private static IEnumerable<string> MarkdownFiles(string root) {
            foreach (var file in System.IO.Directory.GetFiles(root, "*.md"))
                if (!IsReparsePoint(file))
                    yield return file;
            foreach (var directory in System.IO.Directory.GetDirectories(root)) {
                if (IsReparsePoint(directory))
                    continue;
                foreach (var file in MarkdownFiles(directory))
                    yield return file;
            }
        }

        private static bool IsReparsePoint(string path) {
            return ReparsePoints.IsLink(path);
        }

        private static bool HasReparsePoint(string root, string path) {
            return ReparsePoints.FindLink(path, root) != null;
        }

        private static string Hash(string path) {
            using (var sha256 = SHA256.Create())
            using (var stream = File.OpenRead(path))
                return BitConverter.ToString(sha256.ComputeHash(stream)).Replace("-", string.Empty).ToLowerInvariant();
        }
    }
}
