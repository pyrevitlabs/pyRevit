using System.Reflection;
using pyRevitLabs.PyRevit;
using pyRevitLabs.TargetApps.Revit;

namespace pyRevitLabs.PyRevit.Tests;

/// <summary>
///     Verifies which registered clone a launch attachment resolves to, so a run on an unregistered clone nested
///     in a registered one keeps the selected clone. Regression for #4334.
/// </summary>
[TestFixture]
[Category("HostFree")]
[Category("Unit")]
[Category("Regression")]
public class LaunchCloneResolutionTests {
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pyRevitLaunchResolve_" + Guid.NewGuid().ToString("N"));

    /// <summary>Deletes the fake clones.</summary>
    [TearDown]
    public void Cleanup() {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private PyRevitClone MakeClone(string cloneRoot, string? name = null) {
        var engineDirectory = Path.Combine(cloneRoot, "bin", "netfx", "engines", "2712");
        Directory.CreateDirectory(Path.Combine(cloneRoot, "pyrevitlib", "pyrevit"));
        Directory.CreateDirectory(Path.Combine(cloneRoot, "bin", "netcore", "engines"));
        Directory.CreateDirectory(engineDirectory);
        File.WriteAllText(Path.Combine(engineDirectory, "pyRevitRunner.dll"), string.Empty);
        return new PyRevitClone(cloneRoot, name);
    }

    private static PyRevitAttachment AttachmentFor(PyRevitClone clone, PyRevitAttachmentType type) {
        var engine = clone.GetEngines().Single();
        var manifest = new RevitAddonManifest(PyRevitConsts.AddinName, engine.AssemblyPath, PyRevitConsts.AddinId,
                                              PyRevitConsts.AddinClassName, PyRevitConsts.VendorId);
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
        return new PyRevitAttachment(manifest, product, type);
    }

    /// <summary>A launch of an unregistered clone nested in a registered one keeps the nested clone.</summary>
    [Test]
    public void ALaunchOfAnUnregisteredNestedCloneIsNotResolvedToItsRegisteredParent() {
        var parent = MakeClone(Path.Combine(_root, "parent"), "parent");
        var nested = MakeClone(Path.Combine(_root, "parent", "nested"));
        var attachment = AttachmentFor(nested, PyRevitAttachmentType.PerLaunch);

        PyRevitAttachments.ResolveRegisteredClone(attachment, new[] { parent });

        Assert.That(attachment.Clone!.ClonePath, Is.EqualTo(nested.ClonePath));
    }

    /// <summary>A launch of a registered clone resolves to the registered entry.</summary>
    [Test]
    public void ALaunchOfARegisteredCloneResolvesToTheRegisteredClone() {
        var parent = MakeClone(Path.Combine(_root, "parent"), "parent");
        var attachment = AttachmentFor(parent, PyRevitAttachmentType.PerLaunch);
        var registered = new PyRevitClone(parent.ClonePath, "registered");

        PyRevitAttachments.ResolveRegisteredClone(attachment, new[] { registered });

        Assert.That(attachment.Clone, Is.SameAs(registered));
    }

    /// <summary>A shared per-year attachment still resolves to a registered ancestor clone.</summary>
    [Test]
    public void APerYearAttachmentStillResolvesToARegisteredAncestor() {
        var parent = MakeClone(Path.Combine(_root, "parent"), "parent");
        var nested = MakeClone(Path.Combine(_root, "parent", "nested"));
        var attachment = AttachmentFor(nested, PyRevitAttachmentType.CurrentUser);

        PyRevitAttachments.ResolveRegisteredClone(attachment, new[] { parent });

        Assert.That(attachment.Clone, Is.SameAs(parent));
    }
}
