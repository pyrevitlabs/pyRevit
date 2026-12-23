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

        /// <summary>
        /// The part of the segment from (<paramref name="startX"/>, <paramref name="startY"/>) to
        /// (<paramref name="endX"/>, <paramref name="endY"/>) that lies inside the crop rectangle,
        /// as fractions of the segment from its start: <c>0 &lt;= <paramref name="from"/> &lt;
        /// <paramref name="to"/> &lt;= 1</c>.
        /// </summary>
        /// <returns>
        /// False when the segment misses the rectangle or only touches it at one point, or when
        /// the rectangle or the segment is degenerate.
        /// </returns>
        internal static bool ClipSegmentToCropXY(double startX, double startY, double endX, double endY,
            double cropMinX, double cropMinY, double cropMaxX, double cropMaxY, out double from, out double to) {
            from = 0;
            to = 1;
            if (cropMaxX <= cropMinX || cropMaxY <= cropMinY || (startX == endX && startY == endY))
                return false;
            return ClipAxis(endX - startX, startX, cropMinX, cropMaxX, ref from, ref to)
                && ClipAxis(endY - startY, startY, cropMinY, cropMaxY, ref from, ref to)
                && from < to;
        }

        private static bool ClipAxis(double delta, double start, double min, double max, ref double from, ref double to) {
            if (delta == 0)
                return start >= min && start <= max;
            var atMin = (min - start) / delta;
            var atMax = (max - start) / delta;
            from = Math.Max(from, Math.Min(atMin, atMax));
            to = Math.Min(to, Math.Max(atMin, atMax));
            return from < to;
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
