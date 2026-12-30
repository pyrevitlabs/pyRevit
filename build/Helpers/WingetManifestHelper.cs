using System.Text.Json;
using System.Text.RegularExpressions;

namespace Build.Helpers;

/// <summary>
/// One entry of an installer manifest. A value the manifest leaves out is an empty string.
/// </summary>
public sealed record WingetInstaller(string Architecture, string Scope, string InstallerType);

/// <summary>
/// The installer set currently published for a package's latest version in microsoft/winget-pkgs.
/// </summary>
public sealed record WingetPublishedInstallers(string LatestVersion, IReadOnlyList<WingetInstaller> Installers);

/// <summary>
/// An installer this pipeline submits, with the architecture and scope its manifest entry must have.
/// </summary>
public sealed record WingetInstallerUrl(string Url, string Architecture, string Scope)
{
    /// <summary>
    /// The <c>url|architecture|scope</c> form that <c>wingetcreate update -u</c> takes.
    /// </summary>
    public string ToArgument() => $"{Url}|{Architecture}|{Scope}";
}

public static class WingetManifestHelper
{
    private const string WingetPkgsCatalogApiUrl = "https://api.github.com/repos/microsoft/winget-pkgs/contents/manifests/p/";

    private const string WingetPkgsRawContentUrl = "https://raw.githubusercontent.com/microsoft/winget-pkgs/master/manifests/p/";

    public const string ElevationProhibitedLine = "ElevationRequirement: elevationProhibited";

    private static readonly Regex YamlComment = new(@"(^|\s)#.*$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Resolves the latest published version of <paramref name="packageId"/> in microsoft/winget-pkgs
    /// and reads its installers.
    /// Returns null when the package is unpublished or GitHub answers with an error, letting callers
    /// fail open: wingetcreate itself rejects every incompatible update except a different scope, so
    /// this lookup mostly turns late failures into actionable ones.
    /// </summary>
    public static async Task<WingetPublishedInstallers?> GetPublishedInstallerSetAsync(
        string packageId,
        CancellationToken cancellationToken = default)
    {
        var pathSegments = string.Join('/', packageId.Split('.'));
        using var client = CreateWingetPkgsClient();

        using var listResponse = await client.GetAsync(WingetPkgsCatalogApiUrl + pathSegments, cancellationToken);
        if (!listResponse.IsSuccessStatusCode)
        {
            return null;
        }

        var listedVersions = SelectVersionNames(await listResponse.Content.ReadAsStringAsync(cancellationToken));
        var latestVersion = SelectLatestVersion(listedVersions);
        if (latestVersion is null)
        {
            return null;
        }

        var installerManifestUrl = $"{WingetPkgsRawContentUrl}{pathSegments}/{latestVersion}/{packageId}.installer.yaml";
        using var installerResponse = await client.GetAsync(installerManifestUrl, cancellationToken);
        if (!installerResponse.IsSuccessStatusCode)
        {
            return null;
        }

        var installerYaml = await installerResponse.Content.ReadAsStringAsync(cancellationToken);
        return new WingetPublishedInstallers(latestVersion, ParseInstallers(installerYaml));
    }

    /// <summary>
    /// Reads the entries of an installer manifest, in order.
    /// An entry inherits the top-level Architecture, Scope and InstallerType unless it declares its own.
    /// Lists nested in an entry, such as AppsAndFeaturesEntries, are skipped: they can repeat these keys.
    /// </summary>
    public static IReadOnlyList<WingetInstaller> ParseInstallers(string installerYaml)
    {
        var topLevel = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<Dictionary<string, string>>();
        var inInstallersSection = false;
        var entryIndent = 0;
        int? fieldIndent = null;

        foreach (var rawLine in installerYaml.Split('\n'))
        {
            var line = YamlComment.Replace(rawLine, string.Empty).TrimEnd();
            var text = line.TrimStart();
            if (text.Length == 0)
            {
                continue;
            }

            var indent = line.Length - text.Length;
            var startsListItem = text == "-" || text.StartsWith("- ", StringComparison.Ordinal);

            if (indent == 0 && !startsListItem)
            {
                inInstallersSection = text.Equals("Installers:", StringComparison.OrdinalIgnoreCase);
                AddYamlScalar(topLevel, text);
                continue;
            }

            if (!inInstallersSection)
            {
                continue;
            }

            if (startsListItem && (entries.Count == 0 || indent == entryIndent))
            {
                var firstField = text[1..].TrimStart();
                entryIndent = indent;
                fieldIndent = firstField.Length == 0 ? null : line.Length - firstField.Length;
                entries.Add(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
                AddYamlScalar(entries[^1], firstField);
                continue;
            }

            if (startsListItem || entries.Count == 0)
            {
                continue;
            }

            fieldIndent ??= indent;
            if (indent == fieldIndent)
            {
                AddYamlScalar(entries[^1], text);
            }
        }

        string Effective(Dictionary<string, string> entry, string key) =>
            entry.GetValueOrDefault(key) ?? topLevel.GetValueOrDefault(key, string.Empty);

        return entries
            .Select(entry => new WingetInstaller(
                Effective(entry, "Architecture"),
                Effective(entry, "Scope"),
                Effective(entry, "InstallerType")))
            .ToArray();
    }

    /// <summary>
    /// Guards against installer-set drift between this pipeline and the published winget catalog.
    /// wingetcreate update replaces the published installers one for one and keeps their architecture
    /// and scope. It rejects another installer count or architecture late, and doesn't notice another
    /// scope when one installer is published, so the manifest would list a machine-wide installer as
    /// per-user. Such a difference needs a baseline migration PR against microsoft/winget-pkgs first.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the installers differ in number, architecture or scope.
    /// </exception>
    public static void EnsureCompatibleInstallers(
        WingetPublishedInstallers published,
        IReadOnlyCollection<WingetInstallerUrl> intended,
        string packageId)
    {
        var publishedTargets = SortTargets(published.Installers.Select(i => DescribeTarget(i.Architecture, i.Scope)));
        var intendedTargets = SortTargets(intended.Select(i => DescribeTarget(i.Architecture, i.Scope)));

        if (publishedTargets.SequenceEqual(intendedTargets, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        var publishedList = published.Installers
            .Select(i => $"{DescribeTarget(i.Architecture, i.Scope)} {i.InstallerType}".TrimEnd());

        throw new InvalidOperationException(
            $"WinGet baseline mismatch for {packageId}: the latest published version "
            + $"{published.LatestVersion} in microsoft/winget-pkgs contains {published.Installers.Count} "
            + $"installer(s) [{string.Join(", ", publishedList)}] but this pipeline intends to submit "
            + $"{intended.Count} [{string.Join(", ", intendedTargets)}]. wingetcreate update cannot add or "
            + $"remove installers or change their architecture or scope. "
            + $"Submit a baseline migration PR that publishes the intended installer set for "
            + $"{published.LatestVersion} (or adds a new version with it), merge it, then re-run.");
    }

    public static string FindVersionManifestDirectory(string outputDir, string packageId, string version)
    {
        var expectedFileName = packageId + ".installer.yaml";

        foreach (var file in Directory.EnumerateFiles(outputDir, expectedFileName, SearchOption.AllDirectories))
        {
            var directory = Path.GetDirectoryName(file);
            if (directory is not null
                && string.Equals(Path.GetFileName(directory), version, StringComparison.OrdinalIgnoreCase))
            {
                return directory;
            }
        }

        throw new DirectoryNotFoundException(
            string.Format(
                "Could not find WinGet manifest directory for {0} version {1} under {2}.",
                packageId,
                version,
                outputDir));
    }

    public static void RemoveElevationProhibited(string manifestsRoot)
    {
        foreach (var file in Directory.EnumerateFiles(manifestsRoot, "*.installer.yaml", SearchOption.AllDirectories))
        {
            var lines = File.ReadAllLines(file);
            var filtered = lines.Where(line => !IsElevationProhibitedLine(line)).ToArray();
            if (filtered.Length != lines.Length)
            {
                File.WriteAllLines(file, filtered);
            }
        }
    }

    private static bool IsElevationProhibitedLine(string line) =>
        string.Equals(line.Trim(), ElevationProhibitedLine, StringComparison.OrdinalIgnoreCase);

    private static HttpClient CreateWingetPkgsClient()
    {
        var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("pyrevit-build");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private static IReadOnlyList<string> SelectVersionNames(string catalogJson)
    {
        using var document = JsonDocument.Parse(catalogJson);
        var versionNames = new List<string>();

        foreach (var entry in document.RootElement.EnumerateArray())
        {
            if (entry.GetProperty("type").GetString() != "dir")
            {
                continue;
            }

            var name = entry.GetProperty("name").GetString();
            if (name is not null && Version.TryParse(name, out _))
            {
                versionNames.Add(name);
            }
        }

        return versionNames;
    }

    /// <summary>
    /// Returns the highest version among manifest folder names; names that are not versions are ignored.
    /// Returns null when no name is a version.
    /// </summary>
    public static string? SelectLatestVersion(IReadOnlyList<string> versionNames)
    {
        string? latestName = null;
        Version? latestVersion = null;

        foreach (var name in versionNames)
        {
            if (!Version.TryParse(name, out var version))
            {
                continue;
            }

            if (latestVersion is null || version > latestVersion)
            {
                latestVersion = version;
                latestName = name;
            }
        }

        return latestName;
    }

    private static string DescribeTarget(string architecture, string scope) =>
        $"{(architecture.Length > 0 ? architecture : "no architecture")}/{(scope.Length > 0 ? scope : "no scope")}";

    private static string[] SortTargets(IEnumerable<string> targets) =>
        targets.Order(StringComparer.OrdinalIgnoreCase).ToArray();

    private static void AddYamlScalar(Dictionary<string, string> values, string text)
    {
        var separator = text.IndexOf(':');
        if (separator < 0)
        {
            return;
        }

        values[text[..separator]] = text[(separator + 1)..].Trim().Trim('"', '\'');
    }
}
