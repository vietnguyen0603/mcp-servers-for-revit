using RegisterGeometry;
using TUnit.Assertions;
using TUnit.Core;

namespace RegisterGeometry.Tests;

public class LeaderAnalysisTests
{
    [Test]
    public async Task ProperIntersection_ExcludesEndpointsCollinearAndDegenerateSegments()
    {
        await Assert.That(LeaderAnalysis.ProperIntersection(Line(0, 0, 10, 0), Line(5, -5, 5, 5), .01, out var point)).IsTrue();
        await Assert.That(point).IsEqualTo(new Point2(5, 0));
        await Assert.That(LeaderAnalysis.ProperIntersection(Line(0, 0, 10, 0), Line(10, 0, 10, 5), .01, out _)).IsFalse();
        await Assert.That(LeaderAnalysis.ProperIntersection(Line(0, 0, 10, 0), Line(5, 0, 15, 0), .01, out _)).IsFalse();
        await Assert.That(LeaderAnalysis.ProperIntersection(Line(0, 0, 0, 0), Line(-1, 0, 1, 0), .01, out _)).IsFalse();
    }

    [Test]
    public async Task BuildDetailLineLeaders_RequiresOneUnambiguousTextEndpointAndOpenChain()
    {
        var notes = new[] { new LeaderBox(10, new Bounds(0, 0, 5, 4)) };
        var lines = new[]
        {
            new LeaderLine(101, Line(5, 2, 9, 2), true),
            new LeaderLine(102, Line(9, 2, 12, -1), true)
        };
        var leaders = LeaderAnalysis.BuildDetailLineLeaders(lines, notes, .1, 2);
        await Assert.That(leaders).Count().IsEqualTo(1);
        await Assert.That(leaders[0].Source).IsEqualTo("detailLines");
        await Assert.That(leaders[0].ElementIds).IsEquivalentTo(new long[] { 101, 102 });

        var ambiguous = LeaderAnalysis.BuildDetailLineLeaders(lines,
            new[] { notes[0], new LeaderBox(11, new Bounds(11, -2, 13, 0)) }, .1, 2);
        await Assert.That(ambiguous).IsEmpty();
    }

    [Test]
    public async Task BuildDetailLineLeaders_RequiresTrustedStyleForSingleLine()
    {
        var notes = new[] { new LeaderBox(10, new Bounds(0, 0, 5, 4)) };
        var untrusted = LeaderAnalysis.BuildDetailLineLeaders(
            new[] { new LeaderLine(101, Line(5, 2, 12, 2)) }, notes, .1, 2);
        var trusted = LeaderAnalysis.BuildDetailLineLeaders(
            new[] { new LeaderLine(101, Line(5, 2, 12, 2), true) }, notes, .1, 2);

        await Assert.That(untrusted).IsEmpty();
        await Assert.That(trusted).Count().IsEqualTo(1);
    }

    [Test]
    public async Task Detect_ReportsCrossingsLengthAndLooseEndWithoutEndpointFalsePositives()
    {
        var leaders = new[]
        {
            new LeaderPath(1, "native", new[] { new Point2(0, 0), new Point2(20, 0) }),
            new LeaderPath(2, "native", new[] { new Point2(10, -5), new Point2(10, 5) }),
            new LeaderPath(3, "native", new[] { new Point2(20, 0), new Point2(25, 5) }, endAttached: true)
        };
        var issues = LeaderAnalysis.Detect(leaders,
            new[] { new LeaderBox(9, new Bounds(5, -1, 7, 1)) },
            new[] { new LeaderLine(8, Line(15, -2, 15, 2)), new LeaderLine(7, Line(20, 0, 20, 3)) },
            new[] { new LeaderSupport(6, new[] { Line(9, 5, 11, 5) }) }, 12, 1.5, .01);

        await Assert.That(issues.Any(x => x.Kind == "leaderCrossesLeader")).IsTrue();
        var textCrossing = issues.First(x => x.Kind == "leaderCrossesText" && x.OtherElementId == 9);
        await Assert.That(Math.Abs(textCrossing.Point.X - 5)).IsLessThan(0.02);
        await Assert.That(Math.Abs(textCrossing.Point.Y)).IsLessThan(0.02);
        await Assert.That(issues.Any(x => x.Kind == "leaderCrossesDimension" && x.OtherElementId == 8)).IsTrue();
        await Assert.That(issues.Any(x => x.Kind == "leaderCrossesDimension" && x.OtherElementId == 7)).IsFalse();
        await Assert.That(issues.Any(x => x.Kind == "leaderTooLong" && Math.Abs(x.MeasuredValue!.Value - 20) < .001)).IsTrue();
        var loose = issues.First(x => x.Kind == "leaderEndLoose" && x.Leader.OwnerId == 1);
        await Assert.That(Math.Abs(loose.MeasuredValue!.Value - Math.Sqrt(106))).IsLessThan(0.001);
        await Assert.That(issues.Any(x => x.Kind == "leaderEndLoose" && x.Leader.OwnerId == 2)).IsFalse();
        await Assert.That(issues.Any(x => x.Kind == "leaderEndLoose" && x.Leader.OwnerId == 3)).IsFalse();
    }

    [Test]
    public async Task DistanceToPolyline_UsesNearestSegment()
    {
        var distance = LeaderAnalysis.DistanceToPolyline(new Point2(4, 3),
            new[] { new Point2(0, 0), new Point2(5, 0), new Point2(5, 5) });
        await Assert.That(distance).IsEqualTo(1);
    }

    [Test]
    public async Task Detect_ReportsOneCrossingPerLeaderPair()
    {
        var issues = LeaderAnalysis.Detect(new[]
            {
                new LeaderPath(1, "native", new[]
                    { new Point2(0, 0), new Point2(10, 10), new Point2(20, 0) }, endAttached: true),
                new LeaderPath(2, "native", new[]
                    { new Point2(0, 5), new Point2(20, 5) }, endAttached: true)
            }, Array.Empty<LeaderBox>(), Array.Empty<LeaderLine>(), Array.Empty<LeaderSupport>(), 100, 1, .01);

        await Assert.That(issues.Count(x => x.Kind == "leaderCrossesLeader")).IsEqualTo(1);
    }

    [Test]
    public async Task BuildDetailLineLeaders_IgnoresChainsWithoutLeaderStyle()
    {
        var leaders = LeaderAnalysis.BuildDetailLineLeaders(
            new[] { new LeaderLine(101, Line(5, 2, 9, 2)), new LeaderLine(102, Line(9, 2, 12, -1)) },
            new[] { new LeaderBox(10, new Bounds(0, 0, 5, 4)) }, .1, 2);
        await Assert.That(leaders).IsEmpty();
    }

    [Test]
    public async Task Detect_IgnoresCrossingAtSharedLandingOnly()
    {
        int Crossings(Point2 start, Point2 end) => LeaderAnalysis.Detect(new[]
            {
                new LeaderPath(1, "native", new[] { new Point2(20, 0), new Point2(0, 0) }, endAttached: true),
                new LeaderPath(2, "native", new[] { start, end }, endAttached: true)
            }, Array.Empty<LeaderBox>(), Array.Empty<LeaderLine>(), Array.Empty<LeaderSupport>(), 100, 1, .01, 1)
            .Count(x => x.Kind == "leaderCrossesLeader");

        await Assert.That(Crossings(new Point2(19.5, -.2), new Point2(0, 10))).IsEqualTo(0);
        await Assert.That(Crossings(new Point2(10, -5), new Point2(10, 5))).IsEqualTo(1);
    }

    private static Segment Line(double x1, double y1, double x2, double y2) =>
        new(new Point2(x1, y1), new Point2(x2, y2));
}
