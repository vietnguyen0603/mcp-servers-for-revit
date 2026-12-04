using System;
using Autodesk.Revit.DB;
using RegisterGeometry;
using RevitMCPCommandSet.Services.DataExtraction.Register;
using GSegment = RegisterGeometry.Segment;

namespace RevitMCPCommandSet.Services.DataExtraction.ColumnWallExtraction
{
    /// <summary>
    ///     Converts a Revit <see cref="Wall"/> into the pure
    ///     <see cref="WallLeg"/> representation consumed by the geometry
    ///     layer. Stacked walls are flattened into a single leg because the
    ///     configured <see cref="ColumnWallRegisterExtractionOptions.MergeStackedWalls"/>
    ///     is reserved for a future phase; the current default behaviour
    ///     already collapses a stacked wall into one leg per Revit element.
    /// </summary>
    internal static class WallGeometryProbe
    {
        /// <summary>
        ///     Probe a wall and return its centreline + thickness. Throws
        ///     <see cref="InvalidOperationException"/> when the wall has no
        ///     location line (e.g. in-place mass walls or curtain walls
        ///     whose base is non-linear).
        /// </summary>
        /// <param name="linkTransform">
        ///     For linked walls, the <see cref="RevitLinkInstance.GetTotalTransform"/>
        ///     that maps link-document coordinates to host-project coordinates.
        ///     Pass null for host-document walls.
        /// </param>
        public static WallLeg ExtractLeg(Wall wall, double snapMm, Transform linkTransform = null)
        {
            if (wall == null) throw new ArgumentNullException(nameof(wall));
            var location = wall.Location as LocationCurve;
            if (location == null || location.Curve == null)
            {
                throw new InvalidOperationException("wall_has_no_location_curve");
            }

            var centreline = ConvertCurveToSegment(location.Curve, snapMm, linkTransform);
            double thicknessMm = ReadThicknessMm(wall);
            var mark = wall.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() ?? string.Empty;

            return new WallLeg(
                uniqueId: wall.UniqueId,
                mark: mark,
                centreline: centreline,
                thicknessMm: thicknessMm,
                shape: WallShape.Unknown);
        }

        private static GSegment ConvertCurveToSegment(Curve curve, double snapMm, Transform linkTransform = null)
        {
            switch (curve)
            {
                case Line line:
                {
                    var (sx, sy, _) = RegisterUnitConverter.ToPlanMmWithLink(line.GetEndPoint(0), linkTransform);
                    var (ex, ey, _) = RegisterUnitConverter.ToPlanMmWithLink(line.GetEndPoint(1), linkTransform);
                    return new GSegment(new Point2(sx, sy), new Point2(ex, ey));
                }
                case Arc arc:
                {
                    var (sx, sy, _) = RegisterUnitConverter.ToPlanMmWithLink(arc.GetEndPoint(0), linkTransform);
                    var (ex, ey, _) = RegisterUnitConverter.ToPlanMmWithLink(arc.GetEndPoint(1), linkTransform);
                    return new GSegment(new Point2(sx, sy), new Point2(ex, ey));
                }
                default:
                {
                    var (sx, sy, _) = RegisterUnitConverter.ToPlanMmWithLink(curve.GetEndPoint(0), linkTransform);
                    var (ex, ey, _) = RegisterUnitConverter.ToPlanMmWithLink(curve.GetEndPoint(1), linkTransform);
                    return new GSegment(new Point2(sx, sy), new Point2(ex, ey));
                }
            }
        }

        private static double ReadThicknessMm(Wall wall)
        {
            try
            {
                var widthParam = wall.get_Parameter(BuiltInParameter.WALL_ATTR_WIDTH_PARAM);
                if (widthParam != null && widthParam.StorageType == StorageType.Double)
                {
                    return RegisterUnitConverter.MmFromFeet(widthParam.AsDouble());
                }
            }
            catch (InvalidOperationException)
            {
                // Some wall types don't expose a width parameter; fall
                // back to the type's compound structure.
            }

            try
            {
                var typeWidthParam = wall.WallType?.get_Parameter(BuiltInParameter.WALL_ATTR_WIDTH_PARAM);
                if (typeWidthParam != null && typeWidthParam.StorageType == StorageType.Double)
                {
                    return RegisterUnitConverter.MmFromFeet(typeWidthParam.AsDouble());
                }
            }
            catch (InvalidOperationException)
            {
                // Wall type lookup failed; the builder will treat the leg
                // as having zero thickness, which surfaces as a tiny
                // bounds in plan and triggers a warning downstream.
            }

            return 0.0;
        }
    }
}
