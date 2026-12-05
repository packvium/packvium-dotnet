using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Packvium.Constraints;
using Packvium.Domain;

namespace Packvium.Algorithms;

/// <summary>
/// The lower bound on the objective vector a request admits, and the <c>optimality</c> fields one
/// result states against it. The bound relaxes geometry away entirely: every packing the request
/// admits is a solution of the relaxation, so none scores below it, and a packing that attains it
/// is optimal among them for the rules this library models and the result's own objective. Where
/// it is missed, the gap is an upper limit on what a longer search could gain, not a claim that
/// the gain exists.
/// <para>
/// The five bounds are conditional on the keys before them, in the default objective's order
/// (unpacked count, container count, opening cost, unused volume ppm, stack height ppm);
/// <c>lowest_cost</c> reads them as (0, 2, 1, 3, 4); <c>maximum_value</c>, <c>open_dimension_height</c>
/// and <c>maximum_volume</c> each add one term for the key only they rank by (value forgone,
/// achieved height, unpacked volume ppm); <c>shipping_cost</c> and <c>lowest_landed_cost</c> get
/// none, because a vector compared against a score that ranks other quantities means nothing. An item
/// that can occupy less than its box (a nesting height, a convex hull, a compressible item) drops
/// every volume argument rather than scaling it: a bound that is sometimes wrong is not a bound.
/// </para>
/// <para>
/// Computed once per pack from the request alone, over every instance it declares, fixed
/// placements included. Instances are taken per item type with their quantity, so the cost is
/// O(k log k + c log c) for k item types and c container types -- one sort of the types by volume,
/// one by weight, one by value, one of the container types by cost -- with no geometry touched.
/// </para>
/// </summary>
public static class ObjectiveBounds
{
    /// <summary>Parts per million, the fixed-point scale of the unused-volume and stack-height keys.</summary>
    public const long Ppm = 1_000_000;

    /// <summary>
    /// The largest bound or gap a result states: every binding returns it without changing its
    /// value, so a larger one is withheld rather than rounded.
    /// </summary>
    public const long MaxBoundValue = (1L << 53) - 1;

    /// <summary>
    /// Every sum in the bound path stays at or below 10^30, declared rather than inherited from a
    /// language's integers, so every engine withholds the bound on the same requests.
    /// </summary>
    public static readonly Int128 MaxBoundSum = (Int128)1_000_000_000_000_000 * 1_000_000_000_000_000;

    /// <summary>
    /// Where each objective that states a bound reads its keys: a position in the default-order
    /// vector, or the one key only that objective ranks by.
    /// </summary>
    private static readonly Dictionary<string, ObjectiveKey[]> ObjectiveOrders = new(StringComparer.Ordinal)
    {
        ["default"] = [At(0), At(1), At(2), At(3), At(4)],
        ["lowest_cost"] = [At(0), At(2), At(1), At(3), At(4)],
        ["maximum_value"] = [At(0), new(0, Term.ValueForgone), At(1), At(2), At(3)],
        ["open_dimension_height"] = [At(0), new(0, Term.AchievedHeight), At(1), At(2), At(3)],
        ["maximum_volume"] = [new(0, Term.UnpackedVolumePpm), At(0), At(1), At(2), At(3)],
    };

    /// <summary>The keys only one objective ranks by, each bounded on its own.</summary>
    private enum Term
    {
        Position,
        ValueForgone,
        AchievedHeight,
        UnpackedVolumePpm,
    }

    private readonly record struct ObjectiveKey(int Position, Term Term = Term.Position);

    private static ObjectiveKey At(int position) => new(position);

    /// <summary>A sum or a bound past its declared ceiling: the bound declines to answer.</summary>
    private sealed class BoundOverflowException() : Exception("the bound passes its declared ceiling");

    /// <summary>Instances sharing one value, a run of an ascending sequence.</summary>
    internal readonly record struct Run(Int128 Value, long Count);

    /// <summary>One container type's capacities; null where the type declares no limit.</summary>
    internal readonly record struct Capacity(Int128 Usable, Int128 Inner, Int128 Area, long Height, long? Payload,
        long? Slots, long? Quantity, long Cost);

    /// <summary>
    /// The request's bound in <paramref name="objective"/>'s own score order, or null where none is
    /// stated: another objective, a made-to-measure container (its unused volume would be read from
    /// the machine maximum while the score uses the fabricated box), or a sum past the declared
    /// ceiling. A null withholds the bound and nothing else; the pack still answers.
    /// </summary>
    public static ImmutableArray<long>? ForRequest(IReadOnlyList<Item> items, IReadOnlyList<Container> containers,
        string objective)
    {
        if (!ObjectiveOrders.ContainsKey(objective) || containers.Any(container => container.MadeToMeasure is not null))
        {
            return null;
        }
        return ObjectiveVector(items, containers, objective)?.ToImmutableArray();
    }

    /// <summary>The bound in a covered <paramref name="objective"/>'s score order over every instance of <paramref name="items"/>.</summary>
    internal static long[]? ObjectiveVector(IReadOnlyList<Item> items, IReadOnlyList<Container> containers,
        string objective) =>
        Inputs(items, containers) is { } inputs
            ? ObjectiveVector(inputs.Volumes, items.Select(item => new Run(item.Weight.Ticks, item.Quantity)),
                items.Select(item => new Run(item.Value ?? 0, item.Quantity)), items.Any(OccupiesLessThanItsBox),
                inputs.Capacities, objective)
            : null;

    /// <summary>
    /// The bound in a covered <paramref name="objective"/>'s score order over instance runs and
    /// container capacities, or null where a ceiling withholds it: the default vector's or the
    /// objective's own term's.
    /// </summary>
    internal static long[]? ObjectiveVector(IEnumerable<Run> volumeRuns, IEnumerable<Run> weightRuns,
        IEnumerable<Run> valueRuns, bool nests, List<Capacity> capacities, string objective)
    {
        var volumes = Ascending(volumeRuns);
        try
        {
            var vector = Compute(volumes, Ascending(weightRuns), nests, capacities);
            return [.. ObjectiveOrders[objective].Select(key => key.Term == Term.Position
                ? vector[key.Position]
                : ObjectiveTerm(key.Term, volumes, valueRuns, nests, capacities, vector[0]))];
        }
        catch (BoundOverflowException)
        {
            return null;
        }
    }

    /// <summary>
    /// The <c>optimality</c> fields one result states against <paramref name="bound"/>, in the result's
    /// own score order, or null where none is stated. The prefix runs through the first position the
    /// score misses, with <c>gap_key</c>, <c>absolute_gap</c> and an unreduced <c>relative_gap</c> on
    /// it (no relative gap over a zero bound), or is the whole bound when nothing is missed. A score
    /// below its bound refutes the bound, and a gap past <see cref="MaxBoundValue"/> cannot cross every
    /// binding, so neither states anything. At most five comparisons.
    /// </summary>
    public static ImmutableArray<KeyValuePair<string, object>>? Statement(IReadOnlyList<long> score,
        IReadOnlyList<long> bound)
    {
        for (var index = 0; index < Math.Min(score.Count, bound.Count); index++)
        {
            var (achieved, least) = (score[index], bound[index]);
            if (achieved < least)
            {
                return null;
            }
            if (achieved == least)
            {
                continue;
            }
            var absolute = achieved - least;
            if (absolute > MaxBoundValue)
            {
                return null;
            }
            var fields = ImmutableArray.CreateBuilder<KeyValuePair<string, object>>();
            fields.Add(new("lower_bound", bound.Take(index + 1).ToImmutableArray()));
            fields.Add(new("gap_key", (long)index));
            fields.Add(new("absolute_gap", absolute));
            if (least > 0)
            {
                fields.Add(new("relative_gap", new RelativeGap(absolute, least)));
            }
            return fields.ToImmutable();
        }
        return [new("lower_bound", bound.ToImmutableArray())];
    }

    /// <summary>
    /// All five bounds in the default objective's order, over every instance of
    /// <paramref name="items"/>, or null past a declared ceiling. A volume past the 128-bit range
    /// is far past it, so it withholds the bound rather than failing the pack.
    /// </summary>
    internal static long[]? Vector(IReadOnlyList<Item> items, IReadOnlyList<Container> containers) =>
        Inputs(items, containers) is { } inputs
            ? Vector(inputs.Volumes, items.Select(item => new Run(item.Weight.Ticks, item.Quantity)),
                items.Any(OccupiesLessThanItsBox), inputs.Capacities)
            : null;

    /// <summary>The volume runs and container capacities, or null where a volume passes the 128-bit range.</summary>
    private static (List<Run> Volumes, List<Capacity> Capacities)? Inputs(IReadOnlyList<Item> items,
        IReadOnlyList<Container> containers)
    {
        try
        {
            return ([.. items.Select(item => new Run(item.Dimensions.Volume, item.Quantity))],
                [.. containers.Select(container => new Capacity(SupportRatio.UsableVolume(container),
                    container.InnerDimensions.Volume, container.InnerDimensions.BaseArea,
                    container.InnerDimensions.Height.Ticks, container.MaxPayload?.Ticks, container.MaxItems,
                    container.Quantity, container.CostMinor))]);
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>
    /// The bound on the one key an objective ranks by and the default does not. Each is conditional
    /// on the keys before it: the value and height terms hold for every packing that leaves exactly
    /// <paramref name="unpacked"/> instances behind, and the volume term leads its objective and holds
    /// for every packing. Each needs at most the <paramref name="unpacked"/> extreme values of a sorted
    /// run list, so the request bound stays O(k log k + c log c).
    /// </summary>
    private static long ObjectiveTerm(Term term, Run[] volumes, IEnumerable<Run> valueRuns, bool nests,
        List<Capacity> capacities, long unpacked) => term switch
    {
        Term.ValueForgone => ValueForgoneBound(Ascending(valueRuns), unpacked),
        Term.AchievedHeight => AchievedHeightBound(volumes, nests, unpacked, capacities),
        _ => UnpackedVolumeBound(volumes, nests, capacities),
    };

    /// <summary>
    /// <c>maximum_value</c>'s second key: whichever instances are left behind, their value is at
    /// least that of the <paramref name="unpacked"/> least valuable. Values are non-negative, so the
    /// sum only grows, and it is refused past the portable ceiling.
    /// </summary>
    private static long ValueForgoneBound(Run[] ascendingValues, long unpacked)
    {
        BigInteger total = 0;
        var taken = (Int128)unpacked;
        foreach (var run in ascendingValues)
        {
            if (taken <= 0)
            {
                break;
            }
            var used = Int128.Min(run.Count, taken);
            total += (BigInteger)run.Value * (BigInteger)used;
            taken -= used;
        }
        return total > MaxBoundValue ? throw new BoundOverflowException() : (long)total;
    }

    /// <summary>
    /// <c>open_dimension_height</c>'s second key, the summed tops in ticks. A container holding volume
    /// v on floor A stands at least v / A tall, because its placements are disjoint boxes inside
    /// A x top; summed over the opened containers that is at least the placed volume over the widest
    /// floor, and the score is an integer. The placed volume is at least everything but the
    /// <paramref name="unpacked"/> largest. An instance that occupies less than its box breaks the
    /// disjoint-boxes step, so the term is dropped.
    /// </summary>
    private static long AchievedHeightBound(Run[] volumes, bool nests, long unpacked, List<Capacity> capacities)
    {
        var floors = capacities.Select(capacity => capacity.Area).Where(area => area > 0).ToList();
        if (nests || unpacked >= Count(volumes) || floors.Count == 0)
        {
            return 0;
        }
        var placed = Guard(Total(volumes)) - Largest(volumes, unpacked);
        return GuardOutput(CeilDiv(placed, floors.Max()));
    }

    /// <summary>
    /// <c>maximum_volume</c>'s first key: the volume no inventory can hold, as the score's own
    /// rounded-up share of the requested volume. The packed volume is at most the summed usable
    /// capacity, so at least the rest is left behind whatever the geometry does. Unlimited inventory
    /// holds everything, and an instance that occupies less than its box stops nominal volumes
    /// summing, so both give 0.
    /// </summary>
    private static long UnpackedVolumeBound(Run[] volumes, bool nests, List<Capacity> capacities)
    {
        var requested = Guard(Total(volumes));
        var capacity = CapacityTotal(capacities.Select(c => ((Int128?)c.Usable, c.Quantity)), false);
        if (nests || requested == 0 || capacity is not { } held)
        {
            return 0;
        }
        return (long)CeilDiv(Int128.Max(0, requested - held) * Ppm, requested);
    }

    /// <summary>
    /// The formulas themselves, over instance runs and container capacities, or null past a declared
    /// ceiling. <paramref name="nests"/> says some instance can occupy less than its box.
    /// </summary>
    internal static long[]? Vector(IEnumerable<Run> volumeRuns, IEnumerable<Run> weightRuns, bool nests,
        List<Capacity> capacities)
    {
        try
        {
            return Compute(Ascending(volumeRuns), Ascending(weightRuns), nests, capacities);
        }
        catch (BoundOverflowException)
        {
            return null;
        }
    }

    private static long[] Compute(Run[] volumes, Run[] weights, bool nests, List<Capacity> capacities)
    {
        Guard(Total(volumes));
        Guard(Total(weights));
        var count = (long)Count(volumes);

        var unpacked = UnpackedBound(volumes, weights, nests, count, capacities);
        var placed = count - unpacked;
        var opened = ContainerBound(volumes, weights, nests, placed, capacities);
        var cost = CostBound(capacities, opened);
        var unused = UnusedVolumeBound(volumes, nests, placed, capacities, opened);
        var height = StackHeightBound(volumes, nests, placed, capacities, opened);
        return [GuardOutput(unpacked), GuardOutput(opened), GuardOutput(cost), GuardOutput(unused), GuardOutput(height)];
    }

    /// <summary>
    /// Whether an item can take up less room than its declared box: a nested copy sinks into the one
    /// below, a hull leaves the rest of its bounding box free, a compressible item gives up height.
    /// Each breaks the argument that nominal volumes sum to what a solution must carry.
    /// </summary>
    private static bool OccupiesLessThanItsBox(Item item) =>
        item.NestingHeight is not null || item.ShapeType is ShapeType.ConvexHull or ShapeType.Compressible;

    /// <summary>
    /// The unpacked bound: remove the geometry and ask what the declared volume, payload and item
    /// slots alone forbid. Taking the smallest instances first maximises how many fit under each
    /// capacity, so this can only understate what is left behind.
    /// </summary>
    private static Int128 UnpackedBound(Run[] volumes, Run[] weights, bool nests, long count, List<Capacity> capacities)
    {
        var volumeCapacity = CapacityTotal(capacities.Select(c => ((Int128?)c.Usable, c.Quantity)), false);
        var payloadCapacity = CapacityTotal(capacities.Select(c => ((Int128?)c.Payload, c.Quantity)), true);
        var slotCapacity = CapacityTotal(capacities.Select(c => ((Int128?)c.Slots, c.Quantity)), true);
        Int128 placeable = count;
        if (!nests)
        {
            placeable = Int128.Min(placeable, Fit(volumes, volumeCapacity));
        }
        placeable = Int128.Min(placeable, Fit(weights, payloadCapacity));
        if (slotCapacity is { } slots)
        {
            placeable = Int128.Min(placeable, slots);
        }
        return count - placeable;
    }

    /// <summary>The container bound: grant every container the largest capacity available.</summary>
    private static Int128 ContainerBound(Run[] volumes, Run[] weights, bool nests, Int128 placed,
        List<Capacity> capacities)
    {
        if (placed <= 0 || capacities.Count == 0)
        {
            return 0;
        }
        Int128 bound = 1;
        if (!nests && capacities.Max(c => c.Usable) is var largestUsable && largestUsable > 0)
        {
            bound = Int128.Max(bound, CeilDiv(Smallest(volumes, placed), largestUsable));
        }
        if (FiniteMax(capacities.Select(c => c.Payload)) is { } largestPayload && largestPayload > 0)
        {
            bound = Int128.Max(bound, CeilDiv(Smallest(weights, placed), largestPayload));
        }
        if (FiniteMax(capacities.Select(c => c.Slots)) is { } largestSlots && largestSlots > 0)
        {
            bound = Int128.Max(bound, CeilDiv(placed, largestSlots));
        }
        return bound;
    }

    /// <summary>
    /// The cost bound: that many containers open, the cheapest the inventory still holds, taken
    /// greedily from the types in ascending cost (stable on equal costs).
    /// </summary>
    private static Int128 CostBound(List<Capacity> capacities, Int128 opened)
    {
        BigInteger needed = (BigInteger)opened;
        BigInteger total = 0;
        foreach (var capacity in capacities.OrderBy(c => c.Cost))
        {
            if (needed <= 0)
            {
                break;
            }
            var taken = capacity.Quantity is { } quantity ? BigInteger.Min(quantity, needed) : needed;
            total += capacity.Cost * taken;
            needed -= taken;
        }
        return Guard(total);
    }

    /// <summary>
    /// The unused-volume bound: every container the smallest available, holding the greatest volume
    /// that could be placed. Summing k ceilings exceeds the ceiling of the sum by at most k - 1.
    /// </summary>
    private static Int128 UnusedVolumeBound(Run[] volumes, bool nests, Int128 placed, List<Capacity> capacities,
        Int128 opened)
    {
        if (nests || opened <= 0 || capacities.Count == 0)
        {
            return 0;
        }
        var smallestInner = capacities.Min(c => c.Inner);
        if (smallestInner <= 0)
        {
            return 0;
        }
        var largestPlaced = placed > 0 ? Largest(volumes, placed) : 0;
        return Int128.Max(0, (opened * Ppm) - CeilDiv(largestPlaced * Ppm, smallestInner) - (opened - 1));
    }

    /// <summary>
    /// The stack-height bound: the volume that must be placed stands at least as tall as itself
    /// spread across the widest floor, in the tallest container. Each container's ratio is floored
    /// before summing, so the k - 1 correction keeps it a bound.
    /// </summary>
    private static Int128 StackHeightBound(Run[] volumes, bool nests, Int128 placed, List<Capacity> capacities,
        Int128 opened)
    {
        if (nests || opened <= 0 || capacities.Count == 0)
        {
            return 0;
        }
        var widest = capacities.Max(c => c.Area);
        var tallest = capacities.Max(c => c.Height);
        if (widest <= 0 || tallest <= 0)
        {
            return 0;
        }
        var required = placed > 0 ? CeilDiv(Smallest(volumes, placed), widest) : 0;
        return Int128.Max(0, (required * Ppm / tallest) - (opened - 1));
    }

    /// <summary>
    /// The sum of value times quantity over the container types, or null for an unbounded total. A
    /// limit nobody declared cannot be summed: one unlimited type makes the whole capacity unbounded,
    /// except for volume, where a type with no usable volume adds nothing however many there are.
    /// </summary>
    private static Int128? CapacityTotal(IEnumerable<(Int128? Value, long? Quantity)> types,
        bool unboundedWhenValueInfinite)
    {
        BigInteger total = 0;
        foreach (var (value, quantity) in types)
        {
            if (value is not { } declared)
            {
                if (unboundedWhenValueInfinite)
                {
                    return null;
                }
                continue;
            }
            if (quantity is not { } stock)
            {
                if (declared > 0)
                {
                    return null;
                }
                continue;
            }
            total += (BigInteger)declared * stock;
        }
        return Guard(total);
    }

    /// <summary>How many of the smallest instances sum to at most <paramref name="capacity"/>; all of them when unbounded.</summary>
    private static Int128 Fit(Run[] ascending, Int128? capacity)
    {
        if (capacity is not { } limit)
        {
            return Count(ascending);
        }
        if (limit < 0)
        {
            return 0;
        }
        Int128 used = 0;
        Int128 taken = 0;
        foreach (var run in ascending)
        {
            if (run.Value > 0 && (limit - used) / run.Value is var room && room < run.Count)
            {
                return taken + room;
            }
            used += run.Value * run.Count;
            taken += run.Count;
        }
        return taken;
    }

    private static Run[] Ascending(IEnumerable<Run> runs) => [.. runs.OrderBy(run => run.Value)];

    private static Int128 Count(Run[] runs) => runs.Aggregate(Int128.Zero, (sum, run) => sum + run.Count);

    /// <summary>The exact sum of every instance, for the ceiling check.</summary>
    private static BigInteger Total(Run[] runs) =>
        runs.Aggregate(BigInteger.Zero, (sum, run) => sum + ((BigInteger)run.Value * run.Count));

    /// <summary>The sum of the <paramref name="taken"/> smallest instances.</summary>
    private static Int128 Smallest(Run[] ascending, Int128 taken) => Prefix(ascending, taken);

    /// <summary>The sum of the <paramref name="taken"/> largest instances.</summary>
    private static Int128 Largest(Run[] ascending, Int128 taken) => Prefix(Enumerable.Reverse(ascending), taken);

    private static Int128 Prefix(IEnumerable<Run> runs, Int128 taken)
    {
        Int128 sum = 0;
        foreach (var run in runs)
        {
            if (taken <= 0)
            {
                break;
            }
            var used = Int128.Min(run.Count, taken);
            sum += run.Value * used;
            taken -= used;
        }
        return sum;
    }

    /// <summary>The largest declared limit, or null when any type declares none.</summary>
    private static long? FiniteMax(IEnumerable<long?> values)
    {
        long? largest = null;
        foreach (var value in values)
        {
            if (value is not { } declared)
            {
                return null;
            }
            largest = largest is { } current ? Math.Max(current, declared) : declared;
        }
        return largest;
    }

    private static Int128 CeilDiv(Int128 numerator, Int128 denominator) => (numerator + denominator - 1) / denominator;

    private static Int128 Guard(BigInteger total) =>
        total > (BigInteger)MaxBoundSum ? throw new BoundOverflowException() : (Int128)total;

    private static long GuardOutput(Int128 value) =>
        value > MaxBoundValue ? throw new BoundOverflowException() : (long)value;
}
