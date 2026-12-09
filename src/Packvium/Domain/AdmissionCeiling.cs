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
    /// pass the ceiling. Each term is non-negative, so the sum stops at the first one past it and never
    /// leaves 128 bits. O(items + containers).
    /// </summary>
    public static void TotalWeightTicks(IEnumerable<(long Weight, long Quantity)> items, IEnumerable<long> tares)
    {
        Int128 total = tares.DefaultIfEmpty(0).Max();
        foreach (var (weight, quantity) in items)
        {
            if (total > MaxWeightTicks)
            {
                break;
            }
            total += (Int128)weight * quantity;
        }
        if (total > MaxWeightTicks)
        {
            throw new InvalidRequestException("above_maximum", "/items",
                $"must weigh at most {MaxWeightText} ticks in all, with the heaviest tare");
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
}
