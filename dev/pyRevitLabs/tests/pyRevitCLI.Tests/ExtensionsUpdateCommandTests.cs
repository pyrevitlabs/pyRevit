using DocoptNet;
using pyRevitLabs.Common;

namespace pyRevitCLI.Tests;

/// <summary>
///     Covers the command line of <c>pyrevit extensions update</c>, including <c>--check</c>, and the line
///     it prints for each extension.
/// </summary>
[Trait("Environment", "HostFree")]
[Trait("Level", "Unit")]
public class ExtensionsUpdateCommandTests {
    private static IDictionary<string, ValueObject> Parse(params string[] argv) {
        var usage = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "UsagePatterns.txt"));
        return new Docopt().Apply(usage, argv, help: false, exit: false);
    }

    [Fact]
    public void UpdateWithoutCheckIsNotInCheckMode() {
        Assert.False(Parse("extensions", "update", "pyApex")["--check"].IsTrue);
    }

    [Fact]
    public void CheckOnANamedExtensionIsParsed() {
        var arguments = Parse("extensions", "update", "pyApex", "--check");

        Assert.True(arguments["--check"].IsTrue);
        Assert.Equal("pyApex", arguments["<extension_name>"].Value);
    }

    [Fact]
    public void CheckOnAllExtensionsIsParsed() {
        var arguments = Parse("extensions", "update", "--all", "--check");

        Assert.True(arguments["--check"].IsTrue);
        Assert.True(arguments["--all"].IsTrue);
    }

    [Fact]
    public void CheckTakesCredentials() {
        var arguments = Parse("extensions", "update", "pyApex", "--check", "--token=abc");

        Assert.True(arguments["--check"].IsTrue);
        Assert.Equal("abc", arguments["--token"].Value);
    }

    [Fact]
    public void CheckIsRejectedOutsideExtensionsUpdate() {
        Assert.ThrowsAny<DocoptBaseException>(() => Parse("clones", "update", "--all", "--check"));
    }

    [Theory]
    [InlineData(3, 0, "pyApex: 3 commits behind origin/main")]
    [InlineData(1, 0, "pyApex: 1 commit behind origin/main")]
    [InlineData(2, 1, "pyApex: 2 commits behind origin/main (1 local commit ahead)")]
    [InlineData(0, 0, "pyApex: up to date with origin/main")]
    [InlineData(0, 2, "pyApex: up to date with origin/main (2 local commits ahead)")]
    public void DescribeNamesTheCountsAndTheTrackedBranch(int behind, int ahead, string expected) {
        var result = new UpdateCheckResult("main", "origin/main", behind, ahead);

        Assert.Equal(expected, PyRevitCLIUpdateCheck.Describe("pyApex", result));
    }

    /// <summary>A clone can be ahead of its remote branch because commits were removed from there.</summary>
    [Theory]
    [InlineData(0, 1, "pyApex: 1 commit removed from origin/main")]
    [InlineData(0, 2, "pyApex: 2 commits removed from origin/main")]
    [InlineData(3, 2, "pyApex: 3 commits behind origin/main (2 local commits ahead)")]
    public void DescribeTellsRemovedCommitsFromLocalOnes(int behind, int ahead, string expected) {
        var result = new UpdateCheckResult("main", "origin/main", behind, ahead, wasRewritten: true);

        Assert.Equal(expected, PyRevitCLIUpdateCheck.Describe("pyApex", result));
    }
}
