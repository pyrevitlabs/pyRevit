using System.Security.Principal;
using System.Text.RegularExpressions;
using IniParser.Model;
using IniParser.Parser;
using pyRevitLabs.Common;
using pyRevitLabs.Configurations.Abstractions;

namespace pyRevitLabs.Configurations.Ini;

/// <summary>
/// Agent-host settings an administrator pinned in the machine-wide config.
/// A null member means the key is not pinned.
/// </summary>
/// <remarks>
/// <see cref="Load"/> keeps the strings found in one file. <see cref="Current"/> combines every
/// config file in the machine config folder into the strictest value per key, so which file
/// pyRevit happens to treat as "the" machine config does not matter.
/// </remarks>
public sealed class AgentAdminPolicy {
    /// <summary>INI section holding the pinned keys. Written only by the admin lock command.</summary>
    public const string SectionName = PyRevitInstallScope.AgentAdminSectionName;

    /// <summary>Key pinning whether the agent host runs.</summary>
    public const string EnabledKey = "enabled";

    /// <summary>Key capping what agent runs may do.</summary>
    public const string PolicyKey = "policy";

    /// <summary>Key pinning the default script engine.</summary>
    public const string EngineKey = "engine";

    /// <summary>Key pinning whether user-authored skills load.</summary>
    public const string UserSkillsKey = "user_skills";

    /// <summary>Key pinning whether agent runs skip the runner's in-script checks.</summary>
    public const string RecklessKey = "reckless";

    /// <summary>Key pinning how agent sessions start: <c>user</c> or <c>auto</c>.</summary>
    public const string SessionStartKey = "session_start";

    /// <summary>Key pinning how recordings start: <c>user</c> or <c>auto</c>.</summary>
    public const string RecordingStartKey = "recording_start";

    /// <summary>Key pinning whether the agent panel offers a terminal.</summary>
    public const string TerminalKey = "terminal";

    private static readonly object CacheLock = new();
    private static AgentAdminPolicy? cached;
    private static string? cachedKey;
    private static string? pathOverride;
    private static string? directoryOverride;
    private static Func<string, bool>? trustOverride;

    private AgentAdminPolicy() { }

    /// <summary>The <c>enabled</c> pin, or null when not pinned. Empty when the key is present but blank.</summary>
    public string? Enabled { get; private set; }

    /// <summary>The <c>policy</c> ceiling, or null when not pinned. Empty when the key is present but blank.</summary>
    public string? Policy { get; private set; }

    /// <summary>The <c>engine</c> pin, or null when not pinned. Empty when the key is present but blank.</summary>
    public string? Engine { get; private set; }

    /// <summary>The <c>user_skills</c> pin, or null when not pinned. Empty when the key is present but blank.</summary>
    public string? UserSkills { get; private set; }

    /// <summary>The <c>reckless</c> pin, or null when not pinned. Empty when the key is present but blank.</summary>
    public string? Reckless { get; private set; }

    /// <summary>The <c>session_start</c> pin, or null when not pinned. Empty when the key is present but blank.</summary>
    public string? SessionStart { get; private set; }

    /// <summary>The <c>recording_start</c> pin, or null when not pinned. Empty when the key is present but blank.</summary>
    public string? RecordingStart { get; private set; }

    /// <summary>The <c>terminal</c> pin, or null when not pinned. Empty when the key is present but blank.</summary>
    public string? Terminal { get; private set; }

    /// <summary>True when no key is pinned.</summary>
    public bool IsEmpty =>
        Enabled == null && Policy == null && Engine == null && UserSkills == null && Reckless == null
        && SessionStart == null && RecordingStart == null && Terminal == null;

    /// <summary>
    /// True when a machine config file could not be read, so the pins are the strictest
    /// ones rather than what the files say.
    /// </summary>
    public bool ReadFailed { get; private set; }

    /// <summary>
    /// The pins currently in force, combined from every config file in the machine config folder
    /// and cached by their modification times, so a lock applied while Revit runs is seen on the
    /// next read.
    /// </summary>
    /// <remarks>
    /// Important: the folder is the OS common-application-data one, never
    /// <c>PYREVIT_PROGRAMDATA_PATH_OVERRIDE</c>. Honoring that variable would let any user point the
    /// lock at an empty folder.
    /// Invariant: every config-named ini in the folder counts, not only the one pyRevit's lookup
    /// prefers. Otherwise a user who can create files there could add a file the lookup prefers and
    /// hide the real one. Per key the strictest value wins.
    /// Invariant: only a file owned by Administrators, SYSTEM or a service can loosen a setting
    /// (<see cref="IsTrustedOwner"/>). Any other file, which a standard user may have created, keeps
    /// only its tightening pins, so it can't force the host on or turn reckless runs on.
    /// A missing folder or file pins nothing, and a file without pins is never judged by its owner,
    /// since there is nothing to loosen. A file that cannot be read or parsed, or a folder that
    /// cannot be listed, fails closed (see <see cref="Load"/>) and is not cached, so the next read
    /// tries again.
    /// </remarks>
    public static AgentAdminPolicy Current {
        get {
            List<string> paths;
            try {
                paths = CandidatePaths();
            }
            catch (Exception ex) {
                ConfigurationDiagnostics.ReportWarning(
                    "Could not list the machine config folder for agent admin settings: " + ex.Message);
                return FailedRead();
            }

            string key = string.Join("|", paths.Select(path => path + "@" + SafeStamp(path)));
            lock (CacheLock) {
                if (cached != null && cachedKey == key)
                    return cached;

                AgentAdminPolicy loaded = LoadAll(paths);
                if (loaded.ReadFailed) {
                    cached = null;
                    return loaded;
                }

                cached = loaded;
                cachedKey = key;
                return loaded;
            }
        }
    }

    /// <summary>
    /// Reads the pins from <paramref name="configPath"/>. Only the <c>[agent.admin]</c> section
    /// counts: a plain <c>[agent]</c> section in the machine config is a seeded copy of someone's
    /// settings, not a lock.
    /// </summary>
    /// <remarks>
    /// Important: a file that exists but cannot be read or parsed fails closed, as
    /// <c>enabled = false</c>, <c>policy = readonly</c>, <c>user_skills = false</c>,
    /// <c>reckless = false</c>, <c>session_start = user</c>, <c>recording_start = user</c> and
    /// <c>terminal = false</c>. Treating it as "nothing pinned" would let anyone who can read
    /// the file but not write it, which is every standard user, lift the lock by holding the
    /// file open while Revit starts.
    /// A key that is present but blank (<c>enabled =</c>, as an unset template variable leaves it)
    /// is a pin with an invalid value, not an absent pin, so it fails closed too: it is returned as
    /// an empty string and the consumer reads it as the strictest value.
    /// A value with an unmatched quote (<c>enabled = "true</c>) is returned with the quote, so it is
    /// invalid and fails closed the same way.
    /// </remarks>
    public static AgentAdminPolicy Load(string configPath) {
        var policy = new AgentAdminPolicy();
        if (string.IsNullOrEmpty(configPath) || !File.Exists(configPath))
            return policy;

        try {
            IniData data = ParseIni(ReadAllText(configPath));
            policy.Enabled = Read(data, EnabledKey);
            policy.Policy = Read(data, PolicyKey);
            policy.Engine = Read(data, EngineKey);
            policy.UserSkills = Read(data, UserSkillsKey);
            policy.Reckless = Read(data, RecklessKey);
            policy.SessionStart = Read(data, SessionStartKey);
            policy.RecordingStart = Read(data, RecordingStartKey);
            policy.Terminal = Read(data, TerminalKey);
        }
        catch (Exception ex) {
            ConfigurationDiagnostics.ReportWarning(
                "Could not read agent admin settings from " + configPath + ": " + ex.Message);
            return FailedRead();
        }
        return policy;
    }

    private static AgentAdminPolicy LoadAll(IReadOnlyList<string> paths) {
        var loaded = new List<AgentAdminPolicy>();
        foreach (string path in paths) {
            AgentAdminPolicy policy = Load(path);
            if (policy.ReadFailed)
                return policy;
            loaded.Add(policy.IsEmpty || IsTrustedFile(path) ? policy : policy.WithoutLoosening(path));
        }
        AgentAdminPolicy merged = Merge(loaded);
        WarnAboutConflictingEngines(paths, loaded, merged.Engine);
        return merged;
    }

    /// <summary>
    /// True when <paramref name="owner"/> is a principal a standard user can't act as: the
    /// Administrators group, SYSTEM, or a service SID (<c>S-1-5-80-…</c>, which covers
    /// TrustedInstaller). Files those principals own may loosen agent settings.
    /// </summary>
    public static bool IsTrustedOwner(SecurityIdentifier? owner) =>
        owner != null
        && (owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)
            || owner.IsWellKnown(WellKnownSidType.LocalSystemSid)
            || owner.Value.StartsWith("S-1-5-80-", StringComparison.Ordinal));

    /// <summary>
    /// Whether the pins in <paramref name="path"/> may loosen settings, judged by the file's owner.
    /// </summary>
    /// <remarks>
    /// While a test seam replaced the machine config location, files are trusted unless the test
    /// also set <see cref="OverrideFileTrust"/>: scratch files belong to whoever runs the tests.
    /// An owner that can't be read counts as untrusted.
    /// </remarks>
    private static bool IsTrustedFile(string path) {
        Func<string, bool>? trust;
        bool locationOverridden;
        lock (CacheLock) {
            trust = trustOverride;
            locationOverridden = pathOverride != null || directoryOverride != null;
        }
        if (trust != null)
            return trust(path);
        if (locationOverridden)
            return true;

        try {
            var owner = new FileInfo(path).GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            return IsTrustedOwner(owner);
        }
        catch (Exception ex) {
            ConfigurationDiagnostics.ReportWarning(
                "Could not read the owner of " + path + ", so its agent pins can only tighten: " + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// The pins of a file a standard user may have created, keeping only values that tighten:
    /// flags that read as <c>false</c>, a policy ceiling below <c>auto</c>, and start modes that
    /// read as <c>user</c>, each read the fail-closed way. Engine pins are dropped, because no
    /// engine is stricter than the other. Reports what was dropped, naming the file.
    /// </summary>
    private AgentAdminPolicy WithoutLoosening(string path) {
        var dropped = new List<string>();
        string? Keep(string key, string? value) {
            if (value == null || Tightens(key, value))
                return value;
            dropped.Add(key);
            return null;
        }

        var kept = new AgentAdminPolicy {
            Enabled = Keep(EnabledKey, Enabled),
            Policy = Keep(PolicyKey, Policy),
            Engine = Keep(EngineKey, Engine),
            UserSkills = Keep(UserSkillsKey, UserSkills),
            Reckless = Keep(RecklessKey, Reckless),
            SessionStart = Keep(SessionStartKey, SessionStart),
            RecordingStart = Keep(RecordingStartKey, RecordingStart),
            Terminal = Keep(TerminalKey, Terminal),
        };

        if (dropped.Count > 0)
            ConfigurationDiagnostics.ReportWarning(
                "Ignored agent pins " + string.Join(", ", dropped) + " in " + Path.GetFileName(path)
                + ": the file is not owned by Administrators or SYSTEM, so it can only tighten agent settings.");
        return kept;
    }

    private static readonly string[] LockableKeys = {
        EnabledKey, PolicyKey, EngineKey, UserSkillsKey, RecklessKey, SessionStartKey, RecordingStartKey, TerminalKey,
    };

    /// <summary>
    /// Whether pinning <paramref name="key"/> to <paramref name="value"/> can only make the agent
    /// stricter: a flag that reads as <c>false</c>, a policy below <c>auto</c>, a start mode that
    /// reads as <c>user</c>. Engine pins never count as tightening. Keys that aren't lockable
    /// change nothing, so they count as tightening.
    /// </summary>
    private static bool Tightens(string key, string value) {
        switch (key.Trim().ToLowerInvariant()) {
            case EnabledKey:
            case UserSkillsKey:
            case RecklessKey:
            case TerminalKey:
                return StrictestFlag(new List<string> { value }) == "false";
            case PolicyKey:
                return NormalizePolicy(value) != "auto";
            case EngineKey:
                return false;
            case SessionStartKey:
            case RecordingStartKey:
                return StrictestStart(new List<string> { value }) == "user";
            default:
                return true;
        }
    }

    private static List<string> LooseningPins(string path) {
        IniData data = ParseIni(ReadAllText(path));
        return LockableKeys.Where(key => Read(data, key) is string value && !Tightens(key, value)).ToList();
    }

    private static bool TrustedOrMissing(string path) => !File.Exists(path) || IsTrustedFile(path);

    /// <summary>
    /// Reports machine config files that pin different engines. The merge already resolves them to
    /// <c>ironpython</c>; the warning names the files so an administrator can see why their pin
    /// is not in force.
    /// </summary>
    private static void WarnAboutConflictingEngines(
        IReadOnlyList<string> paths, List<AgentAdminPolicy> policies, string? resolved) {
        var pins = paths.Zip(policies, (path, policy) => (path, engine: policy.Engine))
            .Where(pin => pin.engine != null)
            .ToList();
        bool conflicting = pins.Select(pin => pin.engine!.Trim().ToLowerInvariant()).Distinct().Count() > 1;
        if (!conflicting)
            return;

        ConfigurationDiagnostics.ReportWarning(
            "Machine config files pin different agent engines ("
            + string.Join(", ", pins.Select(pin => Path.GetFileName(pin.path) + ": " + pin.engine))
            + "); using " + resolved + ".");
    }

    private static AgentAdminPolicy Merge(List<AgentAdminPolicy> policies) => new AgentAdminPolicy {
        Enabled = Combine(policies.Select(policy => policy.Enabled), StrictestFlag),
        Policy = Combine(policies.Select(policy => policy.Policy), StrictestPolicy),
        Engine = Combine(policies.Select(policy => policy.Engine), StrictestEngine),
        UserSkills = Combine(policies.Select(policy => policy.UserSkills), StrictestFlag),
        Reckless = Combine(policies.Select(policy => policy.Reckless), StrictestFlag),
        SessionStart = Combine(policies.Select(policy => policy.SessionStart), StrictestStart),
        RecordingStart = Combine(policies.Select(policy => policy.RecordingStart), StrictestStart),
        Terminal = Combine(policies.Select(policy => policy.Terminal), StrictestFlag),
    };

    private static string? Combine(IEnumerable<string?> values, Func<List<string>, string> strictest) {
        List<string> present = values.Where(value => value != null).Select(value => value!).ToList();
        return present.Count == 0 ? null : strictest(present);
    }

    private static string StrictestFlag(List<string> values) =>
        values.All(value => bool.TryParse(value, out bool flag) && flag) ? "true" : "false";

    private static string StrictestStart(List<string> values) =>
        values.All(value => value.Trim().ToLowerInvariant() == "auto") ? "auto" : "user";

    private static string StrictestPolicy(List<string> values) =>
        values.Select(NormalizePolicy).OrderBy(PolicyRank).First();

    private static string NormalizePolicy(string value) {
        string normalized = value.Trim().ToLowerInvariant();
        return normalized == "ask" || normalized == "auto" ? normalized : "readonly";
    }

    private static int PolicyRank(string policy) => policy == "readonly" ? 0 : policy == "ask" ? 1 : 2;

    private static string StrictestEngine(List<string> values) {
        List<string> distinct = values.Select(value => value.Trim().ToLowerInvariant()).Distinct().ToList();
        bool agreed = distinct.Count == 1 && (distinct[0] == "ironpython" || distinct[0] == "cpython");
        return agreed ? distinct[0] : "ironpython";
    }

    /// <summary>
    /// Reads the file text itself instead of going through <see cref="IniConfiguration"/>, which
    /// treats a file it cannot read as empty. That fallback is right for a user config and wrong
    /// here, where an empty read would lift the lock.
    /// </summary>
    private static string ReadAllText(string configPath) {
        using var stream = new FileStream(
            configPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, IniConfiguration.DefaultFileEncoding, true);
        return reader.ReadToEnd();
    }

    private static IniData ParseIni(string text) {
        var parser = new IniDataParser();
        parser.Configuration.CaseInsensitive = true;
        parser.Configuration.CommentRegex = new Regex(@"^\s*[#;](.*)", RegexOptions.Compiled);
        parser.Configuration.SkipInvalidLines = false;
        parser.Configuration.AllowDuplicateSections = true;
        parser.Configuration.AllowDuplicateKeys = true;
        parser.Configuration.OverrideDuplicateKeys = true;
        return parser.Parse(text);
    }

    private static AgentAdminPolicy FailedRead() => new AgentAdminPolicy {
        Enabled = "false",
        Policy = "readonly",
        UserSkills = "false",
        Reckless = "false",
        SessionStart = "user",
        RecordingStart = "user",
        Terminal = "false",
        ReadFailed = true,
    };

    private static string RealMachineConfigDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        PyRevitLabsConsts.AppdataDirName);

    /// <summary>The machine config path pyRevit's own lookup resolves to.</summary>
    public static string ResolveMachineConfigPath() =>
        PyRevitInstallScope.FindConfigIniInDirectory(RealMachineConfigDirectory)
        ?? Path.Combine(RealMachineConfigDirectory, PyRevitLabsConsts.DefaultConfigsFileName);

    private static string MachineConfigDirectory => directoryOverride ?? RealMachineConfigDirectory;

    /// <summary>
    /// The machine config file new pins are written to: the one pyRevit's own lookup resolves to,
    /// or the default file name when the folder has none.
    /// </summary>
    public static string MachineConfigPath =>
        pathOverride
        ?? PyRevitInstallScope.FindConfigIniInDirectory(MachineConfigDirectory)
        ?? Path.Combine(MachineConfigDirectory, PyRevitLabsConsts.DefaultConfigsFileName);

    /// <summary>
    /// Every file that can carry a pin: all config-named inis in the machine config folder, or the
    /// default config path when the folder holds none.
    /// </summary>
    private static List<string> CandidatePaths() {
        if (pathOverride != null)
            return new List<string> { pathOverride };

        List<string> found = PyRevitInstallScope.FindAllConfigIniInDirectory(MachineConfigDirectory).ToList();
        return found.Count > 0 ? found : new List<string> { MachineConfigPath };
    }

    /// <summary>
    /// Pins <paramref name="key"/> to <paramref name="value"/> in <see cref="MachineConfigPath"/>,
    /// creating the file when missing, and removes the same pin from any other config file in the
    /// folder so the value written is the one in force. The caller validates the value.
    /// </summary>
    /// <remarks>
    /// Side effects: rewrites machine config files. A file carrying the ReadOnly attribute (a seeded
    /// admin lock) is unlocked for the write and locked again afterwards.
    /// The caller is responsible for requiring elevation.
    /// Invariant: a write never turns a pin into an administrator pin. An elevated write can leave
    /// Administrators owning the file (<c>lock</c> always does), so the pins a file not owned by an
    /// administrator holds that would loosen a setting, and so were not in force, are removed in
    /// the same write and reported.
    /// Each file's owner is judged before anything changes it.
    /// </remarks>
    /// <param name="key">One of the lockable keys, such as <see cref="EnabledKey"/>.</param>
    /// <param name="value">The value to pin, already validated by the caller.</param>
    /// <param name="prepareTarget">
    /// Runs after every file is checked and before anything is written, such as hardening the
    /// target's permissions. If it throws, nothing is written.
    /// </param>
    /// <exception cref="ArgumentException"><paramref name="key"/> is not a lockable key.</exception>
    /// <exception cref="InvalidDataException">
    /// A machine config file cannot be read or parsed. Nothing is written, so no setting in it is lost.
    /// </exception>
    public static void SetPin(string key, string value, Action? prepareTarget = null) {
        EnsureKnownKey(key);
        string target = MachineConfigPath;
        List<string> others = ExistingCandidates().Where(path => !SamePath(path, target)).ToList();
        foreach (string path in others)
            RequireParseable(path);
        if (File.Exists(target))
            RequireParseable(target);
        bool targetTrusted = TrustedOrMissing(target);

        prepareTarget?.Invoke();

        foreach (string path in others.Where(path => HasPin(path, key)))
            EditFile(path, configuration => configuration.RemoveOption(SectionName, key), TrustedOrMissing(path));
        EditFile(target, configuration => configuration.SetValue(SectionName, key, value), targetTrusted);
    }

    /// <summary>Removes the pin on <paramref name="key"/> from every machine config file.</summary>
    /// <inheritdoc cref="SetPin" path="/remarks"/>
    /// <exception cref="ArgumentException"><paramref name="key"/> is not a lockable key.</exception>
    /// <exception cref="InvalidDataException">
    /// A machine config file cannot be read or parsed. Nothing is written.
    /// </exception>
    public static void ClearPin(string key) {
        EnsureKnownKey(key);
        List<string> files = ExistingCandidates();
        foreach (string path in files)
            RequireParseable(path);
        foreach (string path in files.Where(path => HasPin(path, key)))
            EditFile(path, configuration => configuration.RemoveOption(SectionName, key), TrustedOrMissing(path));
    }

    /// <summary>Removes every pin from every machine config file.</summary>
    /// <inheritdoc cref="SetPin" path="/remarks"/>
    /// <exception cref="InvalidDataException">
    /// A machine config file cannot be read or parsed. Nothing is written.
    /// </exception>
    public static void ClearAllPins() {
        List<string> files = ExistingCandidates();
        foreach (string path in files)
            RequireParseable(path);
        foreach (string path in files.Where(path => ParseIni(ReadAllText(path)).Sections.ContainsSection(SectionName)))
            EditFile(path, configuration => configuration.RemoveSection(SectionName), trusted: true);
    }

    /// <summary>
    /// Replaces <paramref name="targetPath"/> with a copy of <paramref name="sourcePath"/>, keeping
    /// the <c>[agent.admin]</c> section the target had and dropping any the source has. Used to
    /// seed the machine config from a user's config without losing or forging administrator pins.
    /// </summary>
    /// <remarks>
    /// When neither file has the section the copy is byte for byte. Otherwise the result is
    /// rewritten through <see cref="IniConfiguration"/> and swapped in with a single replace, so
    /// the target keeps its permissions and a ReadOnly attribute it had.
    /// The same rule as <see cref="SetPin"/> applies: when the target isn't owned by an
    /// administrator, only its tightening pins are kept.
    /// Side effects: rewrites <paramref name="targetPath"/>.
    /// </remarks>
    /// <exception cref="InvalidDataException">
    /// <paramref name="sourcePath"/> can't be read or parsed, or <paramref name="targetPath"/>
    /// exists but can't be, so whether it holds pins is unknown. Nothing is written.
    /// </exception>
    public static void SeedKeepingPins(string sourcePath, string targetPath) {
        RequireParseable(sourcePath,
            "The config to seed from \"" + sourcePath + "\" can't be read or parsed",
            "Fix it before seeding, so the machine config isn't replaced with an empty one.");
        var targetPins = new List<KeyValuePair<string, string>>();
        bool targetHasPins = false;
        bool targetTrusted = TrustedOrMissing(targetPath);
        if (File.Exists(targetPath)) {
            RequireParseable(targetPath);
            IniData target = ParseIni(ReadAllText(targetPath));
            if (target.Sections.ContainsSection(SectionName)) {
                targetHasPins = true;
                foreach (KeyData key in target[SectionName]) {
                    string value = Read(target, key.KeyName) ?? string.Empty;
                    if (targetTrusted || Tightens(key.KeyName, value))
                        targetPins.Add(new KeyValuePair<string, string>(key.KeyName, value));
                }
            }
        }

        if (!targetHasPins && !HasAdminSection(sourcePath)) {
            File.Copy(sourcePath, targetPath, true);
            return;
        }

        string staged = targetPath + "." + Guid.NewGuid().ToString("N") + ".seed";
        try {
            File.Copy(sourcePath, staged);
            EditFile(targetPath, configuration => {
                if (configuration.HasSection(SectionName))
                    configuration.RemoveSection(SectionName);
                foreach (KeyValuePair<string, string> pin in targetPins)
                    configuration.SetValue(SectionName, pin.Key, pin.Value);
            }, targetTrusted, contentFrom: staged);
        }
        finally {
            if (File.Exists(staged))
                File.Delete(staged);
        }
    }

    private static bool HasAdminSection(string path) =>
        ParseIni(ReadAllText(path)).Sections.ContainsSection(SectionName);

    private static List<string> ExistingCandidates() =>
        CandidatePaths().Where(File.Exists).ToList();

    private static bool SamePath(string first, string second) =>
        string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);

    private static bool HasPin(string path, string key) => Read(ParseIni(ReadAllText(path)), key) != null;

    private static void EnsureKnownKey(string key) {
        if (key != EnabledKey && key != PolicyKey && key != EngineKey && key != UserSkillsKey && key != RecklessKey
            && key != SessionStartKey && key != RecordingStartKey && key != TerminalKey)
            throw new ArgumentException("Not a lockable agent setting: " + key, nameof(key));
    }

    /// <summary>
    /// <see cref="IniConfiguration"/> moves a file it cannot parse aside and starts empty, so saving
    /// after that would replace the whole machine config with only the new pin. Parse strictly first.
    /// </summary>
    private static void RequireParseable(string path) =>
        RequireParseable(path,
            "The machine config \"" + path + "\" can't be read or parsed",
            "Fix or remove it before changing agent locks or seeding, so nothing in it is lost.");

    private static void RequireParseable(string path, string problem, string advice) {
        try {
            ParseIni(ReadAllText(path));
        }
        catch (Exception ex) {
            throw new InvalidDataException(problem + " (" + ex.Message + "). " + advice, ex);
        }
    }

    /// <summary>
    /// Applies <paramref name="edit"/> and swaps the result in with a single replace, so a reader
    /// never sees a half-written file: a truncated one would parse as "nothing pinned".
    /// </summary>
    /// <remarks>
    /// <see cref="File.Replace(string, string, string?)"/> keeps the replaced file's permissions and
    /// attributes, which is what keeps the restricted ACL <c>lock</c> applied. Nothing here relies on
    /// whether it keeps the owner: <paramref name="trusted"/> is judged before the write starts.
    /// </remarks>
    /// <param name="path">The machine config file to rewrite; it is created when missing.</param>
    /// <param name="edit">The change to make to the file's settings.</param>
    /// <param name="trusted">
    /// Whether <paramref name="path"/> was owned by an administrator before this write started.
    /// When false, its loosening pins are removed before <paramref name="edit"/> runs and reported,
    /// so the write can't put them in force.
    /// </param>
    /// <param name="contentFrom">
    /// A file whose settings the edit starts from instead of <paramref name="path"/>'s own; it must
    /// be a scratch copy, because <see cref="IniConfiguration"/> moves a file it can't parse aside.
    /// </param>
    private static void EditFile(string path, Action<IConfiguration> edit, bool trusted, string? contentFrom = null) {
        List<string> dropped = trusted || !File.Exists(path) ? new List<string>() : LooseningPins(path);
        bool wasReadOnly = PyRevitInstallScope.HasReadOnlyAttribute(path);
        if (wasReadOnly)
            File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            IConfiguration configuration = IniConfiguration.Create(contentFrom ?? path);
            foreach (string key in dropped)
                configuration.RemoveOption(SectionName, key);
            edit(configuration);
            configuration.SaveConfiguration(temporary);
            if (File.Exists(path))
                File.Replace(temporary, path, null);
            else
                File.Move(temporary, path);
            if (dropped.Count > 0)
                ConfigurationDiagnostics.ReportWarning(
                    "Removed agent pins " + string.Join(", ", dropped) + " from " + Path.GetFileName(path)
                    + ": the file was not owned by Administrators or SYSTEM, so they were not in force, "
                    + "and keeping them in a file an administrator rewrote would have put them in force.");
        }
        finally {
            if (File.Exists(temporary))
                File.Delete(temporary);
            if (wasReadOnly)
                File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
            lock (CacheLock)
                cached = null;
        }
    }

    internal static void OverrideMachineConfigPath(string? path) {
        lock (CacheLock) {
            pathOverride = path;
            directoryOverride = null;
            cached = null;
        }
    }

    /// <summary>
    /// Test seam: decides which machine config files count as owned by an administrator, in place
    /// of reading their owners. Null restores the default.
    /// </summary>
    internal static void OverrideFileTrust(Func<string, bool>? trust) {
        lock (CacheLock) {
            trustOverride = trust;
            cached = null;
        }
    }

    internal static void OverrideMachineConfigDirectory(string? directory) {
        lock (CacheLock) {
            directoryOverride = directory;
            pathOverride = null;
            cached = null;
        }
    }

    private static string? Read(IniData data, string key) {
        if (!data.Sections.ContainsSection(SectionName) || !data[SectionName].ContainsKey(key))
            return null;
        return Unquote((data[SectionName][key] ?? string.Empty).Trim());
    }

    /// <summary>
    /// Strips one pair of quotes wrapping the whole value. A quote without its partner is left in
    /// place, so the value is invalid and reads as the strictest one instead of as the quoted word.
    /// </summary>
    private static string Unquote(string value) {
        bool wrapped = value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"';
        return wrapped ? value.Substring(1, value.Length - 2).Trim() : value;
    }

    /// <summary>
    /// Modification time and length, so a read that lands between a writer's truncate and its last
    /// write, and so sees a shorter file, can't be cached under the key of the finished file.
    /// </summary>
    private static string SafeStamp(string path) {
        try {
            return File.Exists(path)
                ? File.GetLastWriteTimeUtc(path).Ticks + ":" + new FileInfo(path).Length
                : "missing";
        }
        catch {
            return "unknown";
        }
    }
}
