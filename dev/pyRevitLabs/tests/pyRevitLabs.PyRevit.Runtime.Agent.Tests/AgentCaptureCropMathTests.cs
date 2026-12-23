using System.Globalization;

namespace PyRevitLabs.PyRevit.Runtime.Agent.Tests {
    /// <summary>
    /// Covers the crop-overflow test that decides whether a capture clips annotation, and the
    /// segment clip that trims grids and levels to a viewport crop.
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

        private static bool Crosses(double minX, double minY, double maxX, double maxY) =>
            AgentCapture.CrossesCropEdgeXY(minX, minY, maxX, maxY, 0, 0, 100, 200);

        [Theory]
        [InlineData(10, 10, 90, 190)]
        [InlineData(500, 500, 600, 600)]
        [InlineData(-50, 10, -10, 190)]
        [InlineData(-1e-5, 10, 50, 190)]
        [InlineData(10, 10, 100.00005, 190)]
        public void AnAnnotationInsideOrOutsideTheCropDoesNotCross(double minX, double minY, double maxX, double maxY) {
            Assert.False(Crosses(minX, minY, maxX, maxY));
        }

        [Theory]
        [InlineData(-10, 50, 50, 150)]
        [InlineData(50, 50, 110, 150)]
        [InlineData(50, 150, 60, 250)]
        [InlineData(50, -20, 60, 50)]
        [InlineData(-10, -10, 110, 210)]
        public void AnAnnotationPastAnEdgeOrEnclosingTheCropCrosses(double minX, double minY, double maxX, double maxY) {
            Assert.True(Crosses(minX, minY, maxX, maxY));
        }

        [Fact]
        public void ADegenerateCropNeverCrosses() {
            Assert.False(AgentCapture.CrossesCropEdgeXY(-1, -1, 1, 1, 0, 0, 0, 0));
        }

        [Theory]
        [InlineData(45, 1000)]
        [InlineData(10, 41)]
        [InlineData(0, 100)]
        [InlineData(100, 0)]
        [InlineData(0, 0)]
        public void ATallOrDegenerateCropIsTooNarrow(double width, double height) {
            Assert.NotNull(AgentCapture.DescribeTooNarrowViewport(width, height));
        }

        [Theory]
        [InlineData(10, 40)]
        [InlineData(1000, 45)]
        [InlineData(1600, 900)]
        public void AnAcceptableCropIsNotTooNarrow(double width, double height) {
            Assert.Null(AgentCapture.DescribeTooNarrowViewport(width, height));
        }

        [Fact]
        public void TheTooNarrowMessageNamesTheRatioAndTheLimit() {
            var message = AgentCapture.DescribeTooNarrowViewport(45, 1000);
            Assert.Contains("22.22 times taller than wide", message);
            Assert.Contains("(limit 4)", message);
            Assert.Contains("Activate the view and enlarge its window", message);
            Assert.Contains("mode 'export'", message);
            Assert.DoesNotContain("screen", message);
        }

        [Fact]
        public void TheRatioIsShownWithTwoDecimalsSoJustOverTheLimitDoesNotReadAsTheLimit() {
            Assert.Contains("4.01 times taller than wide", AgentCapture.DescribeTooNarrowViewport(253, 1014));
        }

        [Fact]
        public void TheTooNarrowMessageIsCultureInvariant() {
            var previous = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = new CultureInfo("es-ES");
            try {
                Assert.Contains("22.22 times", AgentCapture.DescribeTooNarrowViewport(45, 1000));
            }
            finally {
                CultureInfo.CurrentCulture = previous;
            }
        }

        [Theory]
        [InlineData(0, 100)]
        [InlineData(100, 0)]
        public void ADegenerateCropMessageSaysThereIsNoVisibleSize(double width, double height) {
            var message = AgentCapture.DescribeTooNarrowViewport(width, height);
            Assert.Contains("no visible width or height", message);
            Assert.DoesNotContain("times taller", message);
        }

        private static (bool Inside, double From, double To) Clip(double startX, double startY, double endX, double endY) {
            var inside = AgentCapture.ClipSegmentToCropXY(startX, startY, endX, endY, 0, 0, 100, 200, out var from, out var to);
            return (inside, from, to);
        }

        /// <summary>
        /// Grid E of pyrevitlabs/pyRevit#4416 runs well past both sides of the window it is seen
        /// through; only the part inside the crop may remain, so the export frames the crop.
        /// </summary>
        [Fact]
        [Trait("Purpose", "Regression")]
        public void ADatumRunningPastBothSidesIsTrimmedToTheCrop() {
            var (inside, from, to) = Clip(-100, 50, 300, 50);
            Assert.True(inside);
            Assert.Equal(0.25, from, 9);
            Assert.Equal(0.5, to, 9);
        }

        [Fact]
        public void ATrimKeepsTheSegmentDirection() {
            var (inside, from, to) = Clip(300, 50, -100, 50);
            Assert.True(inside);
            Assert.Equal(0.5, from, 9);
            Assert.Equal(0.75, to, 9);
        }

        [Fact]
        public void ADiagonalDatumIsTrimmedWhereItLeavesTheCrop() {
            var (inside, from, to) = Clip(-50, 0, 150, 400);
            Assert.True(inside);
            Assert.Equal(0.25, from, 9);
            Assert.Equal(0.5, to, 9);
        }

        [Fact]
        public void ADatumInsideTheCropIsKeptWhole() {
            var (inside, from, to) = Clip(10, 10, 90, 190);
            Assert.True(inside);
            Assert.Equal(0, from);
            Assert.Equal(1, to);
        }

        [Theory]
        [InlineData(-50, -10, 150, -10)]
        [InlineData(110, 0, 110, 200)]
        [InlineData(-100, 150, 50, 300)]
        [InlineData(-10, 10, 10, -10)]
        [InlineData(10, 10, 10, 10)]
        public void ADatumThatMissesOrOnlyTouchesTheCropIsNotTrimmed(double startX, double startY, double endX, double endY) {
            Assert.False(Clip(startX, startY, endX, endY).Inside);
        }

        [Fact]
        public void ADatumAlongACropEdgeIsInside() {
            var (inside, from, to) = Clip(-50, 0, 150, 0);
            Assert.True(inside);
            Assert.Equal(0.25, from, 9);
            Assert.Equal(0.75, to, 9);
        }

        [Fact]
        public void ADegenerateCropTrimsNothing() {
            Assert.False(AgentCapture.ClipSegmentToCropXY(-10, 0, 10, 0, 0, 0, 0, 10, out _, out _));
        }
    }
}
