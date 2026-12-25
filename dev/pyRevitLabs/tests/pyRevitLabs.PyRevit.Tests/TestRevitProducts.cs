using System.Reflection;
using pyRevitLabs.PyRevit;
using pyRevitLabs.TargetApps.Revit;

namespace pyRevitLabs.PyRevit.Tests;

/// <summary>
///     Builds host-free stand-ins for an installed Revit and for a pyRevit clone on disk.
/// </summary>
internal static class TestRevitProducts {
    /// <summary>
    ///     Creates a Revit 2026 product without an installation, optionally located at <paramref name="installPath"/>.
    /// </summary>
    internal static RevitProduct Fake2026(string? installPath = null) {
        var hostInfo = new HostProductInfo {
            meta = new HostProductInfoMeta { schema = "1.0" },
            product = "Autodesk Revit",
            release = "2026 First Customer Ship",
            version = "26.0.4.409",
            build = "20250101_0000",
            target = "x64"
        };
        var product = (RevitProduct)Activator.CreateInstance(
            typeof(RevitProduct), BindingFlags.Instance | BindingFlags.NonPublic, null, new object[] { hostInfo, false }, null)!;
        if (installPath != null)
            product.InstallLocation = installPath;
        return product;
    }

    /// <summary>
    ///     Creates an attachment of a fake clone to a fake Revit 2026, both under <paramref name="root"/>.
    /// </summary>
    internal static PyRevitAttachment MakeAttachment(string root, PyRevitAttachmentType type) {
        var clone = MakeClone(Path.Combine(root, "clone"), "fake");
        var engine = clone.GetEngines().Single();
        var manifest = new RevitAddonManifest(PyRevitConsts.AddinName, engine.AssemblyPath, PyRevitConsts.AddinId,
                                              PyRevitConsts.AddinClassName, PyRevitConsts.VendorId);
        var attachment = new PyRevitAttachment(manifest, Fake2026(Path.Combine(root, "Revit 2026")), type);
        attachment.SetClone(clone);
        return attachment;
    }

    /// <summary>
    ///     Creates the minimal folder layout of a clone with one runner engine at <paramref name="cloneRoot"/>.
    /// </summary>
    internal static PyRevitClone MakeClone(string cloneRoot, string? name = null) {
        var engineDirectory = Path.Combine(cloneRoot, "bin", "netfx", "engines", "2712");
        Directory.CreateDirectory(Path.Combine(cloneRoot, "pyrevitlib", "pyrevit"));
        Directory.CreateDirectory(Path.Combine(cloneRoot, "bin", "netcore", "engines"));
        Directory.CreateDirectory(engineDirectory);
        File.WriteAllText(Path.Combine(engineDirectory, "pyRevitRunner.dll"), string.Empty);
        return new PyRevitClone(cloneRoot, name);
    }
}
