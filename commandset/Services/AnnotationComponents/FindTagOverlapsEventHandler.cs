using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RegisterGeometry;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Utils;
using Segment2 = RegisterGeometry.Segment;

namespace RevitMCPCommandSet.Services.AnnotationComponents
{
    /// <summary>
    ///     Reports annotations whose view-plane extents overlap, optionally
    ///     also against model elements. Extents are the elements' bounding
    ///     boxes projected onto the view plane; overlap areas are reported in
    ///     paper square millimetres. Read-only: no transaction is opened.
    /// </summary>
    public class FindTagOverlapsEventHandler : JsonParameterEventHandler
    {
        private const int DefaultMaxPairs = 500;
        private const double DefaultMaxLeaderLengthMm = 75;
        private const double DefaultLeaderEndToleranceMm = 1.5;

        public override string GetName() => "Find Tag Overlaps";

        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters)
        {
            var doc = uiDoc.Document;
            var view = DocumentationUtils.GetElement<View>(doc, DocumentationUtils.ReadId(parameters, "viewId"))
                       ?? uiDoc.ActiveView;
            if (view.IsTemplate || view is ViewSchedule || view is View3D && !((View3D)view).IsLocked)
                return Fail($"View '{view.Name}' does not support annotation overlap checks.");

            var scale = Math.Max(1, view.Scale);
            var paperMmPerFoot = DocumentationUtils.MmPerFoot / scale;
            var toleranceFeet = Math.Max(0, parameters.Value<double?>("toleranceMm") ?? 0) / paperMmPerFoot;
            var maxPairs = Math.Max(1, Math.Min(parameters.Value<int?>("maxPairs") ?? DefaultMaxPairs, 10000));

            var annotations = CollectAnnotations(doc, view, parameters["categories"]?.ToObject<List<string>>())
                .Select(e => Extent.OfAnnotation(e, view, toleranceFeet / 2))
                .Where(x => x != null)
                .ToList();

            var models = new List<Extent>();
            if (parameters.Value<bool?>("includeModelElements") == true)
            {
                var modelCategories = parameters["modelCategories"]?.ToObject<List<string>>() ?? new List<string>();
                if (modelCategories.Count == 0)
                    return Fail("'modelCategories' is required when includeModelElements is true.");
                foreach (var name in modelCategories)
                {
                    var category = DocumentationUtils.ResolveCategory(doc, name)
                                   ?? throw new ArgumentException($"Category '{name}' not found.");
                    models.AddRange(new FilteredElementCollector(doc, view.Id)
                        .OfCategoryId(category.Id)
                        .WhereElementIsNotElementType()
                        .ToElements()
                        .Select(e => Extent.Of(e, view, toleranceFeet / 2))
                        .Where(x => x != null));
                }
            }

            var pairs = new List<(Extent a, Extent b, double area)>();
            Sweep(annotations, annotations, true, pairs);
            if (models.Count > 0)
                Sweep(annotations, models, false, pairs);

            var ordered = pairs
                .OrderByDescending(p => p.area)
                .ThenBy(p => p.a.Id)
                .ThenBy(p => p.b.Id)
                .ToList();

            var checkLeaders = parameters.Value<bool?>("checkLeaders") ?? true;
            var leaders = new List<LeaderPath>();
            var uncheckedLeaders = new List<object>();
            var unreadableTargets = new List<object>();
            var leaderCount = 0;
            var leaderIssues = new List<LeaderIssue>();
            if (checkLeaders)
            {
                var owners = CollectLeaderOwners(doc, view);
                leaders.AddRange(CollectNativeLeaders(doc, view, owners, uncheckedLeaders, ref leaderCount));
                var textBoxes = CollectTextBoxes(doc, view, owners);
                var detailLines = CollectDetailLines(doc, view);
                var inferred = LeaderAnalysis.BuildDetailLineLeaders(detailLines,
                    textBoxes.Where(x => x.IsTextNote).ToList(),
                    0.5 / paperMmPerFoot, 2 / paperMmPerFoot);
                leaders.AddRange(inferred);
                leaderCount += inferred.Count;
                var dimensions = CollectDimensionLines(doc, view);
                leaderIssues.AddRange(LeaderAnalysis.Detect(leaders, textBoxes, dimensions,
                    CollectSupports(doc, view, leaders, detailLines, dimensions,
                        (parameters.Value<double?>("leaderEndToleranceMm") ?? DefaultLeaderEndToleranceMm) / paperMmPerFoot,
                        unreadableTargets),
                    Math.Max(0, parameters.Value<double?>("maxLeaderLengthMm") ?? DefaultMaxLeaderLengthMm) / paperMmPerFoot,
                    Math.Max(0, parameters.Value<double?>("leaderEndToleranceMm") ?? DefaultLeaderEndToleranceMm) / paperMmPerFoot,
                    0.05 / paperMmPerFoot, 1 / paperMmPerFoot));
            }

            var units = WireUnits.Resolve(doc);
            object Point(Point2 point) => units.Point(ViewPoint(view, point));
            var returnedLeaderIssues = leaderIssues.Take(maxPairs).Select(issue => new
            {
                kind = issue.Kind,
                source = issue.Leader.Source,
                elementIds = issue.Leader.ElementIds.Concat(new[] { issue.Leader.OwnerId })
                    .Concat(issue.OtherElementId.HasValue ? new[] { issue.OtherElementId.Value } : Array.Empty<long>())
                    .Distinct().OrderBy(x => x).ToList(),
                point = Point(issue.Point),
                measuredPaperMm = issue.MeasuredValue.HasValue && !double.IsInfinity(issue.MeasuredValue.Value)
                    ? (double?)Math.Round(issue.MeasuredValue.Value * paperMmPerFoot, 2)
                    : null
            }).ToList();

            var message = $"Found {ordered.Count} overlapping pairs among {annotations.Count} annotations in '{view.Name}'.";
            if (checkLeaders)
                message += $" Found {leaderIssues.Count} leader issues among {leaderCount} leaders; {uncheckedLeaders.Count} leaders were unchecked.";
            return Ok(message, new
            {
                viewId = view.Id.GetValue(),
                viewScale = scale,
                annotationCount = annotations.Count,
                modelElementCount = models.Count,
                totalPairs = ordered.Count,
                truncated = ordered.Count > maxPairs,
                pairs = ordered.Take(maxPairs).Select(p => new
                {
                    aId = p.a.Id,
                    bId = p.b.Id,
                    aCategory = p.a.Category,
                    bCategory = p.b.Category,
                    overlapAreaPaperMm2 = Math.Round(p.area * paperMmPerFoot * paperMmPerFoot, 2)
                }).ToList(),
                leaderCount,
                leaderIssueCount = leaderIssues.Count,
                leaderIssuesTruncated = leaderIssues.Count > maxPairs,
                leaderIssues = returnedLeaderIssues,
                uncheckedLeaders,
                unreadableTargets,
                units = units.IsImperial ? units.WireUnit : null
            });
        }

        private static List<LeaderBox> CollectTextBoxes(Document doc, View view, IReadOnlyList<Element> owners)
        {
            var result = new List<LeaderBox>();
            foreach (var element in owners)
            {
                Bounds bounds;
                bool isTextNote;
                if (element is TextNote note)
                {
                    // A note holding only "." is an anchor for extra leaders, not text to keep clear of.
                    if (!note.Text.Any(char.IsLetterOrDigit)) continue;
                    bounds = TextBounds(note, view);
                    isTextNote = true;
                }
                else if (element is IndependentTag || element is SpatialElementTag)
                {
                    bounds = TagBounds(doc, element, view);
                    isTextNote = false;
                }
                else
                    continue;
                if (!bounds.IsEmpty) result.Add(new LeaderBox(element.Id.GetValue(), bounds, isTextNote));
            }
            return result;
        }

        private static Bounds TextBounds(TextNote note, View view)
        {
            var scale = TextNoteMeasure.ScaleFactor(view);
            var width = note.Width * scale;
            var height = note.Height * scale;
            var horizontal = note.HorizontalAlignment == HorizontalTextAlignment.Center ? 0.5 :
                note.HorizontalAlignment == HorizontalTextAlignment.Right ? 1 : 0;
            var vertical = note.VerticalAlignment == VerticalTextAlignment.Middle ? 0.5 :
                note.VerticalAlignment == VerticalTextAlignment.Bottom ? 1 : 0;
            var topLeft = note.Coord - note.BaseDirection.Normalize() * (width * horizontal) +
                          note.UpDirection.Normalize() * (height * vertical);
            return Bounds.FromPoints(new[]
            {
                Project(view, topLeft), Project(view, topLeft + note.BaseDirection.Normalize() * width),
                Project(view, topLeft - note.UpDirection.Normalize() * height),
                Project(view, topLeft + note.BaseDirection.Normalize() * width - note.UpDirection.Normalize() * height)
            });
        }

        private static Bounds TagBounds(Document doc, Element tag, View view)
        {
            var symbol = doc.GetElement(tag.GetTypeId()) as FamilySymbol;
            var box = symbol?.get_BoundingBox(null);
            var head = tag is IndependentTag independent
                ? independent.TagHeadPosition
                : (tag.Location as LocationPoint)?.Point;
            if (box == null || head == null) return Bounds.Empty;
            var width = Math.Abs(box.Max.X - box.Min.X) * Math.Max(1, view.Scale);
            var height = Math.Abs(box.Max.Y - box.Min.Y) * Math.Max(1, view.Scale);
            if (tag is IndependentTag vertical && vertical.TagOrientation == TagOrientation.Vertical)
            {
                var swap = width;
                width = height;
                height = swap;
            }
            var centre = Project(view, head);
            return new Bounds(centre.X - width / 2, centre.Y - height / 2,
                centre.X + width / 2, centre.Y + height / 2);
        }

        private static List<Element> CollectLeaderOwners(Document doc, View view)
        {
            return new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType()
                .Where(e => e is TextNote || e is IndependentTag || e is SpatialElementTag || e is AnnotationSymbol)
                .ToList();
        }

        private static List<LeaderPath> CollectNativeLeaders(Document doc, View view, IReadOnlyList<Element> owners,
            List<object> uncheckedLeaders, ref int leaderCount)
        {
            var result = new List<LeaderPath>();
            foreach (var element in owners)
            {
                try
                {
                    if (element is TextNote note)
                    {
                        var index = 0;
                        foreach (var leader in note.GetLeaders())
                        {
                            leaderCount++;
                            try
                            {
                                result.Add(Path(element.Id.GetValue(), "textNote", view,
                                    new[] { leader.Anchor, leader.Elbow, leader.End }, false));
                            }
                            catch (Exception ex)
                            {
                                uncheckedLeaders.Add(new { elementId = element.Id.GetValue(), leaderIndex = index, reason = ex.Message });
                            }
                            index++;
                        }
                        continue;
                    }

                    if (element is IndependentTag tag && tag.HasLeader)
                    {
#if REVIT2022_OR_GREATER
                        var references = tag.GetTaggedReferences();
                        for (var index = 0; index < references.Count; index++)
                        {
                            leaderCount++;
                            try
                            {
                                var attached = tag.LeaderEndCondition == LeaderEndCondition.Attached;
                                var end = attached ? AttachedPoint(doc, references[index], view) : tag.GetLeaderEnd(references[index]);
                                XYZ elbow = null;
                                try { elbow = tag.GetLeaderElbow(references[index]); } catch (ArgumentException) { }
                                result.Add(Path(element.Id.GetValue(), "independentTag", view,
                                    new[] { tag.TagHeadPosition, elbow, end }, attached));
                            }
                            catch (Exception ex)
                            {
                                uncheckedLeaders.Add(new { elementId = element.Id.GetValue(), leaderIndex = index, reason = ex.Message });
                            }
                        }
#else
                        leaderCount++;
                        try
                        {
                            var attached = tag.LeaderEndCondition == LeaderEndCondition.Attached;
                            var end = attached ? AttachedPoint(doc, tag.GetTaggedReference(), view) : tag.LeaderEnd;
                            XYZ elbow = null;
                            try { elbow = tag.LeaderElbow; } catch (InvalidOperationException) { }
                            result.Add(Path(element.Id.GetValue(), "independentTag", view,
                                new[] { tag.TagHeadPosition, elbow, end }, attached));
                        }
                        catch (Exception ex)
                        {
                            uncheckedLeaders.Add(new { elementId = element.Id.GetValue(), leaderIndex = 0, reason = ex.Message });
                        }
#endif
                        continue;
                    }

                    if (element is SpatialElementTag spatial && spatial.HasLeader)
                    {
                        leaderCount++;
                        try
                        {
                            XYZ elbow = null;
                            try { elbow = spatial.HasElbow ? spatial.LeaderElbow : null; } catch (InvalidOperationException) { }
                            result.Add(Path(element.Id.GetValue(), "spatialElementTag", view,
                                new[] { (spatial.Location as LocationPoint)?.Point, elbow, spatial.LeaderEnd }, true));
                        }
                        catch (Exception ex)
                        {
                            uncheckedLeaders.Add(new { elementId = element.Id.GetValue(), leaderIndex = 0, reason = ex.Message });
                        }
                        continue;
                    }

                    if (element is AnnotationSymbol symbol)
                    {
                        var index = 0;
                        foreach (var leader in symbol.GetLeaders())
                        {
                            leaderCount++;
                            try
                            {
                                result.Add(Path(element.Id.GetValue(), "annotationSymbol", view,
                                    new[] { leader.Anchor, leader.Elbow, leader.End }, false));
                            }
                            catch (Exception ex)
                            {
                                uncheckedLeaders.Add(new { elementId = element.Id.GetValue(), leaderIndex = index, reason = ex.Message });
                            }
                            index++;
                        }
                    }
                }
                catch (Exception ex)
                {
                    uncheckedLeaders.Add(new { elementId = element.Id.GetValue(), reason = ex.Message });
                }
            }
            return result;
        }

        private static LeaderPath Path(long ownerId, string source, View view, IEnumerable<XYZ> raw, bool attached)
        {
            var points = raw.Where(x => x != null).Select(x => Project(view, x)).ToList();
            points = points.Where((x, i) => i == 0 || x.DistanceTo(points[i - 1]) > 1e-8).ToList();
            if (points.Count < 2) throw new InvalidOperationException("Leader has fewer than two readable points in the view plane.");
            return new LeaderPath(ownerId, source, points, endAttached: attached);
        }

        private static XYZ AttachedPoint(Document doc, Reference reference, View view)
        {
            if (reference?.GlobalPoint != null) return reference.GlobalPoint;
            var element = reference == null ? null : doc.GetElement(reference.ElementId);
            var point = element == null ? null : TagElementsEventHandler.AnchorPoint(element, view);
            return point ?? throw new InvalidOperationException("Attached leader endpoint is not exposed by Revit.");
        }

        private static List<LeaderLine> CollectDetailLines(Document doc, View view)
        {
            return new FilteredElementCollector(doc, view.Id).OfClass(typeof(CurveElement)).Cast<CurveElement>()
                .Where(x => x is DetailCurve && x.GeometryCurve is Line)
                .Select(x => new LeaderLine(x.Id.GetValue(), ToSegment(view, x.GeometryCurve),
                    ((x.LineStyle as GraphicsStyle)?.Name ?? string.Empty).IndexOf("leader", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    ((x.LineStyle as GraphicsStyle)?.Name ?? string.Empty).IndexOf("arrow", StringComparison.OrdinalIgnoreCase) >= 0))
                .ToList();
        }

        private static List<LeaderLine> CollectDimensionLines(Document doc, View view)
        {
            var result = new List<LeaderLine>();
            foreach (var dimension in new FilteredElementCollector(doc, view.Id).OfClass(typeof(Dimension)).Cast<Dimension>())
            {
                if (!(dimension.Curve is Line line)) continue;
                var extent = Extent.Of(dimension, view, 0);
                if (extent == null) continue;
                var direction = new Point2(line.Direction.DotProduct(view.RightDirection), line.Direction.DotProduct(view.UpDirection));
                var length = Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y);
                if (length < 1e-9) continue;
                direction = new Point2(direction.X / length, direction.Y / length);
                var origin = dimension.NumberOfSegments > 1
                    ? dimension.Segments.Cast<DimensionSegment>().Select(x => Project(view, x.Origin)).FirstOrDefault()
                    : Project(view, dimension.Origin);
                var corners = new[]
                {
                    new Point2(extent.MinU, extent.MinV), new Point2(extent.MinU, extent.MaxV),
                    new Point2(extent.MaxU, extent.MinV), new Point2(extent.MaxU, extent.MaxV)
                };
                var offsets = corners.Select(x => (x.X - origin.X) * direction.X + (x.Y - origin.Y) * direction.Y).ToList();
                result.Add(new LeaderLine(dimension.Id.GetValue(), new Segment2(
                    new Point2(origin.X + direction.X * offsets.Min(), origin.Y + direction.Y * offsets.Min()),
                    new Point2(origin.X + direction.X * offsets.Max(), origin.Y + direction.Y * offsets.Max()))));
            }
            return result;
        }

        private static List<LeaderSupport> CollectSupports(Document doc, View view, IReadOnlyList<LeaderPath> leaders,
            IReadOnlyList<LeaderLine> detailLines, IReadOnlyList<LeaderLine> dimensions, double tolerance,
            List<object> unreadableTargets)
        {
            var supports = detailLines.Concat(dimensions)
                .Select(x => new LeaderSupport(x.ElementId, new[] { x.Segment })).ToList();
            var straight = new HashSet<long>(detailLines.Select(x => x.ElementId));
            foreach (var curve in new FilteredElementCollector(doc, view.Id).OfClass(typeof(CurveElement)).Cast<CurveElement>()
                         .Where(x => !straight.Contains(x.Id.GetValue()) && x.GeometryCurve != null))
            {
                var segments = new List<Segment2>();
                AddTessellated(curve.GeometryCurve.Tessellate(), view, segments);
                if (segments.Count > 0) supports.Add(new LeaderSupport(curve.Id.GetValue(), segments));
            }
            // Repeating details (e.g. metal deck) expose only their path line, so their drawn extent is the target.
            foreach (var repeating in new FilteredElementCollector(doc, view.Id).OfClass(typeof(CurveElement))
                         .Where(x => x.Category?.Id.GetValue() == (long)BuiltInCategory.OST_DetailComponents))
            {
                var extent = Extent.Of(repeating, view, 0);
                if (extent == null) continue;
                supports.Add(new LeaderSupport(repeating.Id.GetValue(), regions: new[]
                {
                    (IReadOnlyList<Point2>)new[]
                    {
                        new Point2(extent.MinU, extent.MinV), new Point2(extent.MaxU, extent.MinV),
                        new Point2(extent.MaxU, extent.MaxV), new Point2(extent.MinU, extent.MaxV)
                    }
                }));
            }
            foreach (var region in new FilteredElementCollector(doc, view.Id).OfClass(typeof(FilledRegion)).Cast<FilledRegion>())
            {
                var loops = region.GetBoundaries().Select(loop => (IReadOnlyList<Point2>)loop
                    .SelectMany(curve => curve.Tessellate().Select(x => Project(view, x))).ToList()).ToList();
                supports.Add(new LeaderSupport(region.Id.GetValue(), regions: loops));
            }

            var ends = leaders.Where(x => !x.EndAttached).Select(x => x.End).ToList();
            if (ends.Count == 0) return supports;
            foreach (var element in new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType())
            {
                if (element is CurveElement || element is FilledRegion || element is Dimension || element is TextNote ||
                    element is IndependentTag || element is SpatialElementTag || element is AnnotationSymbol) continue;
                var extent = Extent.Of(element, view, tolerance);
                if (extent == null || !ends.Any(x => x.X >= extent.MinU && x.X <= extent.MaxU && x.Y >= extent.MinV && x.Y <= extent.MaxV)) continue;
                try
                {
                    var segments = new List<Segment2>();
                    var regions = new List<IReadOnlyList<Point2>>();
                    CollectGeometry(element.get_Geometry(new Options { View = view }), view,
                        segments, regions, 0);
                    if (segments.Count > 0 || regions.Count > 0)
                        supports.Add(new LeaderSupport(element.Id.GetValue(), segments, regions));
                }
                catch (Exception ex)
                {
                    unreadableTargets.Add(new { elementId = element.Id.GetValue(), reason = ex.Message });
                }
            }
            return supports;
        }

        private static void CollectGeometry(GeometryElement geometry, View view, List<Segment2> segments,
            List<IReadOnlyList<Point2>> regions, int depth)
        {
            if (geometry == null || depth > 4) return;
            foreach (var item in geometry)
            {
                if (item is Curve curve)
                {
                    AddTessellated(curve.Tessellate(), view, segments);
                    continue;
                }
                if (item is PolyLine polyLine)
                {
                    AddTessellated(polyLine.GetCoordinates(), view, segments);
                    continue;
                }
                if (item is GeometryInstance instance)
                {
                    CollectGeometry(instance.GetInstanceGeometry(), view, segments, regions, depth + 1);
                    continue;
                }
                if (!(item is Solid solid)) continue;
                foreach (Edge edge in solid.Edges) AddTessellated(edge.Tessellate(), view, segments);
                foreach (Face face in solid.Faces)
                {
                    var mesh = face.Triangulate();
                    if (mesh == null) continue;
                    for (var i = 0; i < mesh.NumTriangles; i++)
                    {
                        var triangle = mesh.get_Triangle(i);
                        regions.Add(new[] { Project(view, triangle.get_Vertex(0)), Project(view, triangle.get_Vertex(1)), Project(view, triangle.get_Vertex(2)) });
                    }
                }
            }
        }

        private static void AddTessellated(IList<XYZ> points, View view, List<Segment2> segments)
        {
            for (var i = 1; i < points.Count; i++)
            {
                var segment = new Segment2(Project(view, points[i - 1]), Project(view, points[i]));
                if (segment.Length > 1e-8) segments.Add(segment);
            }
        }

        private static Segment2 ToSegment(View view, Curve curve) =>
            new Segment2(Project(view, curve.GetEndPoint(0)), Project(view, curve.GetEndPoint(1)));

        private static Point2 Project(View view, XYZ point) =>
            new Point2(point.DotProduct(view.RightDirection), point.DotProduct(view.UpDirection));

        private static XYZ ViewPoint(View view, Point2 point)
        {
            var origin = view.Origin ?? XYZ.Zero;
            var depth = origin.DotProduct(view.ViewDirection);
            return view.RightDirection * point.X + view.UpDirection * point.Y + view.ViewDirection * depth;
        }

        /// <summary>
        ///     Sweep-and-prune over extents sorted by minimum U. When
        ///     <paramref name="same" /> is true the two lists are the same and
        ///     each unordered pair is reported once.
        /// </summary>
        internal static void Sweep(List<Extent> left, List<Extent> right, bool same,
            List<(Extent a, Extent b, double area)> pairs)
        {
            var sortedRight = right.OrderBy(x => x.MinU).ToList();
            var sortedLeft = same ? sortedRight : left.OrderBy(x => x.MinU).ToList();

            for (var i = 0; i < sortedLeft.Count; i++)
            {
                var a = sortedLeft[i];
                for (var j = same ? i + 1 : 0; j < sortedRight.Count; j++)
                {
                    var b = sortedRight[j];
                    // Right is sorted by MinU, so no later extent can overlap a in U.
                    if (b.MinU > a.MaxU)
                        break;

                    if (a.Id == b.Id)
                        continue;

                    var width = Math.Min(a.MaxU, b.MaxU) - Math.Max(a.MinU, b.MinU);
                    var height = Math.Min(a.MaxV, b.MaxV) - Math.Max(a.MinV, b.MinV);
                    if (width > 0 && height > 0)
                        pairs.Add(same && b.Id < a.Id ? (b, a, width * height) : (a, b, width * height));
                }
            }
        }

        private static List<Element> CollectAnnotations(Document doc, View view, List<string> categories)
        {
            var elements = new List<Element>();
            if (categories != null && categories.Count > 0)
            {
                foreach (var name in categories)
                {
                    var category = DocumentationUtils.ResolveCategory(doc, name)
                                   ?? throw new ArgumentException($"Category '{name}' not found.");
                    elements.AddRange(new FilteredElementCollector(doc, view.Id)
                        .OfCategoryId(category.Id)
                        .WhereElementIsNotElementType()
                        .ToElements());
                }
            }
            else
            {
                elements.AddRange(new FilteredElementCollector(doc, view.Id).OfClass(typeof(IndependentTag)).ToElements());
                elements.AddRange(new FilteredElementCollector(doc, view.Id).OfClass(typeof(SpatialElementTag)).ToElements());
                elements.AddRange(new FilteredElementCollector(doc, view.Id).OfClass(typeof(TextNote)).ToElements());
            }

            return elements
                .Where(e => e.OwnerViewId == view.Id || categories != null && categories.Count > 0)
                .GroupBy(e => e.Id.GetValue())
                .Select(g => g.First())
                .ToList();
        }

        internal class Extent
        {
            public long Id { get; private set; }
            public string Category { get; private set; }
            public double MinU { get; private set; }
            public double MaxU { get; private set; }
            public double MinV { get; private set; }
            public double MaxV { get; private set; }

            /// <summary>Like <see cref="Of" />, but a text note with leaders counts only its text box: Revit's box includes the leaders.</summary>
            public static Extent OfAnnotation(Element element, View view, double pad)
            {
                if (!(element is TextNote note) || note.GetLeaders().Count == 0)
                    return Of(element, view, pad);
                var bounds = TextBounds(note, view);
                return new Extent
                {
                    Id = note.Id.GetValue(),
                    Category = note.Category?.Name,
                    MinU = bounds.MinX - pad,
                    MaxU = bounds.MaxX + pad,
                    MinV = bounds.MinY - pad,
                    MaxV = bounds.MaxY + pad
                };
            }

            /// <summary>Projects the element's view bounding box onto the view plane, inflated by <paramref name="pad" /> feet.</summary>
            public static Extent Of(Element element, View view, double pad)
            {
                var box = element.get_BoundingBox(view);
                if (box == null || !box.Enabled)
                    return null;

                var transform = box.Transform ?? Transform.Identity;
                var right = view.RightDirection;
                var up = view.UpDirection;
                double minU = double.MaxValue, maxU = double.MinValue, minV = double.MaxValue, maxV = double.MinValue;

                foreach (var x in new[] { box.Min.X, box.Max.X })
                foreach (var y in new[] { box.Min.Y, box.Max.Y })
                foreach (var z in new[] { box.Min.Z, box.Max.Z })
                {
                    var p = transform.OfPoint(new XYZ(x, y, z));
                    var u = p.DotProduct(right);
                    var v = p.DotProduct(up);
                    minU = Math.Min(minU, u);
                    maxU = Math.Max(maxU, u);
                    minV = Math.Min(minV, v);
                    maxV = Math.Max(maxV, v);
                }

                return new Extent
                {
                    Id = element.Id.GetValue(),
                    Category = element.Category?.Name,
                    MinU = minU - pad,
                    MaxU = maxU + pad,
                    MinV = minV - pad,
                    MaxV = maxV + pad
                };
            }
        }
    }
}
