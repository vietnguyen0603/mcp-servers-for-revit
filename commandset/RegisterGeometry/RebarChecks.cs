using System;
using System.Collections.Generic;

namespace RegisterGeometry
{
    public readonly struct RebarBounds
    {
        public RebarBounds(double minX, double minY, double minZ, double maxX, double maxY, double maxZ)
        {
            MinX = minX;
            MinY = minY;
            MinZ = minZ;
            MaxX = maxX;
            MaxY = maxY;
            MaxZ = maxZ;
        }

        public double MinX { get; }
        public double MinY { get; }
        public double MinZ { get; }
        public double MaxX { get; }
        public double MaxY { get; }
        public double MaxZ { get; }
    }

    public sealed class RebarCheckInput
    {
        public RebarCheckInput(RebarBounds? bounds, double lengthMm, int quantity)
        {
            Bounds = bounds;
            LengthMm = lengthMm;
            Quantity = quantity;
        }

        public RebarBounds? Bounds { get; }
        public double LengthMm { get; }
        public int Quantity { get; }
    }

    public static class RebarChecks
    {
        public const double BoundingBoxToleranceMm = 5.0;

        public static IReadOnlyList<string> VerifyHost(RebarBounds? hostBounds, IReadOnlyList<RebarCheckInput> bars, double toleranceMm = BoundingBoxToleranceMm)
        {
            if (bars == null) throw new ArgumentNullException(nameof(bars));
            if (toleranceMm < 0 || double.IsNaN(toleranceMm) || double.IsInfinity(toleranceMm))
                throw new ArgumentOutOfRangeException(nameof(toleranceMm));

            var issues = new List<string>();
            if (bars.Count == 0)
            {
                issues.Add("hostHasNoBars");
                return issues;
            }

            foreach (var bar in bars)
            {
                if (double.IsNaN(bar.LengthMm) || double.IsInfinity(bar.LengthMm) || bar.LengthMm <= 0)
                    issues.Add("invalidLength");
                if (bar.Quantity <= 0)
                    issues.Add("invalidQuantity");
                if (hostBounds.HasValue && bar.Bounds.HasValue && IsOutside(bar.Bounds.Value, hostBounds.Value, toleranceMm))
                    issues.Add("barOutsideHostBounds");
            }
            return issues;
        }

        public static bool IsOutside(RebarBounds bar, RebarBounds host, double toleranceMm = BoundingBoxToleranceMm)
        {
            return bar.MinX < host.MinX - toleranceMm || bar.MinY < host.MinY - toleranceMm || bar.MinZ < host.MinZ - toleranceMm ||
                   bar.MaxX > host.MaxX + toleranceMm || bar.MaxY > host.MaxY + toleranceMm || bar.MaxZ > host.MaxZ + toleranceMm;
        }
    }
}
