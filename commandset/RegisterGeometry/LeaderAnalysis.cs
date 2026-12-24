using System;
using System.Collections.Generic;
using System.Linq;

namespace RegisterGeometry
{
    public sealed class LeaderPath
    {
        public LeaderPath(long ownerId, string source, IReadOnlyList<Point2> points,
            IReadOnlyList<long>? elementIds = null, bool endAttached = false)
        {
            OwnerId = ownerId;
            Source = source;
            Points = points;
            ElementIds = elementIds ?? new[] { ownerId };
            EndAttached = endAttached;
        }

        public long OwnerId { get; }
        public string Source { get; }
        public IReadOnlyList<Point2> Points { get; }
        public IReadOnlyList<long> ElementIds { get; }
        public bool EndAttached { get; }
        public Point2 End => Points[Points.Count - 1];
        public Bounds Bounds => RegisterGeometry.Bounds.FromPoints(Points);
        public double Length => Segments.Sum(x => x.Length);

        public IEnumerable<Segment> Segments
        {
            get
            {
                for (var i = 1; i < Points.Count; i++)
                    yield return new Segment(Points[i - 1], Points[i]);
            }
        }
    }

    public sealed class LeaderBox
    {
        public LeaderBox(long elementId, Bounds bounds, bool isTextNote = true)
        {
            ElementId = elementId;
            Bounds = bounds;
            IsTextNote = isTextNote;
        }

        public long ElementId { get; }
        public Bounds Bounds { get; }

        /// <summary>True for plain text notes; tag heads are excluded from inferred detail-line leaders.</summary>
        public bool IsTextNote { get; }
    }

    public sealed class LeaderLine
    {
        public LeaderLine(long elementId, Segment segment, bool isLeaderStyle = false)
        {
            ElementId = elementId;
            Segment = segment;
            IsLeaderStyle = isLeaderStyle;
        }

        public long ElementId { get; }
        public Segment Segment { get; }
        public bool IsLeaderStyle { get; }
    }

    public sealed class LeaderSupport
    {
        public LeaderSupport(long elementId, IReadOnlyList<Segment>? segments = null,
            IReadOnlyList<IReadOnlyList<Point2>>? regions = null)
        {
            ElementId = elementId;
            Segments = segments ?? Array.Empty<Segment>();
            Regions = regions ?? Array.Empty<IReadOnlyList<Point2>>();
            Bounds = this.Segments.Select(x => x.Bounds)
                .Concat(Regions.Select(RegisterGeometry.Bounds.FromPoints))
                .Aggregate(RegisterGeometry.Bounds.Empty, (a, b) => a.Union(b));
        }

        public long ElementId { get; }
        public IReadOnlyList<Segment> Segments { get; }
        public IReadOnlyList<IReadOnlyList<Point2>> Regions { get; }
        public Bounds Bounds { get; }
    }

    public sealed class LeaderIssue
    {
        public LeaderIssue(string kind, LeaderPath leader, Point2 point, long? otherElementId = null,
            double? measuredValue = null)
        {
            Kind = kind;
            Leader = leader;
            Point = point;
            OtherElementId = otherElementId;
            MeasuredValue = measuredValue;
        }

        public string Kind { get; }
        public LeaderPath Leader { get; }
        public Point2 Point { get; }
        public long? OtherElementId { get; }
        public double? MeasuredValue { get; }
    }

    public static class LeaderAnalysis
    {
        public static IReadOnlyList<LeaderPath> BuildDetailLineLeaders(IReadOnlyList<LeaderLine> lines,
            IReadOnlyList<LeaderBox> notes, double joinTolerance, double minimumAway)
        {
            var usable = lines.Where(x => x.Segment.Length > joinTolerance).ToList();
            var neighbours = usable.ToDictionary(x => x.ElementId, _ => new List<long>());
            var orderedLines = usable.OrderBy(x => x.Segment.Bounds.MinX).ToList();
            for (var i = 0; i < orderedLines.Count; i++)
            for (var j = i + 1; j < orderedLines.Count &&
                                     orderedLines[j].Segment.Bounds.MinX <= orderedLines[i].Segment.Bounds.MaxX + joinTolerance; j++)
            {
                if (!orderedLines[i].Segment.Bounds.Intersects(orderedLines[j].Segment.Bounds, joinTolerance)) continue;
                if (EndpointDistance(orderedLines[i].Segment, orderedLines[j].Segment) > joinTolerance) continue;
                neighbours[orderedLines[i].ElementId].Add(orderedLines[j].ElementId);
                neighbours[orderedLines[j].ElementId].Add(orderedLines[i].ElementId);
            }

            var byId = usable.ToDictionary(x => x.ElementId);
            var remaining = new HashSet<long>(byId.Keys);
            var result = new List<LeaderPath>();
            while (remaining.Count > 0)
            {
                var component = new List<long>();
                var queue = new Queue<long>();
                queue.Enqueue(remaining.First());
                while (queue.Count > 0)
                {
                    var id = queue.Dequeue();
                    if (!remaining.Remove(id)) continue;
                    component.Add(id);
                    foreach (var next in neighbours[id]) queue.Enqueue(next);
                }

                if (component.Any(id => neighbours[id].Count(x => component.Contains(x)) > 2)) continue;
                // Hooks, centrelines and dimension ticks also run from a note, so only a leader line style is evidence.
                if (!component.Any(id => byId[id].IsLeaderStyle)) continue;
                var ends = component.Where(id => neighbours[id].Count(x => component.Contains(x)) <= 1).ToList();
                if (component.Count > 1 && ends.Count != 2) continue;

                var ordered = Order(component, ends.Count == 0 ? component[0] : ends[0], byId, neighbours, joinTolerance);
                if (ordered.Count < 2) continue;
                var startNotes = notes.Where(x => DistanceToBounds(ordered[0], x.Bounds) <= joinTolerance).ToList();
                var endNotes = notes.Where(x => DistanceToBounds(ordered[ordered.Count - 1], x.Bounds) <= joinTolerance).ToList();
                if (startNotes.Count + endNotes.Count != 1) continue;
                if (endNotes.Count == 1) ordered.Reverse();
                var owner = startNotes.Count == 1 ? startNotes[0] : endNotes[0];
                if (DistanceToBounds(ordered[ordered.Count - 1], owner.Bounds) < minimumAway) continue;
                result.Add(new LeaderPath(owner.ElementId, "detailLines", ordered,
                    component.OrderBy(x => x).ToList()));
            }

            return result;
        }

        public static IReadOnlyList<LeaderIssue> Detect(IReadOnlyList<LeaderPath> leaders,
            IReadOnlyList<LeaderBox> texts, IReadOnlyList<LeaderLine> dimensions,
            IReadOnlyList<LeaderSupport> supports, double maxLength, double endTolerance,
            double crossingTolerance, double sharedPointTolerance = 0)
        {
            var issues = new List<LeaderIssue>();
            foreach (var leader in leaders.Where(x => x.Points.Count >= 2))
            {
                if (leader.Length > maxLength)
                    issues.Add(new LeaderIssue("leaderTooLong", leader, leader.End,
                        measuredValue: leader.Length));

                foreach (var text in texts.Where(x => x.ElementId != leader.OwnerId &&
                                                       x.Bounds.Intersects(leader.Bounds, crossingTolerance)))
                {
                    foreach (var segment in leader.Segments)
                        if (BoxCrossingPoint(segment, text.Bounds, crossingTolerance, out var crossing))
                        {
                            issues.Add(new LeaderIssue("leaderCrossesText", leader, crossing, text.ElementId));
                            break;
                        }
                }

                foreach (var dimension in dimensions.Where(x => x.Segment.Bounds.Intersects(leader.Bounds, crossingTolerance)))
                foreach (var segment in leader.Segments)
                    if (ProperIntersection(segment, dimension.Segment, crossingTolerance, out var point))
                    {
                        issues.Add(new LeaderIssue("leaderCrossesDimension", leader, point, dimension.ElementId));
                        break;
                    }

                if (!leader.EndAttached)
                {
                    var distance = NearestSupportDistance(leader.End, supports, leader);
                    if (distance > endTolerance)
                        issues.Add(new LeaderIssue("leaderEndLoose", leader, leader.End, measuredValue: distance));
                }
            }

            var ordered = leaders.Where(x => x.Points.Count >= 2).OrderBy(x => x.Bounds.MinX).ToList();
            for (var i = 0; i < ordered.Count; i++)
            for (var j = i + 1; j < ordered.Count && ordered[j].Bounds.MinX <= ordered[i].Bounds.MaxX + crossingTolerance; j++)
            {
                if (ordered[i].OwnerId == ordered[j].OwnerId ||
                    !ordered[i].Bounds.Intersects(ordered[j].Bounds, crossingTolerance)) continue;
                if (FirstIntersection(ordered[i], ordered[j], crossingTolerance, sharedPointTolerance, out var point))
                    issues.Add(new LeaderIssue("leaderCrossesLeader", ordered[i], point, ordered[j].OwnerId));
            }

            return issues;
        }

        public static double DistanceToPolyline(Point2 point, IReadOnlyList<Point2> polyline) =>
            polyline.Count < 2
                ? polyline.Count == 0 ? double.PositiveInfinity : point.DistanceTo(polyline[0])
                : Enumerable.Range(1, polyline.Count - 1)
                    .Min(i => point.DistanceTo(new Segment(polyline[i - 1], polyline[i]).Project(point)));

        public static bool ProperIntersection(Segment a, Segment b, double tolerance, out Point2 point)
        {
            point = Point2.Origin;
            if (a.Length <= tolerance || b.Length <= tolerance || !a.Bounds.Intersects(b.Bounds, tolerance)) return false;
            var ax = a.End.X - a.Start.X;
            var ay = a.End.Y - a.Start.Y;
            var bx = b.End.X - b.Start.X;
            var by = b.End.Y - b.Start.Y;
            var denominator = ax * by - ay * bx;
            if (Math.Abs(denominator) <= tolerance * Math.Max(a.Length, b.Length)) return false;
            var dx = b.Start.X - a.Start.X;
            var dy = b.Start.Y - a.Start.Y;
            var ta = (dx * by - dy * bx) / denominator;
            var tb = (dx * ay - dy * ax) / denominator;
            var edgeA = tolerance / a.Length;
            var edgeB = tolerance / b.Length;
            if (ta <= edgeA || ta >= 1 - edgeA || tb <= edgeB || tb >= 1 - edgeB) return false;
            point = a.Start.Lerp(a.End, ta);
            return true;
        }

        private static List<Point2> Order(IReadOnlyList<long> component, long first,
            IReadOnlyDictionary<long, LeaderLine> lines, IReadOnlyDictionary<long, List<long>> neighbours,
            double tolerance)
        {
            var points = new List<Point2>();
            long? previous = null;
            var current = first;
            while (true)
            {
                var line = lines[current].Segment;
                if (points.Count == 0)
                {
                    var nextId = neighbours[current].FirstOrDefault(x => component.Contains(x));
                    var startConnects = nextId != 0 && Math.Min(line.Start.DistanceTo(lines[nextId].Segment.Start),
                        line.Start.DistanceTo(lines[nextId].Segment.End)) <= tolerance;
                    points.Add(startConnects ? line.End : line.Start);
                    points.Add(startConnects ? line.Start : line.End);
                }
                else
                {
                    var end = points[points.Count - 1];
                    points.Add(end.DistanceTo(line.Start) <= tolerance ? line.End : line.Start);
                }
                var next = neighbours[current].FirstOrDefault(x => component.Contains(x) && x != previous);
                if (next == 0) break;
                previous = current;
                current = next;
            }
            return points;
        }

        private static double EndpointDistance(Segment a, Segment b) => new[]
        {
            a.Start.DistanceTo(b.Start), a.Start.DistanceTo(b.End),
            a.End.DistanceTo(b.Start), a.End.DistanceTo(b.End)
        }.Min();

        /// <summary>First crossing that is not where both leaders have a vertex, such as a shared landing.</summary>
        private static bool FirstIntersection(LeaderPath a, LeaderPath b, double tolerance, double sharedPointTolerance,
            out Point2 point)
        {
            foreach (var left in a.Segments)
            foreach (var right in b.Segments)
            {
                if (!ProperIntersection(left, right, tolerance, out var hit)) continue;
                if (a.Points.Any(x => x.DistanceTo(hit) < sharedPointTolerance) &&
                    b.Points.Any(x => x.DistanceTo(hit) < sharedPointTolerance)) continue;
                point = hit;
                return true;
            }
            point = Point2.Origin;
            return false;
        }

        /// <summary>
        ///     Distance from the leader end to the nearest support other than the leader's own
        ///     elements. Supports whose bounds are too far away are skipped, so the result is
        ///     the true nearest distance rather than a filtered subset.
        /// </summary>
        private static double NearestSupportDistance(Point2 point, IReadOnlyList<LeaderSupport> supports,
            LeaderPath leader)
        {
            var candidates = supports
                .Where(x => !leader.ElementIds.Contains(x.ElementId) && x.ElementId != leader.OwnerId)
                .Select(x => (support: x, bounds: DistanceToBounds(point, x.Bounds)))
                .OrderBy(x => x.bounds)
                .ToList();
            var nearest = double.PositiveInfinity;
            foreach (var candidate in candidates)
            {
                // The geometry lies inside the bounds, so a larger bounds distance cannot be the nearest.
                if (candidate.bounds > nearest) break;
                var distance = DistanceToSupport(point, candidate.support);
                if (distance < nearest) nearest = distance;
            }
            return nearest;
        }

        private static double DistanceToBounds(Point2 point, Bounds bounds)
        {
            var dx = Math.Max(bounds.MinX - point.X, Math.Max(0, point.X - bounds.MaxX));
            var dy = Math.Max(bounds.MinY - point.Y, Math.Max(0, point.Y - bounds.MaxY));
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static bool BoxCrossingPoint(Segment segment, Bounds bounds, double tolerance, out Point2 point)
        {
            var inner = bounds.Inflated(-tolerance);
            if (inner.Width <= 0 || inner.Height <= 0) inner = bounds;
            if (inner.Contains(segment.Start))
            {
                point = segment.Start;
                return true;
            }
            if (inner.Contains(segment.End))
            {
                point = segment.End;
                return true;
            }
            var corners = new[]
            {
                new Point2(inner.MinX, inner.MinY), new Point2(inner.MaxX, inner.MinY),
                new Point2(inner.MaxX, inner.MaxY), new Point2(inner.MinX, inner.MaxY)
            };
            var best = double.MaxValue;
            var found = false;
            var crossing = Point2.Origin;
            for (var i = 0; i < corners.Length; i++)
            {
                var edge = new Segment(corners[i], corners[(i + 1) % corners.Length]);
                if (!EdgeCrossing(segment, edge, out var hit, out var along)) continue;
                if (along >= best) continue;
                best = along;
                crossing = hit;
                found = true;
            }
            point = crossing;
            return found;
        }

        /// <summary>Intersection of two segments including endpoint touches, with the parameter along the first segment.</summary>
        private static bool EdgeCrossing(Segment a, Segment b, out Point2 point, out double along)
        {
            point = Point2.Origin;
            along = 0;
            var ax = a.End.X - a.Start.X;
            var ay = a.End.Y - a.Start.Y;
            var bx = b.End.X - b.Start.X;
            var by = b.End.Y - b.Start.Y;
            var denominator = ax * by - ay * bx;
            if (Math.Abs(denominator) < 1e-12) return false;
            var dx = b.Start.X - a.Start.X;
            var dy = b.Start.Y - a.Start.Y;
            var ta = (dx * by - dy * bx) / denominator;
            var tb = (dx * ay - dy * ax) / denominator;
            if (ta < 0 || ta > 1 || tb < 0 || tb > 1) return false;
            along = ta;
            point = a.Start.Lerp(a.End, ta);
            return true;
        }

        private static double DistanceToSupport(Point2 point, LeaderSupport support)
        {
            if (support.Regions.Any(x => PointInPolygon(point, x))) return 0;
            return support.Segments.Select(x => point.DistanceTo(x.Project(point)))
                .Concat(support.Regions.SelectMany(x => Enumerable.Range(0, x.Count)
                    .Select(i => point.DistanceTo(new Segment(x[i], x[(i + 1) % x.Count]).Project(point)))))
                .DefaultIfEmpty(double.PositiveInfinity).Min();
        }

        private static bool PointInPolygon(Point2 point, IReadOnlyList<Point2> polygon)
        {
            var inside = false;
            for (var i = 0; i < polygon.Count; i++)
            {
                var a = polygon[i];
                var b = polygon[(i + 1) % polygon.Count];
                if ((a.Y > point.Y) == (b.Y > point.Y)) continue;
                if (point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
            }
            return inside;
        }
    }
}
