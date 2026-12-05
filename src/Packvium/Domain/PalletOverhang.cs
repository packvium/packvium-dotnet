using System;
using System.Collections.Generic;
using System.Linq;
using Packvium.Units;

namespace Packvium.Domain;

/// <summary>
/// How far a load may pass a pallet deck's edge, per end along <c>length</c> and per side along
/// <c>width</c>. Zero forbids overhang on that axis; it is not the same as the field being absent.
/// </summary>
public sealed record OverhangLimit(Length Length, Length Width);

/// <summary>The weight-bearing footprint inside a solving frame, in frame ticks.</summary>
public readonly record struct Deck(long X, long Y, long Length, long Width)
{
    public long X2 => X + Length;

    public long Y2 => Y + Width;

    /// <summary>The deck as a one-tick slab under the floor: only its footprint is ever read.</summary>
    public AxisAlignedBox AsBox() => new(new Point(X, Y, 0), Dimensions.OfTicks(Length, Width, 1));
}

/// <summary>
/// Pallet overhang. A container with <c>pallet_overhang_limit</c> (l, w) is a deck L x W, its
/// inner dimensions, that a load may overhang by at most l past each end and w past each side.
/// Every solver packs the solving frame (L + 2l) x (W + 2w) x H, whose origin is the corner of the
/// overhang zone, so the deck lies on [l, l + L] x [w, w + W] and every coordinate stays
/// non-negative. Only the deck carries weight: a placement on the floor rests on its overlap with
/// the deck, judged by the same support ratio and centre-of-gravity rule as a supporting box. The
/// packed pallet is billed and handed up at the size it reached. Exact integers throughout.
/// </summary>
public static class PalletOverhang
{
    /// <summary>A solving frame's container as declared, without the overhang zone: the rung a pallet trial packs first.</summary>
    public static Container DeckAlone(Container frame)
    {
        var deck = frame.Deck ?? throw new InvalidOperationException("only a solving frame has a deck");
        return frame.WithDeck(Dimensions.OfTicks(deck.Length, deck.Width, frame.InnerDimensions.Height.Ticks), null);
    }

    /// <summary>
    /// The shift that seats a frame trial's load with the least overhang. Per axis: flush with the
    /// deck's near edge when the load is no longer than the deck, else centred on the deck with an
    /// odd tick past the far edge. The load stays inside the frame either way. O(p); (0, 0) for none.
    /// </summary>
    public static (long Dx, long Dy) CentringOffset(Deck deck, IReadOnlyCollection<AxisAlignedBox> boxes)
    {
        if (boxes.Count == 0)
        {
            return (0, 0);
        }
        return (Seat(deck.X, deck.Length, boxes.Min(box => box.Origin.X), boxes.Max(box => box.X2)),
            Seat(deck.Y, deck.Width, boxes.Min(box => box.Origin.Y), boxes.Max(box => box.Y2)));
    }

    /// <summary>The area of a floor placement's footprint that rests on the deck. O(1).</summary>
    public static Int128 DeckContactArea(Deck deck, AxisAlignedBox box)
    {
        var dx = Math.Min(box.X2, deck.X2) - Math.Max(box.Origin.X, deck.X);
        var dy = Math.Min(box.Y2, deck.Y2) - Math.Max(box.Origin.Y, deck.Y);
        return dx > 0 && dy > 0 ? (Int128)dx * dy : 0;
    }

    /// <summary>The support ratio a placement on the floor reports: whole without a deck.</summary>
    public static double FloorSupportRatio(Deck? deck, AxisAlignedBox box) =>
        deck is { } bearing ? DecimalRendering.TrueDivide(DeckContactArea(bearing, box), box.Dimensions.BaseArea) : 1.0;

    /// <summary>The deck grown by the overhang used, at the load's height. A packed container holds at least one box. O(p).</summary>
    public static Dimensions AchievedDimensions(Deck deck, IReadOnlyCollection<AxisAlignedBox> boxes)
    {
        var (overX, overY) = OverhangUsed(deck, boxes);
        return Dimensions.OfTicks(deck.Length + overX, deck.Width + overY, boxes.Max(box => box.Z2));
    }

    /// <summary>
    /// Per horizontal axis the larger of the declared footprint, outer if stated, and the deck grown by
    /// the overhang used; the declared height. An outer margin is not positioned against the deck, so
    /// it is never added to the overhang. O(p).
    /// </summary>
    public static Dimensions BilledDimensions(Container container, Deck deck, IReadOnlyCollection<AxisAlignedBox> boxes)
    {
        var declared = container.OuterDimensions
                       ?? Dimensions.OfTicks(deck.Length, deck.Width, container.InnerDimensions.Height.Ticks);
        var (overX, overY) = OverhangUsed(deck, boxes);
        return Dimensions.OfTicks(Math.Max(declared.Length.Ticks, deck.Length + overX),
            Math.Max(declared.Width.Ticks, deck.Width + overY), declared.Height.Ticks);
    }

    /// <summary>How far the boxes pass the deck in total along each axis: both ends, then both sides. O(p).</summary>
    private static (long X, long Y) OverhangUsed(Deck deck, IEnumerable<AxisAlignedBox> boxes)
    {
        long lowX = deck.X, lowY = deck.Y, highX = deck.X2, highY = deck.Y2;
        foreach (var box in boxes)
        {
            lowX = Math.Min(lowX, box.Origin.X);
            lowY = Math.Min(lowY, box.Origin.Y);
            highX = Math.Max(highX, box.X2);
            highY = Math.Max(highY, box.Y2);
        }
        return (deck.X - lowX + (highX - deck.X2), deck.Y - lowY + (highY - deck.Y2));
    }

    private static long Seat(long start, long length, long low, long high)
    {
        var span = high - low;
        var target = span <= length ? start : start - (span - length) / 2;
        return target - low;
    }
}
