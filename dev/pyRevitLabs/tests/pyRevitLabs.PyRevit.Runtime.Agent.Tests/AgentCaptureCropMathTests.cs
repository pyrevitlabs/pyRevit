namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    /// <summary>
    /// Covers the crop-overflow test that decides whether a capture clips annotation.
    /// </summary>
    [Trait("Environment", "HostFree")]
    [Trait("Level", "Unit")]
    public sealed class AgentCaptureCropMathTests {
        private const double Tolerance = 1e-3;

        private static bool Outside(double minX, double maxX, double minY, double maxY) =>
            AgentCapture.IsOutsideCropXY(minX, maxX, minY, maxY, 0, 100, 0, 200, Tolerance);

        [Fact]
        public void ABoxInsideTheCropIsNotOutside() {
            Assert.False(Outside(10, 90, 10, 190));
        }

        [Fact]
        public void ABoxOnTheCropBoundaryIsNotOutside() {
            Assert.False(Outside(0, 100, 0, 200));
        }

        [Fact]
        public void ABoxOverflowingWithinTheMarginIsNotOutside() {
            Assert.False(Outside(-4.9, 104.9, -9.9, 209.9));
        }

        [Theory]
        [InlineData(-5.1, 50, 50, 150)]
        [InlineData(50, 105.1, 50, 150)]
        [InlineData(50, 60, -10.1, 150)]
        [InlineData(50, 60, 50, 210.1)]
        public void ABoxOverflowingBeyondTheMarginOnAnySideIsOutside(double minX, double maxX, double minY, double maxY) {
            Assert.True(Outside(minX, maxX, minY, maxY));
        }

        [Fact]
        public void ADegenerateCropFallsBackToTheAbsoluteTolerance() {
            Assert.False(AgentCapture.IsOutsideCropXY(0, 0.0005, 0, 0.0005, 0, 0, 0, 0, Tolerance));
            Assert.True(AgentCapture.IsOutsideCropXY(0, 1, 0, 0, 0, 0, 0, 0, Tolerance));
        }
    }
}
