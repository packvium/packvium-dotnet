using System;
using System.Collections.Generic;
using Packvium.Domain;
using Packvium.Units;

namespace Packvium.Constraints;

/// <summary>
/// Two-point beam statics for a two-axle container: exact fractions over a shared denominator,
/// compared by cross-multiplying, never a rounded intermediate. O(n) in the load units.
/// </summary>
public static class AxleLoad
{
    /// <summary>
    /// <c>(denominator, front_numerator, rear_numerator)</c> exactly. Payload acts at each
    /// item's centre, tare at the container's doubled longitudinal centre.
    /// </summary>
    public static (Int128 Denominator, Int128 Front, Int128 Rear) Reactions((Axle Front, Axle Rear) axles,
        IReadOnlyList<LoadUnit> units, long tareWeightTicks = 0, long tareDoubledCenterX = 0)
    {
        var (total, doubledWeightedX) = Moments(units, tareWeightTicks, tareDoubledCenterX);
        return Reactions(axles, total, doubledWeightedX);
    }

    private static (Int128 Denominator, Int128 Front, Int128 Rear) Reactions((Axle Front, Axle Rear) axles,
        Int128 total, Int128 doubledWeightedX)
    {
        var (front, rear) = axles;
        Int128 denominator = 2 * (rear.Position.Ticks - front.Position.Ticks);
        return (denominator,
            checked(2 * total * rear.Position.Ticks - doubledWeightedX),
            checked(doubledWeightedX - 2 * total * front.Position.Ticks));
    }

    /// <summary>Whether either axle bears more than its own limit, as <c>(code, detail)</c>.</summary>
    public static (string Code, string Detail)? Exceeded((Axle Front, Axle Rear) axles, IReadOnlyList<LoadUnit> units,
        long tareWeightTicks = 0, long tareDoubledCenterX = 0)
    {
        var (total, doubledWeightedX) = Moments(units, tareWeightTicks, tareDoubledCenterX);
        return Exceeded(axles, total, doubledWeightedX);
    }

    /// <summary>
    /// The same verdict from the load's gross weight and doubled longitudinal moment, tare included,
    /// so a caller that keeps those sums answers each candidate in O(1).
    /// </summary>
    internal static (string Code, string Detail)? Exceeded((Axle Front, Axle Rear) axles, Int128 total,
        Int128 doubledWeightedX)
    {
        var (front, rear) = axles;
        var (denominator, numeratorFront, numeratorRear) = Reactions(axles, total, doubledWeightedX);
        if (front.MaxLoad is { } frontLimit && numeratorFront > checked(frontLimit.Ticks * denominator))
        {
            return ("axle_overloaded", "front");
        }
        if (rear.MaxLoad is { } rearLimit && numeratorRear > checked(rearLimit.Ticks * denominator))
        {
            return ("axle_overloaded", "rear");
        }
        return null;
    }

    /// <summary>
    /// The tightest x-origins that seat an item exactly on either axle's limit, biased to the
    /// safe side. The caller clamps and discards out-of-range results.
    /// </summary>
    public static List<long> BalancedOrigins((Axle Front, Axle Rear) axles, IReadOnlyList<LoadUnit> otherUnits,
        long tareWeightTicks, long tareDoubledCenterX, long itemWeightTicks, long itemLengthTicks)
    {
        var origins = new List<long>();
        if (itemWeightTicks <= 0)
        {
            return origins;
        }
        var (front, rear) = axles;
        Int128 denominator = 2 * (rear.Position.Ticks - front.Position.Ticks);
        var (otherTotal, otherDoubledX) = Moments(otherUnits, tareWeightTicks, tareDoubledCenterX);
        var total = otherTotal + itemWeightTicks;
        if (front.MaxLoad is { } frontLimit)
        {
            var required = checked(2 * total * rear.Position.Ticks - frontLimit.Ticks * denominator - otherDoubledX);
            var doubledCentre = IntMath.CeilDiv(required, itemWeightTicks);
            origins.Add(Saturated(IntMath.CeilDiv(doubledCentre - itemLengthTicks, 2)));
        }
        if (rear.MaxLoad is { } rearLimit)
        {
            var allowed = checked(rearLimit.Ticks * denominator + 2 * total * front.Position.Ticks - otherDoubledX);
            var doubledCentre = IntMath.FloorDiv(allowed, itemWeightTicks);
            origins.Add(Saturated(IntMath.FloorDiv(doubledCentre - itemLengthTicks, 2)));
        }
        return origins;
    }

    /// <summary>An origin past 64 bits lies outside every container, so the nearest one says the same.</summary>
    private static long Saturated(Int128 origin) => (long)Int128.Clamp(origin, long.MinValue, long.MaxValue);

    /// <summary>
    /// Whether one item, alone in an empty container, has an x-origin that overloads neither axle.
    /// Each limit is linear in the item's doubled centre, so the feasible origins form
    /// one interval, whose two ends <see cref="BalancedOrigins"/>'s arithmetic gives exactly; kept
    /// in 128 bits here, where an origin far outside the container is an answer, not an overflow.
    /// O(1), integers only. A statement about an empty container, not a proof: a counterweight
    /// behind the rear axle can relieve the front one, which is why the reason it backs is inferred.
    /// </summary>
    public static bool AdmitsAlone((Axle Front, Axle Rear) axles, long tareWeightTicks, long innerLengthTicks,
        long itemWeightTicks, long envelopeLengthTicks)
    {
        Int128 lastOrigin = innerLengthTicks - envelopeLengthTicks;
        if (lastOrigin < 0)
        {
            return false;
        }
        if (itemWeightTicks <= 0)
        {
            return Exceeded(axles, [], tareWeightTicks, innerLengthTicks) is null;
        }
        var (front, rear) = axles;
        Int128 denominator = 2 * ((Int128)rear.Position.Ticks - front.Position.Ticks);
        var (otherTotal, otherDoubledX) = Moments([], tareWeightTicks, innerLengthTicks);
        var total = otherTotal + itemWeightTicks;
        Int128 lowest = 0;
        if (front.MaxLoad is { } frontLimit)
        {
            var required = checked(2 * total * rear.Position.Ticks - frontLimit.Ticks * denominator - otherDoubledX);
            lowest = IntMath.CeilDiv(IntMath.CeilDiv(required, itemWeightTicks) - envelopeLengthTicks, 2);
        }
        var highest = lastOrigin;
        if (rear.MaxLoad is { } rearLimit)
        {
            var allowed = checked(rearLimit.Ticks * denominator + 2 * total * front.Position.Ticks - otherDoubledX);
            highest = IntMath.FloorDiv(IntMath.FloorDiv(allowed, itemWeightTicks) - envelopeLengthTicks, 2);
        }
        return Int128.Max(0, lowest) <= Int128.Min(lastOrigin, highest);
    }

    /// <summary>
    /// Tare plus every placement at its envelope's centre: the sums a load unit of each placement
    /// gives. O(m).
    /// </summary>
    internal static (Int128 Total, Int128 DoubledWeightedX) PlacementMoments(IReadOnlyList<Placement> placements,
        long tareWeightTicks, long tareDoubledCenterX)
    {
        Int128 total = tareWeightTicks;
        var doubledWeightedX = checked((Int128)tareWeightTicks * tareDoubledCenterX);
        foreach (var placement in placements)
        {
            (total, doubledWeightedX) = Plus((total, doubledWeightedX), placement.EnvelopeBox,
                placement.Instance.Weight.Ticks);
        }
        return (total, doubledWeightedX);
    }

    /// <summary>The sums with one more box of <paramref name="weightTicks"/> at its centre. O(1).</summary>
    internal static (Int128 Total, Int128 DoubledWeightedX) Plus((Int128 Total, Int128 DoubledWeightedX) moments,
        AxisAlignedBox box, long weightTicks) =>
        (moments.Total + weightTicks,
            checked(moments.DoubledWeightedX + (Int128)weightTicks * (2 * (Int128)box.Origin.X + box.Dimensions.Length.Ticks)));

    private static (Int128 Total, Int128 DoubledWeightedX) Moments(IReadOnlyList<LoadUnit> units, long tareWeightTicks,
        long tareDoubledCenterX)
    {
        Int128 total = tareWeightTicks;
        var doubledWeightedX = checked((Int128)tareWeightTicks * tareDoubledCenterX);
        foreach (var unit in units)
        {
            total += unit.WeightTicks;
            doubledWeightedX = checked(doubledWeightedX
                                       + (Int128)unit.WeightTicks * (2 * (Int128)unit.Box.Origin.X + unit.Box.Dimensions.Length.Ticks));
        }
        return (total, doubledWeightedX);
    }
}
