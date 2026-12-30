using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace Packvium.Domain;

/// <summary>
/// The admission ceiling every engine refuses past, shared by the JSON rules and the object path: a
/// length is a tick count every engine holds exactly, a box encloses no more than the optimality bound
/// can sum, and a weight, like a container's whole payload with its tare, fits a signed 64-bit integer.
/// Each refusal is <c>above_maximum</c> at the value's pointer. Every check is O(1) but the
/// totals: the weight O(n), the money O(c log c) for c container types.
/// </summary>
internal static class AdmissionCeiling
{
    public const long MaxLengthTicks = (1L << 53) - 1;

    public const long MaxWeightTicks = long.MaxValue;

    /// <summary>10^30 cubic ticks, the bound path's own ceiling.</summary>
    public static readonly BigInteger MaxVolumeTicks3 = BigInteger.Pow(10, 30);

    public static readonly string MaxLengthText = MaxLengthTicks.ToString(CultureInfo.InvariantCulture);

    public static readonly string MaxWeightText = MaxWeightTicks.ToString(CultureInfo.InvariantCulture);

    /// <summary>2^53 - 1, the most money any one figure of a packing score may reach.</summary>
    private const long MaxMoneyMinor = (1L << 53) - 1;

    /// <summary>
    /// Every engine solves one instance per unit and lists each unpacked one, so the request's units
    /// in all are capped where every engine can still answer (owner decision, 2026-12-16).
    /// </summary>
    public const long MaxItemUnits = 1_000_000;

    private static readonly string MaxMoneyText = MaxMoneyMinor.ToString(CultureInfo.InvariantCulture);

    private static readonly string[] Sides = ["length", "width", "height"];

    public static InvalidRequestException AboveMaximum(string field, string ceiling) =>
        new("above_maximum", field, $"must be at most {ceiling} ticks");

    public static void LengthTicks(long ticks, string field)
    {
        if (ticks > MaxLengthTicks)
        {
            throw AboveMaximum(field, MaxLengthText);
        }
    }

    /// <summary>What a box encloses; three 64-bit sides can pass 128 bits, so the product is exact.</summary>
    public static void Enclosure(Triple sides, string where)
    {
        if (sides.Volume > MaxVolumeTicks3)
        {
            throw new InvalidRequestException("above_maximum", where, "must enclose at most 10^30 cubic ticks");
        }
    }

    /// <summary>A box's sides, each against the length ceiling in schema order, then what they enclose.</summary>
    public static void BoxTicks(Triple sides, string where)
    {
        for (var axis = 0; axis < 3; axis++)
        {
            LengthTicks(sides[axis], where + RequestPointer.Of(Sides[axis]));
        }
        Enclosure(sides, where);
    }

    /// <summary>
    /// Every item's weight times its quantity, plus the heaviest tare: no container's gross weight can
    /// pass the ceiling. A made-to-measure container's tare is its largest box's, which 64 bits
    /// cannot always hold, so the sum is exact. O(items + containers).
    /// </summary>
    public static void TotalWeightTicks(IEnumerable<(long Weight, long Quantity)> items, IEnumerable<BigInteger> tares)
    {
        var total = tares.DefaultIfEmpty(BigInteger.Zero).Max();
        foreach (var (weight, quantity) in items)
        {
            if (total > MaxWeightTicks)
            {
                break;
            }
            total += (BigInteger)weight * quantity;
        }
        if (total > MaxWeightTicks)
        {
            throw new InvalidRequestException("above_maximum", "/items",
                $"must weigh at most {MaxWeightText} ticks in all, with the heaviest tare");
        }
    }

    /// <summary>
    /// The items' quantities in all against <see cref="MaxItemUnits"/>, checked before any solver
    /// makes one instance per unit. Stops at the first quantity that passes it, so the running total
    /// never leaves a <c>long</c>. O(items).
    /// </summary>
    public static void TotalItemUnits(IEnumerable<long> quantities)
    {
        long total = 0;
        foreach (var quantity in quantities)
        {
            total += quantity;
            if (total > MaxItemUnits)
            {
                throw new InvalidRequestException("above_maximum", "/items",
                    $"must hold at most {MaxItemUnits.ToString(CultureInfo.InvariantCulture)} units in all");
            }
        }
    }

    /// <summary>
    /// The most money the containers the items can open could sum to in a packing score, against
    /// 2^53 - 1 minor units: container cost first, then the landed charge. Each container type is
    /// <c>(quantity or none, dearest cost, dearest landed charge)</c>. An opened container holds at
    /// least one item, so at most <paramref name="itemCount"/> open, and the dearest types fill that
    /// count first, up to their quantity. The bound reads only the request, so whether a request is
    /// refused never depends on which packing an engine found. Exact integers throughout, so no
    /// product or running sum can wrap. O(c log c) for c container types.
    /// </summary>
    public static void TotalMoneyMinor(BigInteger itemCount,
        IEnumerable<(BigInteger? Quantity, BigInteger Cost, BigInteger Landed)> containers)
    {
        var stock = containers.ToList();
        RefuseAboveMoneyCeiling(itemCount, stock.Select(entry => (entry.Quantity, entry.Cost)), "must cost");
        RefuseAboveMoneyCeiling(itemCount, stock.Select(entry => (entry.Quantity, entry.Landed)), "must bill");
    }

    private static void RefuseAboveMoneyCeiling(BigInteger itemCount,
        IEnumerable<(BigInteger? Quantity, BigInteger Money)> containers, string verb)
    {
        var remaining = itemCount;
        var total = BigInteger.Zero;
        // A stable sort, dearest first: equally dear types sum alike in any order.
        foreach (var (quantity, money) in containers.OrderByDescending(entry => entry.Money))
        {
            if (remaining.IsZero)
            {
                break;
            }
            var opened = quantity is { } limit ? BigInteger.Min(limit, remaining) : remaining;
            total += opened * money;
            remaining -= opened;
        }
        if (total > MaxMoneyMinor)
        {
            throw new InvalidRequestException("above_maximum", "/containers",
                $"{verb} at most {MaxMoneyText} minor units in all across the containers the items can open");
        }
    }

    /// <summary>
    /// One container type as the billed weight ceiling reads it, in ticks: how many may open (none
    /// stated is no cap), its inner box, its declared outer box, its pallet overhang limit and its tare.
    /// </summary>
    public readonly record struct BilledContainer(
        BigInteger? Quantity, Triple Inner, Triple? Outer, long OverhangLength, long OverhangWidth, long Tare);

    /// <summary>Whether an objective bills a container at its dimensional weight: it needs a divisor.</summary>
    public static bool BillsDimensionalWeight(string? objective, long? divisor) =>
        divisor is not null && objective is "shipping_cost" or "lowest_landed_cost";

    /// <summary>
    /// The most weight a billing score can sum, against 2^63 - 1 ticks: every item's weight once, plus
    /// what the containers the items can open could bill. An opened container holds at least one item,
    /// so at most <paramref name="itemCount"/> open, and at most <paramref name="maxContainers"/> when the
    /// request sets one, and the dearest types fill that count first, up to their quantity. The
    /// bound reads only the request, so whether a request is refused never depends on which packing an
    /// engine found. A box's volume times a weight multiplier passes 64 bits, so every figure is an exact
    /// integer. O(c log c) for c container types, O(1) extra space for the limit.
    /// </summary>
    public static void TotalBilledWeight(BigInteger itemCount, BigInteger itemWeight, long divisor,
        string lengthUnit, string weightUnit, IEnumerable<BilledContainer> containers, long? maxContainers = null)
    {
        var lengthTicks = new BigInteger(Units.Length.MultiplierOf(lengthUnit, strip: true));
        var weightTicks = new BigInteger(Units.Weight.MultiplierOf(weightUnit, strip: true));
        var scale = BigInteger.Pow(lengthTicks, 3) * divisor;
        var remaining = maxContainers is { } cap ? BigInteger.Min(itemCount, cap) : itemCount;
        var total = itemWeight;
        // A stable sort, dearest first: equally dear types sum alike in any order.
        var dearestFirst = containers
            .Select(container => (container.Quantity, Billed: BilledTicks(container, weightTicks, scale)))
            .OrderByDescending(entry => entry.Billed);
        foreach (var (quantity, billed) in dearestFirst)
        {
            if (remaining.IsZero)
            {
                break;
            }
            var opened = quantity is { } limit ? BigInteger.Min(limit, remaining) : remaining;
            total += opened * billed;
            remaining -= opened;
        }
        if (total > MaxWeightTicks)
        {
            throw new InvalidRequestException("above_maximum", "/containers",
                $"must bill at most {MaxWeightText} weight ticks in all across the containers the items can open");
        }
    }

    /// <summary>The dimensional weight of the largest box a carrier can measure, rounded down, plus the tare. O(1).</summary>
    private static BigInteger BilledTicks(BilledContainer container, BigInteger weightTicks, BigInteger scale)
    {
        var frame = new Triple(container.Inner.Length + 2 * container.OverhangLength,
            container.Inner.Width + 2 * container.OverhangWidth, container.Inner.Height);
        var volume = BigInteger.One;
        for (var axis = 0; axis < 3; axis++)
        {
            volume *= container.Outer is { } outer ? Math.Max(outer[axis], frame[axis]) : frame[axis];
        }
        return volume * weightTicks / scale + container.Tare;
    }
}
