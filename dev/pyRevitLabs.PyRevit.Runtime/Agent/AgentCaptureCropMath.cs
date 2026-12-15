using System;
using System.Globalization;

namespace PyRevitLabs.PyRevit.Runtime.Agent {
    internal static partial class AgentCapture {
        private const double CropOverflowMarginRatio = 0.05;

        /// <summary>
        /// Whether a rectangle sticks out of the crop rectangle by more than the tolerance on an
        /// axis, which is the larger of the absolute tolerance and 5% of the crop size on that axis.
        /// </summary>
        internal static bool IsOutsideCropXY(double minX, double maxX, double minY, double maxY,
            double cropMinX, double cropMaxX, double cropMinY, double cropMaxY, double tolerance) {
            var tolX = Math.Max(tolerance, (cropMaxX - cropMinX) * CropOverflowMarginRatio);
            var tolY = Math.Max(tolerance, (cropMaxY - cropMinY) * CropOverflowMarginRatio);
            return minX < cropMinX - tolX || maxX > cropMaxX + tolX
                || minY < cropMinY - tolY || maxY > cropMaxY + tolY;
        }

        private const double CropEdgeTolerance = 1e-4;
        private const double MaxViewportAspect = 4;

        /// <summary>
        /// Whether an element rectangle overlaps the crop rectangle yet extends past at least one
        /// of its edges by more than a small numeric tolerance; such an annotation is hidden by
        /// Revit when annotation crop is active. Degenerate rectangles never cross.
        /// </summary>
        internal static bool CrossesCropEdgeXY(double elemMinX, double elemMinY, double elemMaxX, double elemMaxY,
            double cropMinX, double cropMinY, double cropMaxX, double cropMaxY) {
            if (cropMaxX <= cropMinX || cropMaxY <= cropMinY || elemMaxX <= elemMinX || elemMaxY <= elemMinY)
                return false;
            var overlaps = elemMaxX > cropMinX && elemMinX < cropMaxX && elemMaxY > cropMinY && elemMinY < cropMaxY;
            if (!overlaps)
                return false;
            return elemMinX < cropMinX - CropEdgeTolerance || elemMaxX > cropMaxX + CropEdgeTolerance
                || elemMinY < cropMinY - CropEdgeTolerance || elemMaxY > cropMaxY + CropEdgeTolerance;
        }

        /// <summary>
        /// Explains why a viewport crop of this size can't be exported, or returns null when it can.
        /// Export fixes the image width, so a crop more than <c>4</c> times taller than wide (or
        /// with no width or height) makes the export slow, blocking Revit, and gives an unusably tall strip.
        /// </summary>
        internal static string DescribeTooNarrowViewport(double width, double height) {
            if (width > 0 && height > 0 && height / width <= MaxViewportAspect)
                return null;
            if (width <= 0 || height <= 0)
                return "The view window has no visible width or height to capture. Activate the view and enlarge its window, "
                    + "or use mode 'export'.";
            var ratio = (height / width).ToString("0.00", CultureInfo.InvariantCulture);
            return $"The view window is too narrow to capture: its visible region is {ratio} times taller than wide "
                + $"(limit {MaxViewportAspect.ToString(CultureInfo.InvariantCulture)}). Activate the view and enlarge its window, "
                + "or use mode 'export'.";
        }
    }
}
