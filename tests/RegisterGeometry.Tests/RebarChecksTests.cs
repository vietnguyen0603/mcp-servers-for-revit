using RegisterGeometry;
using TUnit.Assertions;
using TUnit.Core;

namespace RegisterGeometry.Tests;

public class RebarChecksTests
{
    private static readonly RebarBounds Host = new(0, 0, 0, 100, 100, 100);

    [Test]
    public async Task VerifyHost_ReportsHostWithoutBars()
    {
        var issues = RebarChecks.VerifyHost(Host, []);

        await Assert.That(issues).IsEquivalentTo(new[] { "hostHasNoBars" });
    }

    [Test]
    public async Task VerifyHost_UsesExplicitBoundingBoxTolerance()
    {
        var within = new RebarCheckInput(new RebarBounds(-5, 0, 0, 100, 100, 100), 100, 1);
        var outside = new RebarCheckInput(new RebarBounds(-5.1, 0, 0, 100, 100, 100), 100, 1);

        await Assert.That(RebarChecks.VerifyHost(Host, [within], 5)).IsEmpty();
        await Assert.That(RebarChecks.VerifyHost(Host, [outside], 5)).Contains("barOutsideHostBounds");
    }

    [Test]
    public async Task VerifyHost_ReportsInvalidLengthsAndQuantities()
    {
        var bars = new[]
        {
            new RebarCheckInput(null, double.NaN, 0),
            new RebarCheckInput(null, 0, 1),
        };

        var issues = RebarChecks.VerifyHost(Host, bars);

        await Assert.That(issues.Count).IsEqualTo(3);
        await Assert.That(issues).Contains("invalidLength");
        await Assert.That(issues).Contains("invalidQuantity");
    }
}
