using Packvium.Validation.ResultChecks;
using Xunit;

namespace Packvium.Tests.Validation;

/// <summary>
/// The validator's centroid-over-contact-hull rule on its boundaries. Whole scenes reach it
/// through the recorded corpus; these pin the hull test alone, on a 10 x 10 top resting at z 10.
/// </summary>
public sealed class SupportHullTests
{
    private static readonly Cuboid Top = new(0, 0, 10, 10, 10, 1);

    private static Cuboid Leg(int x, int y, int length, int width) => new(x, y, 0, length, width, 10);

    [Fact]
    public void ACentroidExactlyOnTheHullEdgeIsSupported() =>
        Assert.True(SupportHull.HoldsCentroid(Top, [Leg(0, 0, 5, 10)]));

    [Fact]
    public void OneTickShortOfTheCentroidIsUnsupported() =>
        Assert.False(SupportHull.HoldsCentroid(Top, [Leg(0, 0, 4, 10)]));

    [Fact]
    public void ACentroidOnAHullVertexIsSupported() =>
        Assert.True(SupportHull.HoldsCentroid(Top, [Leg(0, 0, 5, 5)]));

    [Fact]
    public void LegsOnADiagonalCarryACentroidOnThatDiagonal() =>
        Assert.True(SupportHull.HoldsCentroid(Top, [Leg(0, 0, 1, 1), Leg(9, 9, 1, 1)]));

    [Fact]
    public void LegsAlongOneEdgeLeaveTheCentroidHanging() =>
        Assert.False(SupportHull.HoldsCentroid(Top, [Leg(0, 0, 1, 1), Leg(9, 0, 1, 1)]));

    [Fact]
    public void ARingOfSupportsCarriesACentroidWithNothingBeneathIt() =>
        Assert.True(SupportHull.HoldsCentroid(Top, [Leg(0, 0, 10, 1), Leg(0, 9, 10, 1), Leg(0, 0, 1, 10), Leg(9, 0, 1, 10)]));

    [Fact]
    public void ATripodCarriesTheCentroidInsideItsTriangle() =>
        Assert.True(SupportHull.HoldsCentroid(Top, [Leg(0, 0, 1, 1), Leg(9, 0, 1, 1), Leg(4, 9, 2, 1)]));

    [Fact]
    public void NoContactHoldsNothing() =>
        Assert.False(SupportHull.HoldsCentroid(Top, []));
}
