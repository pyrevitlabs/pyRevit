using Microsoft.Extensions.Configuration;

namespace Build.Helpers;

/// <summary>
/// Layers the build configuration sources in a fixed precedence order.
/// </summary>
public static class BuildConfiguration
{
    /// <summary>
    /// Adds <c>appsettings.json</c>, environment variables, <c>appsettings.{DOTNET_ENVIRONMENT}.json</c>,
    /// environment variables again, then the command line.
    /// </summary>
    /// <param name="builder">Configuration builder to extend.</param>
    /// <param name="args">Command-line arguments.</param>
    /// <param name="basePath">Directory holding the appsettings files; the builder default when null.</param>
    /// <returns>The same <paramref name="builder"/>.</returns>
    /// <remarks>
    /// Important: environment variables are added twice on purpose. The first pass reads
    /// <c>DOTNET_ENVIRONMENT</c> to choose the environment file; the second keeps variables such as
    /// <c>Build__Channel</c> above that file so CI can override <c>appsettings.Production.json</c>.
    /// </remarks>
    public static IConfigurationBuilder AddBuildSources(
        IConfigurationBuilder builder,
        string[] args,
        string? basePath = null)
    {
        if (basePath is not null)
        {
            builder.SetBasePath(basePath);
        }

        builder.AddJsonFile("appsettings.json", optional: false, reloadOnChange: false);
        builder.AddEnvironmentVariables();
        var environment = ((IConfiguration)new ConfigurationBuilder().AddEnvironmentVariables().Build())["DOTNET_ENVIRONMENT"]
            ?? "Development";
        builder.AddJsonFile($"appsettings.{environment}.json", optional: true, reloadOnChange: false);
        builder.AddEnvironmentVariables();
        builder.AddCommandLine(args);
        return builder;
    }
}
