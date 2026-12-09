using System;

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

        private const double MaxViewportAspect = 4;

        /// <summary>
        /// Explains why a viewport crop of this size can't be exported, or returns null when it can.
        /// Export fixes the image width, so a crop more than <c>4</c> times taller than wide (or
        /// with no width or height) would give a very tall, blank image instead of an error.
        /// </summary>
        internal static string DescribeTooNarrowViewport(double width, double height) {
            if (width > 0 && height > 0 && height / width <= MaxViewportAspect)
                return null;
            var ratio = width > 0 ? $"{height / width:0.0}" : "unbounded";
            return $"The view window is too narrow to capture: its visible region is {width:0.##} x {height:0.##} ft "
                + $"(height/width {ratio}, the limit is {MaxViewportAspect}). Enlarge the view window, "
                + "or use mode 'export' or 'screen'.";
        }
    }
}
