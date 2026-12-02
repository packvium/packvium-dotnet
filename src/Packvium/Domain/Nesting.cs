using System;
using System.Collections.Generic;
using System.Linq;

namespace Packvium.Domain;

/// <summary>Occupied volume of placed items, with nested-column overlap removed.</summary>
public static class Nesting
{
    /// <summary>
    /// Whether two placements are exactly a nested column: same item type, same footprint, one
    /// sunk into the other by precisely its declared nesting height.
    /// </summary>
    public static bool IsValidNesting(Placement a, Placement b)
    {
        if (a.Instance.Item.Id != b.Instance.Item.Id)
        {
            return false;
        }
        if (a.Instance.Item.NestingHeight is not { } nesting)
        {
            return false;
        }
        var boxA = a.EnvelopeBox;
        var boxB = b.EnvelopeBox;
        if ((boxA.Origin.X, boxA.Origin.Y, boxA.X2, boxA.Y2) != (boxB.Origin.X, boxB.Origin.Y, boxB.X2, boxB.Y2))
        {
            return false;
        }
        var (low, high) = boxA.Origin.Z <= boxB.Origin.Z ? (boxA, boxB) : (boxB, boxA);
        if (low.Origin.Z == high.Origin.Z)
        {
            return false;
        }
        return low.Z2 - high.Origin.Z == nesting.Ticks;
    }

    /// <summary>
    /// The bottom of layer <paramref name="layer"/> in a column of identical envelopes
    /// <paramref name="height"/> tall that each sink <paramref name="nesting"/> into the one beneath.
    /// Only a directly adjacent pair may overlap: once twice the nesting passes the height, a third
    /// copy sunk into the second would reach into the first, so the column nests in pairs -- the
    /// second sinks into the first and the third rests on the pair. O(1).
    /// </summary>
    public static long ColumnLayerZ(long layer, long height, long nesting) =>
        2 * nesting <= height
            ? layer * (height - nesting)
            : layer / 2 * (2 * height - nesting) + layer % 2 * (height - nesting);

    /// <summary>How many layers <see cref="ColumnLayerZ"/> fits under <paramref name="room"/>. O(1).</summary>
    public static long ColumnLayers(long room, long height, long nesting)
    {
        if (room < height)
        {
            return 0;
        }
        if (2 * nesting <= height)
        {
            return (room - height) / (height - nesting) + 1;
        }
        var pair = 2 * height - nesting;
        return 2 * (room / pair) + (room % pair >= height ? 1 : 0);
    }

    /// <summary>
    /// The physical space a valid nesting pair shares. The pair sinks by its nesting height envelope
    /// to envelope, so under a clearance the items themselves overlap by twice the clearance less,
    /// over their own footprint rather than the envelope's; with no clearance it is the nesting height
    /// times the base area. O(1).
    /// </summary>
    public static Int128 NestedOverlap(Placement lower, Placement upper)
    {
        var (a, b) = (lower.Box, upper.Box);
        var height = Math.Min(a.Z2, b.Z2) - Math.Max(a.Origin.Z, b.Origin.Z);
        return height > 0 ? a.OverlapAreaXy(b) * height : 0;
    }

    /// <summary>
    /// The volume <see cref="OccupiedVolume"/> counts for this item before it is placed, in any
    /// orientation: a hull its authored solid, which a proper rotation keeps, and any other item
    /// its declared box. O(1) after the memoised shape's first call.
    /// </summary>
    public static Int128 ItemOccupiedVolume(ItemInstance instance)
    {
        var item = instance.Item;
        if (item.ShapeType != ShapeType.ConvexHull)
        {
            return instance.Dimensions.Volume;
        }
        var vertices = item.HullVertices
            ?? throw new InvalidOperationException("a convex_hull item always carries its vertices");
        return Hull.ShapeFor(vertices, Rotation.LWH).Volume;
    }

    /// <summary>
    /// How much space one placement takes: its hull for a hull, its compressed height for a
    /// loaded compressible item, otherwise its box.
    /// </summary>
    public static Int128 OccupiedVolume(Placement placement)
    {
        var item = placement.Instance.Item;
        if (item.ShapeType == ShapeType.ConvexHull)
        {
            var vertices = item.HullVertices
                ?? throw new InvalidOperationException("a convex_hull item always carries its vertices");
            return Hull.ShapeFor(vertices, placement.Rotation).Volume;
        }
        if (item.MaxCompressionPressureKpa is not { } limit)
        {
            return placement.Dimensions.Volume;
        }
        var dimensions = placement.Dimensions;
        var footprint = dimensions.BaseArea;
        var pressure = Compression.AppliedPressure(placement.TopLoad, footprint);
        if (pressure.ExceedsKpa(limit))
        {
            // Already invalid and reported by the validator; the uncompressed figure keeps it a
            // reported issue rather than an exception out of a volume property.
            return dimensions.Volume;
        }
        return checked(footprint * Compression.EffectiveHeightTicks(dimensions.Height.Ticks,
            item.CompressionRatioPpm
            ?? throw new InvalidOperationException("a compressible item always carries its ratio"), limit, pressure));
    }

    /// <summary>Physical volume occupied, nesting overlap removed. O(n log n).</summary>
    public static Int128 UsedVolume(IReadOnlyList<Placement> placements)
    {
        Int128 total = 0;
        foreach (var placement in placements)
        {
            total = checked(total + OccupiedVolume(placement));
        }
        return total - NestingOverlapVolume(placements);
    }

    /// <summary>
    /// Exact volume added by appending <paramref name="placement"/>: O(1) without nesting, an
    /// O(n) scan only for an item that declares <c>nesting_height</c>.
    /// </summary>
    public static Int128 UsedVolumeDelta(IReadOnlyList<Placement> placements, Placement placement)
    {
        if (placement.Instance.Item.NestingHeight is null)
        {
            return OccupiedVolume(placement);
        }
        Int128 overlap = 0;
        foreach (var existing in placements.Where(existing => IsValidNesting(existing, placement)))
        {
            overlap += NestedOverlap(existing, placement);
        }
        return placement.Dimensions.Volume - overlap;
    }

    /// <summary>
    /// Double-counted volume between adjacent nested layers, grouped by item and footprint and
    /// checked only against the immediate z-neighbour: O(n log n) rather than all pairs.
    /// </summary>
    private static Int128 NestingOverlapVolume(IReadOnlyList<Placement> placements)
    {
        var groups = new Dictionary<(string, long, long, long, long), List<Placement>>();
        var order = new List<(string, long, long, long, long)>();
        foreach (var placement in placements.Where(p => p.Instance.Item.NestingHeight is not null))
        {
            var box = placement.EnvelopeBox;
            var key = (placement.Instance.Item.Id, box.Origin.X, box.Origin.Y, box.X2, box.Y2);
            if (!groups.TryGetValue(key, out var group))
            {
                groups[key] = group = [];
                order.Add(key);
            }
            group.Add(placement);
        }
        Int128 overlap = 0;
        foreach (var group in order.Select(key => groups[key]).Where(group => group.Count >= 2))
        {
            var ordered = group.OrderBy(p => p.EnvelopeBox.Origin.Z).ToList();
            for (var index = 0; index + 1 < ordered.Count; index++)
            {
                if (IsValidNesting(ordered[index], ordered[index + 1]))
                {
                    overlap += NestedOverlap(ordered[index], ordered[index + 1]);
                }
            }
        }
        return overlap;
    }
}
