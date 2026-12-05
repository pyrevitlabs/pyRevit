using PyRevitLabs.PyRevit.Runtime;

namespace pyRevitLabs.PyRevit.Runtime.Tests;

[TestFixture]
[Category("HostFree")]
[Category("Unit")]
public class ScriptConsolePlacementTests {
    [Test]
    public void CentersOnAMonitorLeftOfThePrimaryOne() {
        var secondMonitor = new ScreenRect(-1920, 0, 0, 1040);

        var placed = ScriptConsolePlacement.CenterWithin(secondMonitor, 900, 600);

        Assert.That(
            (placed.Left, placed.Top, placed.Width, placed.Height),
            Is.EqualTo((-1410, 220, 900, 600)));
    }

    [Test]
    public void ShrinksAWindowLargerThanTheWorkArea() {
        var smallScaledMonitor = new ScreenRect(3440, 0, 5360, 1040);

        var placed = ScriptConsolePlacement.CenterWithin(smallScaledMonitor, 2000, 1200);

        Assert.That(
            (placed.Left, placed.Top, placed.Width, placed.Height),
            Is.EqualTo((3440, 0, 1920, 1040)));
    }
}
