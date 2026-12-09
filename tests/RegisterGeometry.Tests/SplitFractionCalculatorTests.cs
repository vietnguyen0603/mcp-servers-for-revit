using RegisterGeometry;
using TUnit.Assertions;
using TUnit.Core;

namespace RegisterGeometry.Tests;

public class SplitFractionCalculatorTests
{
    [Test]
    public async Task FromStation_MapsDistanceToNormalizedFraction()
    {
        await Assert.That(SplitFractionCalculator.FromStation(1500, 6000)).IsEqualTo(0.25);
    }

    [Test]
    public async Task FromProjectedPoint_ProjectsOntoThreeDimensionalLine()
    {
        await Assert.That(SplitFractionCalculator.FromProjectedPoint(0, 0, 0, 1000, 0, 1000, 500, 30, 500)).IsEqualTo(0.5);
    }

    [Test]
    public async Task InteriorFractions_ExcludesEndMarginAndDeduplicates()
    {
        var fractions = SplitFractionCalculator.InteriorFractions(new[] { 20.0, 500.0, 500.0001, 980.0 }, 1000, 50);

        await Assert.That(fractions).IsEquivalentTo(new[] { 0.5 });
    }
}
