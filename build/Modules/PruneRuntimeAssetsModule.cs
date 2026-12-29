using Build.Helpers;
using ModularPipelines.Attributes;
using ModularPipelines.Context;
using ModularPipelines.Modules;

namespace Build.Modules;

/// <summary>
/// Leaves only Windows native binaries in <c>bin/</c>, which the installers copy whole.
/// </summary>
/// <remarks>
/// Invariant: runs after every module that publishes NuGet runtime assets into <c>bin/</c>, and before
/// <see cref="BinCompleteModule"/>.
/// </remarks>
[DependsOn<BuildRunnersModule>]
[DependsOn<BuildShellModule>]
[DependsOn<StageBinAssetsModule>]
public sealed class PruneRuntimeAssetsModule : Module
{
    protected override Task ExecuteModuleAsync(IModuleContext context, CancellationToken cancellationToken)
    {
        var removed = RuntimeAssetPruner.RemoveNonWindows(PyRevitPaths.BinPath);
        context.Summary.KeyValue("Artifacts", "PrunedRuntimeFolders", removed.Count.ToString());
        return Task.CompletedTask;
    }
}
