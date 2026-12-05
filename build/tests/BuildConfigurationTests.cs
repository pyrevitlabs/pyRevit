using Build.Helpers;
using Build.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Build.Tests;

[TestClass]
[TestCategory("HostFree")]
[TestCategory("Unit")]
[DoNotParallelize]
public sealed class BuildConfigurationTests
{
    private const string EnvironmentVariable = "DOTNET_ENVIRONMENT";
    private const string ChannelVariable = "Build__Channel";

    private static string? ChannelFor(string environment, string? channel, params string[] args)
    {
        var originalEnvironment = Environment.GetEnvironmentVariable(EnvironmentVariable);
        var originalChannel = Environment.GetEnvironmentVariable(ChannelVariable);
        try
        {
            Environment.SetEnvironmentVariable(EnvironmentVariable, environment);
            Environment.SetEnvironmentVariable(ChannelVariable, channel);
            var configuration = BuildConfiguration
                .AddBuildSources(new ConfigurationBuilder(), args, AppContext.BaseDirectory)
                .Build();
            return configuration.GetSection("Build").Get<BuildOptions>()?.Channel;
        }
        finally
        {
            Environment.SetEnvironmentVariable(EnvironmentVariable, originalEnvironment);
            Environment.SetEnvironmentVariable(ChannelVariable, originalChannel);
        }
    }

    [TestMethod]
    public void Production_WithoutEnvironmentChannel_UsesAppSettingsProduction()
    {
        Assert.AreEqual("release", ChannelFor("Production", null));
    }

    [TestMethod]
    public void Production_EnvironmentChannelNone_OverridesAppSettingsProduction()
    {
        Assert.AreEqual("none", ChannelFor("Production", "none"));
    }

    [TestMethod]
    public void Production_EnvironmentChannelWip_OverridesAppSettingsProduction()
    {
        Assert.AreEqual("wip", ChannelFor("Production", "wip"));
    }

    [TestMethod]
    public void Production_CommandLineChannel_OverridesEnvironment()
    {
        Assert.AreEqual("release", ChannelFor("Production", "none", "--Build:Channel=release"));
    }
}
