using pyRevitLabs.Common;

namespace pyRevitCLI.Tests;

[Trait("Environment", "HostFree")]
[Trait("Level", "Unit")]
public class CliErrorReportingTests {
    [Fact]
    public void AnErrorShowsTheReasonItWraps() {
        var error = new PyRevitException("Failed seeding config file.",
            new InvalidDataException("The config to seed from \"user.ini\" can't be read or parsed."));

        var text = PyRevitCLIErrors.DescribeException(error, debug: false);

        Assert.Contains("Failed seeding config file.", text);
        Assert.Contains("user.ini", text);
        Assert.Contains("--debug", text);
    }

    [Fact]
    public void AReasonAlreadyQuotedByTheMessageAboveItIsNotRepeated() {
        var parse = new FormatException("Couldn't parse line 2");
        var error = new PyRevitException("Failed seeding config file.",
            new InvalidDataException("user.ini can't be parsed (Couldn't parse line 2). Fix it.", parse));

        var text = PyRevitCLIErrors.DescribeException(error, debug: false);

        Assert.Equal(1, text.Split("Couldn't parse line 2").Length - 1);
    }

    [Fact]
    public void ADebugErrorShowsTheReasonAndItsStack() {
        Exception error;
        try {
            throw new PyRevitException("Failed seeding config file.", new InvalidDataException("inner reason"));
        }
        catch (Exception thrown) {
            error = thrown;
        }

        var text = PyRevitCLIErrors.DescribeException(error, debug: true);

        Assert.Contains("inner reason", text);
        Assert.Contains(nameof(ADebugErrorShowsTheReasonAndItsStack), text);
    }

    [Theory]
    [InlineData("agent", "unlock")]
    [InlineData("agent", "lock")]
    public void AnIncompleteAgentCommandShowsTheAgentUsage(string optionPath, string optionValue) {
        var text = PyRevitCLIErrors.InvalidOptionPathMessage(optionPath, optionValue);

        Assert.Contains($"configs {optionPath} {optionValue}", text);
        Assert.Contains("pyrevit configs agent unlock (enabled", text);
    }

    [Fact]
    public void AnUnknownOptionPathStillExplainsTheSectionOptionForm() {
        var text = PyRevitCLIErrors.InvalidOptionPathMessage("nosuchthing", null);

        Assert.Contains("section:option", text);
        Assert.Contains("nosuchthing", text);
    }
}
