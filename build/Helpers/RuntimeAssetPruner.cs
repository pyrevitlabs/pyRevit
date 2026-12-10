namespace Build.Helpers;

/// <summary>
/// Removes the native binaries NuGet packages ship for platforms pyRevit does not run on.
/// </summary>
public static class RuntimeAssetPruner
{
    /// <summary>
    /// Deletes every <c>runtimes/&lt;rid&gt;</c> folder below <paramref name="root"/> whose runtime identifier is
    /// neither a Windows one nor <c>any</c>, then each <c>runtimes</c> folder this leaves empty.
    /// </summary>
    /// <returns>The deleted runtime folders, relative to <paramref name="root"/>.</returns>
    public static IReadOnlyList<string> RemoveNonWindows(string root)
    {
        var removed = new List<string>();
        foreach (var runtimes in Directory.GetDirectories(root, "runtimes", SearchOption.AllDirectories).Where(Directory.Exists))
        {
            foreach (var runtime in Directory.GetDirectories(runtimes).Where(IsForeign))
            {
                Directory.Delete(runtime, recursive: true);
                removed.Add(Path.GetRelativePath(root, runtime));
            }

            if (!Directory.EnumerateFileSystemEntries(runtimes).Any())
            {
                Directory.Delete(runtimes);
            }
        }

        return removed;
    }

    private static bool IsForeign(string runtimeFolder)
    {
        var rid = Path.GetFileName(runtimeFolder);
        return !rid.StartsWith("win", StringComparison.OrdinalIgnoreCase)
            && !rid.Equals("any", StringComparison.OrdinalIgnoreCase);
    }
}
