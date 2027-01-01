using Build.Helpers;
using Build.Modules;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Build.Tests;

[TestClass]
[TestCategory("HostFree")]
[TestCategory("Unit")]
public sealed class WingetManifestHelperTests
{
    [TestMethod]
    public void RemoveElevationProhibited_stripsLineFromUserInstallerYaml()
    {
        var root = Path.Combine(Path.GetTempPath(), "winget-test-" + Guid.NewGuid().ToString("N"));
        var versionDir = Path.Combine(root, "manifests", "p", "pyRevit", "pyRevit", "6.5.0.26173");
        Directory.CreateDirectory(versionDir);

        var installerPath = Path.Combine(versionDir, "pyRevit.pyRevit.installer.yaml");
        File.WriteAllLines(
            installerPath,
            [
                "Installers:",
                "- Architecture: x86",
                "  Scope: user",
                "  ElevationRequirement: elevationProhibited",
                "  InstallerSha256: ABC",
                "- Architecture: x64",
                "  Scope: machine",
                "  InstallerSha256: DEF",
            ]);

        WingetManifestHelper.RemoveElevationProhibited(versionDir);

        var lines = File.ReadAllLines(installerPath);
        CollectionAssert.DoesNotContain(lines, "  ElevationRequirement: elevationProhibited");
        CollectionAssert.Contains(lines, "  Scope: user");
        CollectionAssert.Contains(lines, "  InstallerSha256: ABC");
        CollectionAssert.Contains(lines, "  InstallerSha256: DEF");

        Directory.Delete(root, recursive: true);
    }

    [TestMethod]
    public void RemoveElevationProhibited_leavesMachineOnlyInstallerYamlUnchanged()
    {
        var root = Path.Combine(Path.GetTempPath(), "winget-test-" + Guid.NewGuid().ToString("N"));
        var versionDir = Path.Combine(root, "manifests", "p", "pyRevit", "pyRevit", "6.5.0.26173");
        Directory.CreateDirectory(versionDir);

        var installerPath = Path.Combine(versionDir, "pyRevit.pyRevit.installer.yaml");
        var original =
            string.Join(
                Environment.NewLine,
                "Installers:",
                "- Architecture: x64",
                "  Scope: machine",
                "  InstallerSha256: DEF",
                "");
        File.WriteAllText(installerPath, original);

        WingetManifestHelper.RemoveElevationProhibited(versionDir);

        Assert.AreEqual(original, File.ReadAllText(installerPath));

        Directory.Delete(root, recursive: true);
    }

    [TestMethod]
    public void FindVersionManifestDirectory_locatesPackageVersionFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "winget-test-" + Guid.NewGuid().ToString("N"));
        var versionDir = Path.Combine(root, "manifests", "p", "pyRevit", "pyRevit.CLI", "6.5.0.26173");
        Directory.CreateDirectory(versionDir);
        File.WriteAllText(Path.Combine(versionDir, "pyRevit.pyRevit.CLI.installer.yaml"), "PackageVersion: 6.5.0.26173");

        var found = WingetManifestHelper.FindVersionManifestDirectory(root, "pyRevit.pyRevit.CLI", "6.5.0.26173");

        Assert.AreEqual(versionDir, found);

        Directory.Delete(root, recursive: true);
    }

    [TestMethod]
    public void ParseInstallers_usesTopLevelValuesForEntriesWithoutTheirOwn()
    {
        var yaml = string.Join(
            "\r\n",
            "# Created using wingetcreate 1.28.1.0",
            "PackageIdentifier: pyRevit.pyRevit.CLI",
            "InstallerType: inno",
            "Scope: machine",
            "Commands:",
            "- pyrevit",
            "- pyrevit-doctor",
            "Installers:",
            "- Architecture: x64",
            "  InstallerUrl: https://example.com/setup.exe",
            "  InstallerSha256: ABC",
            "ManifestType: installer",
            "");

        var installers = WingetManifestHelper.ParseInstallers(yaml);

        CollectionAssert.AreEqual(new[] { new WingetInstaller("x64", "machine", "inno") }, installers.ToArray());
    }

    [TestMethod]
    public void ParseInstallers_readsTheValuesOfEachEntry()
    {
        var yaml = string.Join(
            "\n",
            "PackageIdentifier: pyRevit.pyRevit.CLI",
            "Scope: machine",
            "Commands:",
            "- pyrevit",
            "Installers:",
            "- Architecture: x64",
            "  InstallerType: inno",
            "  InstallerUrl: https://example.com/setup.exe",
            "  InstallerSha256: ABC",
            "- InstallerType: wix",
            "  Architecture: x86",
            "  Scope: user",
            "  InstallerUrl: https://example.com/setup.msi",
            "  InstallerSha256: DEF",
            "ManifestType: installer",
            "");

        var installers = WingetManifestHelper.ParseInstallers(yaml);

        CollectionAssert.AreEqual(
            new[] { new WingetInstaller("x64", "machine", "inno"), new WingetInstaller("x86", "user", "wix") },
            installers.ToArray());
    }

    [TestMethod]
    public void ParseInstallers_ignoresCommentsAndExtraSpaces()
    {
        var yaml = string.Join(
            "\n",
            "InstallerType: inno # built with Inno Setup",
            "Installers: # two of them",
            "  -   Architecture: x64",
            "      # added by hand",
            "      Scope: \"machine\" # all users",
            "      InstallerUrl: https://example.com/setup.exe#latest",
            "  - # for one user",
            "    Architecture: x86",
            "    Scope: user",
            "");

        var installers = WingetManifestHelper.ParseInstallers(yaml);

        CollectionAssert.AreEqual(
            new[] { new WingetInstaller("x64", "machine", "inno"), new WingetInstaller("x86", "user", "inno") },
            installers.ToArray());
    }

    [TestMethod]
    [DataRow("\"Scope\": user")]
    [DataRow("Scope : user")]
    public void ParseInstallers_findsAValueOfTheEntryHoweverItIsWritten(string scope)
    {
        var yaml = string.Join(
            "\n",
            "InstallerType: inno",
            "Scope: machine",
            "Installers:",
            "- Architecture: x64",
            "  " + scope,
            "- {Architecture: x64}",
            "");

        var installers = WingetManifestHelper.ParseInstallers(yaml);

        CollectionAssert.AreEqual(
            new[] { new WingetInstaller("x64", "user", "inno"), new WingetInstaller("x64", "machine", "inno") },
            installers.ToArray());
    }

    [TestMethod]
    public void ParseInstallers_skipsListsInsideAnEntry()
    {
        var yaml = string.Join(
            "\n",
            "Installers:",
            "- Architecture: x64",
            "  Commands:",
            "  - pyrevit",
            "  AppsAndFeaturesEntries:",
            "  - DisplayName: pyRevit",
            "    InstallerType: msi",
            "  InstallerType: inno",
            "  Scope: machine",
            "ManifestType: installer",
            "");

        var installers = WingetManifestHelper.ParseInstallers(yaml);

        CollectionAssert.AreEqual(new[] { new WingetInstaller("x64", "machine", "inno") }, installers.ToArray());
    }

    [TestMethod]
    public void SelectLatestVersion_picksHighestVersionAndIgnoresNonVersionFolders()
    {
        var latest = WingetManifestHelper.SelectLatestVersion(["6.5.4.26228", "not-a-version", "6.10.0", "6.9.1"]);

        Assert.AreEqual("6.10.0", latest);
    }

    [TestMethod]
    public void EnsureCompatibleInstallers_passesWhenTheInstallersMatchInAnyOrder()
    {
        var published = new WingetPublishedInstallers(
            "6.5.5.26237",
            [new WingetInstaller("x64", "machine", "inno"), new WingetInstaller("X86", "user", "inno")]);

        WingetManifestHelper.EnsureCompatibleInstallers(
            published,
            [Intended("x86", "user"), Intended("x64", "machine")],
            "pyRevit.pyRevit.CLI");
    }

    [TestMethod]
    public void EnsureCompatibleInstallers_throwsWithRunbookWhenCountsDiffer()
    {
        var published = new WingetPublishedInstallers(
            "6.5.4.26228",
            [new WingetInstaller("x64", "machine", "inno")]);

        var exception = Assert.ThrowsExactly<InvalidOperationException>(
            () => WingetManifestHelper.EnsureCompatibleInstallers(
                published,
                [Intended("x64", "machine"), Intended("x64", "machine")],
                "pyRevit.pyRevit.CLI"));

        StringAssert.Contains(exception.Message, "pyRevit.pyRevit.CLI");
        StringAssert.Contains(exception.Message, "6.5.4.26228");
        StringAssert.Contains(exception.Message, "1 installer(s) [x64/machine inno]");
        StringAssert.Contains(exception.Message, "2 [x64/machine, x64/machine]");
        StringAssert.Contains(exception.Message, "baseline migration PR");
    }

    /// <summary>
    /// Regression for pyrevitlabs/pyRevit#4642: a third-party submission published the per-user
    /// installer, and the check only compared the number of installers.
    /// </summary>
    [TestMethod]
    [TestCategory("Regression")]
    [DataRow("x86", "user", "x86/user")]
    [DataRow("x86", "machine", "x86/machine")]
    [DataRow("x64", "user", "x64/user")]
    [DataRow("x64", "", "x64/no scope")]
    public void EnsureCompatibleInstallers_throwsWhenArchitectureOrScopeDiffers(
        string architecture,
        string scope,
        string described)
    {
        var published = new WingetPublishedInstallers(
            "7.2.0.26357",
            [new WingetInstaller(architecture, scope, "inno")]);

        var exception = Assert.ThrowsExactly<InvalidOperationException>(
            () => WingetManifestHelper.EnsureCompatibleInstallers(
                published,
                [Intended("x64", "machine")],
                "pyRevit.pyRevit"));

        StringAssert.Contains(exception.Message, $"1 installer(s) [{described} inno]");
        StringAssert.Contains(exception.Message, "1 [x64/machine]");
    }

    [TestMethod]
    public void ToArgument_overridesTheArchitectureAndScope()
    {
        Assert.AreEqual("https://example.com/setup.exe|x64|machine", Intended("x64", "machine").ToArgument());
    }

    /// <summary>
    /// Regression for pyrevitlabs/pyRevit#4642: when GitHub didn't return the published manifest, the check was
    /// skipped without a word.
    /// </summary>
    [TestMethod]
    [TestCategory("Regression")]
    public void EnsurePublishedBaselineSupports_warnsWhenThePublishedInstallersAreUnknown()
    {
        var warnings = new List<string>();

        PublishWingetModule.EnsurePublishedBaselineSupports(
            null,
            [Intended("x64", "machine")],
            "pyRevit.pyRevit",
            warnings.Add);

        Assert.HasCount(1, warnings);
        StringAssert.Contains(warnings[0], "pyRevit.pyRevit");
        StringAssert.Contains(warnings[0], "not checked");
    }

    [TestMethod]
    public void EnsurePublishedBaselineSupports_stopsWithoutAWarningWhenTheInstallersDiffer()
    {
        var warnings = new List<string>();
        var published = new WingetPublishedInstallers("7.2.0.26357", [new WingetInstaller("x86", "user", "inno")]);

        Assert.ThrowsExactly<InvalidOperationException>(
            () => PublishWingetModule.EnsurePublishedBaselineSupports(
                published,
                [Intended("x64", "machine")],
                "pyRevit.pyRevit",
                warnings.Add));

        Assert.IsEmpty(warnings);
    }

    private static WingetInstallerUrl Intended(string architecture, string scope) =>
        new("https://example.com/setup.exe", architecture, scope);
}
