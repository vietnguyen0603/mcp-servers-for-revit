using System.Collections.Generic;
using RevitMCPCommandSet.Models.DataExtraction.Register;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.DataExtraction.Register
{
    /// <summary>
    ///     Scales all model-space length fields in register DTOs from mm to the
    ///     active wire unit. Called once per response after all mm-based
    ///     computation (including RegisterGeometry tolerances) has finished.
    ///     In mm mode this is a no-op; in ft mode every length field is divided
    ///     by 304.8. JSON property names retain their "Mm" suffix — consumers
    ///     must check the envelope "units" field to interpret values.
    /// </summary>
    internal static class RegisterRecordScaler
    {
        internal static void ScaleBeamRecords(IList<BeamRecord> records, WireUnits units)
        {
            if (!units.IsImperial || records == null) return;
            foreach (var r in records)
                ScaleBeamRecord(r, units);
        }

        internal static void ScaleGridRecords(IList<GridRecord> records, WireUnits units)
        {
            if (!units.IsImperial || records == null) return;
            foreach (var r in records)
                ScaleGridRecord(r, units);
        }

        private static void ScaleGridRecord(GridRecord r, WireUnits u)
        {
            if (r == null) return;
            ScalePlanPoint(r.StartPointMm, u);
            ScalePlanPoint(r.EndPointMm, u);
            if (r.CoordinateMm.HasValue) r.CoordinateMm = u.ScaleFromMm(r.CoordinateMm.Value);
            if (r.SpacingMm.HasValue) r.SpacingMm = u.ScaleFromMm(r.SpacingMm.Value);
            if (r.ArcGeometry != null)
            {
                ScalePlanPoint(r.ArcGeometry.CenterMm, u);
                r.ArcGeometry.RadiusMm = u.ScaleFromMm(r.ArcGeometry.RadiusMm);
            }
        }

        internal static void ScaleColumnWallRecords(IList<ColumnWallRecord> records, WireUnits units)
        {
            if (!units.IsImperial || records == null) return;
            foreach (var r in records)
                ScaleColumnWallRecord(r, units);
        }

        private static void ScaleBeamRecord(BeamRecord r, WireUnits u)
        {
            if (r == null) return;
            r.WidthMm = u.ScaleFromMm(r.WidthMm);
            r.DepthMm = u.ScaleFromMm(r.DepthMm);
            r.LevelOffsetMm = u.ScaleFromMm(r.LevelOffsetMm);
            r.CenterlineLengthMm = u.ScaleFromMm(r.CenterlineLengthMm);
            r.ProjectedLengthMm = u.ScaleFromMm(r.ProjectedLengthMm);
            if (r.ClearSpanMm.HasValue)
                r.ClearSpanMm = u.ScaleFromMm(r.ClearSpanMm.Value);

            ScalePlanPoint(r.StartPointMm, u);
            ScalePlanPoint(r.EndPointMm, u);
            ScaleLocationCurve(r.LocationCurve, u);
            ScaleSupportRecord(r.SupportStart, u);
            ScaleSupportRecord(r.SupportEnd, u);
        }

        private static void ScaleLocationCurve(BeamLocationCurveDto c, WireUnits u)
        {
            if (c == null) return;
            ScalePlanPoint(c.StartMm, u);
            ScalePlanPoint(c.EndMm, u);
            c.StartZElevationMm = u.ScaleFromMm(c.StartZElevationMm);
            c.EndZElevationMm = u.ScaleFromMm(c.EndZElevationMm);
        }

        private static void ScaleSupportRecord(BeamSupportRecord s, WireUnits u)
        {
            if (s == null) return;
            if (s.ContactStationMm.HasValue)
                s.ContactStationMm = u.ScaleFromMm(s.ContactStationMm.Value);
            ScalePlanPoint(s.ContactPointMm, u);
            if (s.RankingEvidence != null)
            {
                s.RankingEvidence.SearchRadiusMm = u.ScaleFromMm(s.RankingEvidence.SearchRadiusMm);
                if (s.RankingEvidence.TopCandidates != null)
                {
                    foreach (var c in s.RankingEvidence.TopCandidates)
                    {
                        c.DistanceMm = u.ScaleFromMm(c.DistanceMm);
                        // TotalScore is dimensionless — not scaled
                    }
                }
            }
        }

        private static void ScaleColumnWallRecord(ColumnWallRecord r, WireUnits u)
        {
            if (r == null) return;
            r.BaseOffsetMm = u.ScaleFromMm(r.BaseOffsetMm);
            r.TopOffsetMm = u.ScaleFromMm(r.TopOffsetMm);
            r.DxMm = u.ScaleFromMm(r.DxMm);
            r.DyMm = u.ScaleFromMm(r.DyMm);
            if (r.OffsetLeftMm.HasValue) r.OffsetLeftMm = u.ScaleFromMm(r.OffsetLeftMm.Value);
            if (r.OffsetBottomMm.HasValue) r.OffsetBottomMm = u.ScaleFromMm(r.OffsetBottomMm.Value);
            ScalePlanPoint(r.CentrePointMm, u);
            ScaleBoundingBox2D(r.ExtentsMm, u);
            ScaleGridReference(r.NearestGridX, u);
            ScaleGridReference(r.NearestGridY, u);
        }

        private static void ScaleBoundingBox2D(BoundingBox2D b, WireUnits u)
        {
            if (b == null) return;
            ScalePlanPoint(b.MinMm, u);
            ScalePlanPoint(b.MaxMm, u);
        }

        private static void ScaleGridReference(GridReference g, WireUnits u)
        {
            if (g == null) return;
            g.SignedOffsetMm = u.ScaleFromMm(g.SignedOffsetMm);
            g.DistanceMm = u.ScaleFromMm(g.DistanceMm);
        }

        private static void ScalePlanPoint(PlanPoint2D p, WireUnits u)
        {
            if (p == null) return;
            p.X = u.ScaleFromMm(p.X);
            p.Y = u.ScaleFromMm(p.Y);
        }
    }
}
