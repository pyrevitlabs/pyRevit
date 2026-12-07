using Microsoft.Extensions.Configuration;

namespace Build.Helpers;

/// <summary>
/// Layers the build configuration sources in a fixed precedence order.
/// </summary>
public static class BuildConfiguration
{
    /// <summary>
    /// Adds <c>appsettings.json</c>, <c>appsettings.{DOTNET_ENVIRONMENT}.json</c>, environment variables,
    /// then the command line.
    /// </summary>
    /// <param name="builder">Configuration builder to extend.</param>
    /// <param name="args">Command-line arguments.</param>
    /// <param name="basePath">Directory holding the appsettings files; the builder default when null.</param>
    /// <returns>The same <paramref name="builder"/>.</returns>
    /// <remarks>
    /// Important: <c>DOTNET_ENVIRONMENT</c> is resolved from environment variables and the command line
    /// (command line wins) to choose the environment file. Environment variables such as
    /// <c>Build__Channel</c> and the command line are added after that file so they override
    /// <c>appsettings.Production.json</c>.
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
        var environment = new ConfigurationBuilder().AddEnvironmentVariables().AddCommandLine(args).Build()["DOTNET_ENVIRONMENT"]
            ?? "Development";
        builder.AddJsonFile($"appsettings.{environment}.json", optional: true, reloadOnChange: false);
        builder.AddEnvironmentVariables();
        builder.AddCommandLine(args);
        return builder;
    }
}
