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
    }
}
