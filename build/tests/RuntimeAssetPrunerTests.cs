using Build.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Build.Tests;

/// <summary>
/// Regression tests for shipping Linux and macOS native binaries to Windows users (found in #4399).
/// </summary>
[TestClass]
[TestCategory("HostFree")]
[TestCategory("Integration")]
[TestCategory("Regression")]
public sealed class RuntimeAssetPrunerTests
{
    private string _root = null!;

    [TestInitialize]
    public void CreateRoot() => _root = Directory.CreateTempSubdirectory("pyrevit-prune-").FullName;

    [TestCleanup]
    public void DeleteRoot() => Directory.Delete(_root, recursive: true);

    [TestMethod]
    public void Removes_non_Windows_runtimes_at_any_depth_and_keeps_the_rest()
    {
        var kept = new[]
        {
            Add("runtimes", "win", "lib", "net8.0", "System.Management.dll"),
            Add("runtimes", "win-x64", "native", "git2.dll"),
            Add("runtimes", "any", "lib", "netstandard2.0", "Portable.dll"),
            Add("netcore", "linux-x64", "unrelated.txt"),
        };
        var removed = new[]
        {
            Add("runtimes", "linux-x64", "native", "libgit2.so"),
            Add("runtimes", "osx-arm64", "native", "libgit2.dylib"),
            Add("netcore", "engines", "IPY2712PR", "runtimes", "android-arm", "libMono.Unix.so"),
        };

        var folders = RuntimeAssetPruner.RemoveNonWindows(_root);

        Assert.AreEqual(3, folders.Count);
        foreach (var file in kept)
        {
            Assert.IsTrue(File.Exists(file), file);
        }

        foreach (var file in removed)
        {
            Assert.IsFalse(File.Exists(file), file);
        }
    }

    [TestMethod]
    public void Removes_a_runtimes_folder_that_is_left_empty()
    {
        Add("engines", "runtimes", "ios-arm64", "native", "libMono.Unix.a");

        RuntimeAssetPruner.RemoveNonWindows(_root);

        Assert.IsFalse(Directory.Exists(Path.Combine(_root, "engines", "runtimes")));
        Assert.IsTrue(Directory.Exists(Path.Combine(_root, "engines")));
    }

    [TestMethod]
    public void Removes_a_runtime_folder_that_nests_another_runtimes_folder()
    {
        var nested = Add("runtimes", "linux-x64", "native", "runtimes", "osx-arm64", "native", "libgit2.dylib");

        RuntimeAssetPruner.RemoveNonWindows(_root);

        Assert.IsFalse(File.Exists(nested));
        Assert.IsFalse(Directory.Exists(Path.Combine(_root, "runtimes")));
    }

    private string Add(params string[] parts)
    {
        var path = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Empty);
        return path;
    }
}
