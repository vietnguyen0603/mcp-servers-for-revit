using System;
using System.Collections.Generic;
using System.Linq;

namespace RegisterGeometry
{
    public static class SplitFractionCalculator
    {
        public static double FromStation(double stationMm, double lengthMm)
        {
            if (lengthMm <= 0 || double.IsNaN(lengthMm) || double.IsInfinity(lengthMm)) return double.NaN;
            return stationMm / lengthMm;
        }

        public static double FromProjectedPoint(double startX, double startY, double startZ, double endX, double endY, double endZ,
            double pointX, double pointY, double pointZ)
        {
            var dx = endX - startX;
            var dy = endY - startY;
            var dz = endZ - startZ;
            var denominator = dx * dx + dy * dy + dz * dz;
            if (denominator <= 1e-12) return double.NaN;
            return ((pointX - startX) * dx + (pointY - startY) * dy + (pointZ - startZ) * dz) / denominator;
        }

        public static IReadOnlyList<double> InteriorFractions(IEnumerable<double> stationsMm, double lengthMm, double marginMm)
        {
            if (stationsMm == null || lengthMm <= 0) return Array.Empty<double>();
            return stationsMm.Select(station => FromStation(station, lengthMm))
                .Where(fraction => !double.IsNaN(fraction) && fraction > marginMm / lengthMm && fraction < 1.0 - marginMm / lengthMm)
                .Distinct(new FractionComparer())
                .OrderBy(fraction => fraction)
                .ToList();
        }

        private sealed class FractionComparer : IEqualityComparer<double>
        {
            public bool Equals(double x, double y) => Math.Abs(x - y) < 1e-6;
            public int GetHashCode(double value) => 0;
        }
    }
}
