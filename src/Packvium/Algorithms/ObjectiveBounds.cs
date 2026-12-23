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
/// achieved height, unpacked volume ppm), and <c>shipping_cost</c> and <c>lowest_landed_cost</c> one
/// each for what a carrier bills (summed billed weight, summed landed charge), read from the
/// configuration's dimensional-weight divisor. An item
/// that can occupy less than its box (a nesting height, a convex hull, a compressible item) drops
/// every volume argument rather than scaling it: a bound that is sometimes wrong is not a bound.
/// </para>
/// <para>
/// Computed once per pack from the request alone, over every instance it declares, fixed
/// placements included. Instances are taken per item type with their quantity, so the cost is
/// O(k log k + c log c) for k item types and c container types -- one sort of the types by volume,
/// one by weight, one by value, one of the container types by cost -- with no geometry touched. The
/// landed-charge term adds O(c b (log k + log(c b))) for b brackets per container type.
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
        ["shipping_cost"] = [At(0), new(0, Term.BilledWeight), At(1), At(3), At(4)],
        ["lowest_landed_cost"] = [At(0), new(0, Term.LandedCharge), At(1), At(3), At(4)],
    };

    /// <summary>
    /// Whether <paramref name="position"/> of a covered <paramref name="objective"/>'s score only
    /// ranks packings of equal count and cost: unused volume or stack height. O(1).
    /// </summary>
    internal static bool IsGeometricTieBreak(string objective, int position) =>
        ObjectiveOrders[objective][position] is { Term: Term.Position, Position: 3 or 4 };

    /// <summary>The objectives whose own key is what a carrier bills, which needs the configuration as well as the request.</summary>
    private static readonly string[] BilledObjectives = ["shipping_cost", "lowest_landed_cost"];

    /// <summary>The keys only one objective ranks by, each bounded on its own.</summary>
    private enum Term
    {
        Position,
        ValueForgone,
        AchievedHeight,
        UnpackedVolumePpm,
        BilledWeight,
        LandedCharge,
    }

    private readonly record struct ObjectiveKey(int Position, Term Term = Term.Position);

    private static ObjectiveKey At(int position) => new(position);

    /// <summary>A sum or a bound past its declared ceiling: the bound declines to answer.</summary>
    private sealed class BoundOverflowException() : Exception("the bound passes its declared ceiling");

    /// <summary>
    /// A billed objective whose inventory cannot carry, at any price it lists, a packing that attains
    /// the unpacked bound: no answer is compared against a bound then, so none is stated.
    /// </summary>
    private sealed class BoundWithheldException(string message) : Exception(message);

    /// <summary>
    /// What a carrier can bill one container of a type, at the least. <see cref="Tare"/> and
    /// <see cref="Dimensional"/> are weight ticks: an opened container is billed
    /// max(tare + payload, dimensional), so max(tare, dimensional) is its floor whatever it carries.
    /// <see cref="Brackets"/> is its rate table as (upper bound in weight ticks, charge in minor units),
    /// the charge already floored at the minimum and surcharged, null where the table prices nothing,
    /// and empty where the objective prices nothing.
    /// </summary>
    internal readonly record struct Billing(BigInteger Tare, BigInteger Dimensional,
        ImmutableArray<(BigInteger Bound, BigInteger? Charge)> Brackets)
    {
        public BigInteger Floor => BigInteger.Max(Tare, Dimensional);
    }

    /// <summary>Instances sharing one value, a run of an ascending sequence.</summary>
    internal readonly record struct Run(Int128 Value, long Count);

    /// <summary>One container type's capacities; null where the type declares no limit.</summary>
    internal readonly record struct Capacity(Int128 Usable, Int128 Inner, Int128 Area, long Height, long? Payload,
        long? Slots, long? Quantity, long Cost);

    /// <summary>The 1.10 signature: a billed objective, which needs the configuration, states no bound here.</summary>
    public static ImmutableArray<long>? ForRequest(IReadOnlyList<Item> items, IReadOnlyList<Container> containers,
        string objective) => ForRequest(items, containers, objective, null);

    /// <summary>
    /// The request's bound in <paramref name="objective"/>'s own score order, or null where none is
    /// stated: another objective, a billed objective without a dimensional-weight divisor or whose
    /// inventory cannot carry a packing that attains the unpacked bound at a price, a made-to-measure
    /// container (its unused volume would be read from the machine maximum while the score uses the
    /// fabricated box), or a sum past the declared ceiling. A null withholds the bound and nothing
    /// else; the pack still answers.
    /// </summary>
    public static ImmutableArray<long>? ForRequest(IReadOnlyList<Item> items, IReadOnlyList<Container> containers,
        string objective, PackingConfig? config)
    {
        if (!ObjectiveOrders.ContainsKey(objective) || containers.Any(container => container.MadeToMeasure is not null))
        {
            return null;
        }
        try
        {
            var billings = BilledObjectives.Contains(objective) ? BillingFor(containers, config) : [];
            return ObjectiveVector(items, containers, objective, billings)?.ToImmutableArray();
        }
        catch (BoundWithheldException)
        {
            return null;
        }
    }

    /// <summary>The bound in a covered <paramref name="objective"/>'s score order over every instance of <paramref name="items"/>.</summary>
    internal static long[]? ObjectiveVector(IReadOnlyList<Item> items, IReadOnlyList<Container> containers,
        string objective) => ObjectiveVector(items, containers, objective, []);

    private static long[]? ObjectiveVector(IReadOnlyList<Item> items, IReadOnlyList<Container> containers,
        string objective, IReadOnlyList<Billing> billings) =>
        Inputs(items, containers) is { } inputs
            ? ObjectiveVector(inputs.Volumes, items.Select(item => new Run(item.Weight.Ticks, item.Quantity)),
                items.Select(item => new Run(item.Value ?? 0, item.Quantity)), items.Any(OccupiesLessThanItsBox),
                inputs.Capacities, objective, billings)
            : null;

    /// <summary>
    /// Each type's <see cref="Billing"/>, from the objective's divisor and units. A rigid container is
    /// billed on its declared outer size, else its declared inner one; a pallet whose load overhangs is
    /// billed larger per side, never smaller, and dimensional weight only grows with each side, so the
    /// declared size is a floor. A bag is billed on the package its contents make, which can be smaller
    /// than declared, so its floor is 0. O(c b).
    /// </summary>
    private static Billing[] BillingFor(IReadOnlyList<Container> containers, PackingConfig? config)
    {
        if (config?.DimensionalWeightDivisor is not { } divisor)
        {
            throw new BoundWithheldException("a billed objective needs configuration.dimensional_weight_divisor");
        }
        var landed = config.Objective == "lowest_landed_cost";
        return [.. containers.Select(container => new Billing(container.TareWeight.Ticks,
            container.IsFlatBag ? BigInteger.Zero : DimensionalTicks(container.OuterDimensions ?? container.DeclaredInner,
                divisor, config.DimensionalWeightLengthUnit, config.DimensionalWeightWeightUnit),
            landed ? Brackets(container.RateTable) : []))];
    }

    /// <summary><see cref="DimensionalWeight.Of"/> without its 64-bit stop: the exact ticks, so a vast box only withholds the bound.</summary>
    private static BigInteger DimensionalTicks(Dimensions dimensions, long divisor, string lengthUnit, string weightUnit)
    {
        BigInteger perLength = Units.Length.MultiplierOf(lengthUnit, strip: true);
        BigInteger perWeight = Units.Weight.MultiplierOf(weightUnit, strip: true);
        return (BigInteger)dimensions.Volume * perWeight / (BigInteger.Pow(perLength, 3) * divisor);
    }

    /// <summary>
    /// A rate table as (bound in weight ticks, charge); the charge at a bracket's bound is that
    /// bracket's charge, since the bound is the heaviest weight it prices. Exact, as
    /// <see cref="RateTable.ChargeMinorOrNull"/> computes it. O(b) per bracket.
    /// </summary>
    private static ImmutableArray<(BigInteger Bound, BigInteger? Charge)> Brackets(RateTable? table)
    {
        if (table is null)
        {
            return [];
        }
        BigInteger? ChargeAt(long billed)
        {
            for (var index = 0; index < table.WeightBracketsG.Length; index++)
            {
                if (billed <= table.WeightBracketsG[index])
                {
                    var basePrice = (BigInteger)Math.Max(table.PricesMinor[index], table.MinimumChargeMinor);
                    return basePrice + (basePrice * table.FuelSurchargePermille + 999) / 1000;
                }
            }
            return null;
        }
        return [.. table.WeightBracketsG.Select(bound => ((BigInteger)bound * Units.Weight.TicksPerG, ChargeAt(bound)))];
    }

    /// <summary>
    /// The bound in a covered <paramref name="objective"/>'s score order over instance runs and
    /// container capacities, or null where a ceiling withholds it: the default vector's or the
    /// objective's own term's.
    /// </summary>
    internal static long[]? ObjectiveVector(IEnumerable<Run> volumeRuns, IEnumerable<Run> weightRuns,
        IEnumerable<Run> valueRuns, bool nests, List<Capacity> capacities, string objective) =>
        ObjectiveVector(volumeRuns, weightRuns, valueRuns, nests, capacities, objective, []);

    /// <summary>
    /// As above, with each container type's <see cref="Billing"/> for a billed objective, in the
    /// order of <paramref name="capacities"/>. Throws <see cref="BoundWithheldException"/> where a
    /// billed objective has no priceable answer to bound.
    /// </summary>
    internal static long[]? ObjectiveVector(IEnumerable<Run> volumeRuns, IEnumerable<Run> weightRuns,
        IEnumerable<Run> valueRuns, bool nests, List<Capacity> capacities, string objective,
        IReadOnlyList<Billing> billings)
    {
        var volumes = Ascending(volumeRuns);
        var weights = Ascending(weightRuns);
        try
        {
            var vector = Compute(volumes, weights, nests, capacities);
            return [.. ObjectiveOrders[objective].Select(key => key.Term == Term.Position
                ? vector[key.Position]
                : ObjectiveTerm(key.Term, volumes, weights, valueRuns, nests, capacities, billings, vector))];
        }
        catch (BoundOverflowException)
        {
            return null;
        }
    }

    /// <summary>The scene's form of <see cref="ObjectiveVector(IEnumerable{Run}, IEnumerable{Run}, IEnumerable{Run}, bool, List{Capacity}, string, IReadOnlyList{Billing})"/>: null where the bound is withheld for either reason.</summary>
    internal static long[]? BilledVector(IEnumerable<Run> volumeRuns, IEnumerable<Run> weightRuns, bool nests,
        List<Capacity> capacities, string objective, IReadOnlyList<Billing> billings)
    {
        try
        {
            return ObjectiveVector(volumeRuns, weightRuns, [], nests, capacities, objective, billings);
        }
        catch (BoundWithheldException)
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
                    container.ExactQuantity, container.CostMinor))]);
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>
    /// The bound on the one key an objective ranks by and the default does not. Each is conditional
    /// on the keys before it: the value, height and billed terms hold for every packing that leaves
    /// exactly the unpacked count (<paramref name="vector"/>[0]) behind, opening at least
    /// <paramref name="vector"/>[1] containers, and the volume term leads its objective and holds for
    /// every packing. Each needs at most the unpacked extreme values of a sorted run list, so the
    /// request bound stays O(k log k + c log c) plus the landed-charge term's bracket work.
    /// </summary>
    private static long ObjectiveTerm(Term term, Run[] volumes, Run[] weights, IEnumerable<Run> valueRuns, bool nests,
        List<Capacity> capacities, IReadOnlyList<Billing> billings, long[] vector) => term switch
    {
        Term.ValueForgone => ValueForgoneBound(Ascending(valueRuns), vector[0]),
        Term.AchievedHeight => AchievedHeightBound(volumes, nests, vector[0], capacities),
        Term.BilledWeight => BilledWeightBound(weights, billings, capacities, vector[0], vector[1]),
        Term.LandedCharge => LandedChargeBound(weights, volumes, nests, billings, capacities, vector[0], vector[1]),
        _ => UnpackedVolumeBound(volumes, nests, capacities),
    };

    /// <summary>
    /// The sum of the <paramref name="count"/> smallest of {value repeated quantity}, or null when the
    /// inventory holds fewer: the cost bound's rule, O(c log c), without building the multiset.
    /// </summary>
    private static BigInteger? SmallestFromInventory(IEnumerable<(BigInteger Value, long? Quantity)> types, long count)
    {
        BigInteger total = 0;
        BigInteger needed = count;
        foreach (var (value, quantity) in types.OrderBy(type => type.Value))
        {
            if (needed.IsZero)
            {
                break;
            }
            var taken = quantity is { } stock ? BigInteger.Min(stock, needed) : needed;
            total += value * taken;
            needed -= taken;
        }
        return needed.IsZero ? total : null;
    }

    /// <summary>
    /// <c>shipping_cost</c>'s second key, summed billed weight in ticks. A packing that leaves exactly
    /// <paramref name="unpacked"/> behind opens at least <paramref name="opened"/> containers and carries
    /// at least the lightest of the rest. Each opened container is billed max(tare + payload,
    /// dimensional), at least its floor, and a sum of maxima is at least either sum on its own, so the
    /// two can be taken over different types. Every term is non-negative, so opening more only adds.
    /// </summary>
    private static long BilledWeightBound(Run[] weights, IReadOnlyList<Billing> billings, List<Capacity> capacities,
        long unpacked, long opened)
    {
        if (opened == 0)
        {
            return 0;
        }
        var floors = SmallestFromInventory(billings.Select((billing, index) => (billing.Floor, capacities[index].Quantity)), opened);
        var tares = SmallestFromInventory(billings.Select((billing, index) => (billing.Tare, capacities[index].Quantity)), opened);
        if (floors is not { } floor || tares is not { } tare)
        {
            throw new BoundWithheldException("the inventory holds fewer containers than must be opened");
        }
        var payload = (BigInteger)Smallest(weights, Count(weights) - unpacked);
        return GuardOutput(BigInteger.Max(floor, tare + payload));
    }

    /// <summary>
    /// <c>lowest_landed_cost</c>'s second key, the summed carrier charge in minor units. Every opened
    /// container is billed in exactly one bracket and pays its charge. A container in bracket
    /// (bound, charge) weighs at most bound, so it is reachable only when its floor is within it,
    /// carries at most bound - tare of payload (and its max_payload), and at most as many instances as
    /// the lightest-first count under that payload, its usable volume and max_items. Three relaxations
    /// of that assignment hold, and the largest is the bound: the cheapest reachable charge per
    /// container over the opened containers; the least cost covering the placed weight; the least cost
    /// covering the placed count. Prices need not rise with weight, which is why a bracket is chosen
    /// rather than read off the floor. A type no bracket prices offers nothing.
    /// O(c b (log k + log(c b))) for b brackets per type and k item types.
    /// </summary>
    private static long LandedChargeBound(Run[] weights, Run[] volumes, bool nests, IReadOnlyList<Billing> billings,
        List<Capacity> capacities, long unpacked, long opened)
    {
        var placed = Count(weights) - unpacked;
        if (opened == 0 || placed == 0)
        {
            return 0;
        }
        var payloadPrefix = new PrefixSums(weights);
        var volumePrefix = nests ? null : new PrefixSums(volumes);
        var cheapest = new List<(BigInteger Value, long? Quantity)>();
        var offers = new List<(BigInteger Charge, BigInteger Carried, BigInteger Count, long? Quantity)>();
        for (var index = 0; index < billings.Count; index++)
        {
            var billing = billings[index];
            var capacity = capacities[index];
            var reachable = billing.Brackets
                .Where(bracket => bracket.Charge is not null && billing.Floor <= bracket.Bound)
                .Select(bracket => (bracket.Bound, Charge: bracket.Charge!.Value)).ToList();
            if (reachable.Count == 0)
            {
                continue;
            }
            cheapest.Add((reachable.Min(bracket => bracket.Charge), capacity.Quantity));
            foreach (var (bound, charge) in reachable)
            {
                var carried = bound - billing.Tare;
                if (capacity.Payload is { } maxPayload)
                {
                    carried = BigInteger.Min(carried, maxPayload);
                }
                var count = payloadPrefix.Fit(carried);
                if (volumePrefix is not null)
                {
                    count = BigInteger.Min(count, volumePrefix.Fit((BigInteger)capacity.Usable));
                }
                if (capacity.Slots is { } maxItems)
                {
                    count = BigInteger.Min(count, maxItems);
                }
                offers.Add((charge, carried, count, capacity.Quantity));
            }
        }
        var byCount = SmallestFromInventory(cheapest, opened);
        var byWeight = Cover(offers.Select(offer => (offer.Charge, offer.Carried, offer.Quantity)),
            (BigInteger)Smallest(weights, placed));
        var byItems = Cover(offers.Select(offer => (offer.Charge, offer.Count, offer.Quantity)), (BigInteger)placed);
        if (byCount is not { } count1 || byWeight is not { } weight || byItems is not { } items)
        {
            throw new BoundWithheldException("no priceable inventory carries a packing that attains L0");
        }
        return GuardOutput(BigInteger.Max(count1, BigInteger.Max(weight, items)));
    }

    /// <summary>
    /// The least cost covering <paramref name="need"/> units from (cost, capacity, quantity) offers,
    /// taken fractionally and rounded up, or null when the offers cannot cover it. One constraint makes
    /// the fractional covering problem exact by cost per unit; only the last offer is taken in part, so
    /// the cost is an integer plus one ceiling. Offers of equal cost per unit give the same total in
    /// either order. Each offer is limited by its type's whole inventory, which only weakens the bound.
    /// O(m log m) for m offers.
    /// </summary>
    private static BigInteger? Cover(IEnumerable<(BigInteger Cost, BigInteger Capacity, long? Quantity)> offers,
        BigInteger need)
    {
        if (need <= 0)
        {
            return 0;
        }
        var ranked = offers.Where(offer => offer.Capacity > 0)
            .OrderBy(offer => offer, Comparer<(BigInteger Cost, BigInteger Capacity, long? Quantity)>.Create(
                (left, right) => (left.Cost * right.Capacity).CompareTo(right.Cost * left.Capacity)));
        BigInteger total = 0;
        foreach (var (cost, capacity, quantity) in ranked)
        {
            if (quantity is not { } stock || stock * capacity >= need)
            {
                return total + BigInteger.Divide(cost * need + capacity - 1, capacity);
            }
            total += cost * stock;
            need -= capacity * stock;
        }
        return null;
    }

    /// <summary>
    /// The running totals of an ascending run list, so how many of its smallest instances fit under a
    /// capacity is a binary search over runs plus one division: O(log k) per question.
    /// </summary>
    private sealed class PrefixSums
    {
        private readonly Run[] runs;
        private readonly BigInteger[] totals;
        private readonly BigInteger[] counts;

        public PrefixSums(Run[] ascending)
        {
            runs = ascending;
            totals = new BigInteger[ascending.Length + 1];
            counts = new BigInteger[ascending.Length + 1];
            for (var index = 0; index < ascending.Length; index++)
            {
                totals[index + 1] = totals[index] + (BigInteger)ascending[index].Value * ascending[index].Count;
                counts[index + 1] = counts[index] + ascending[index].Count;
            }
        }

        /// <summary>How many of the smallest instances sum to at most <paramref name="capacity"/>.</summary>
        public BigInteger Fit(BigInteger capacity)
        {
            if (capacity < 0)
            {
                return 0;
            }
            // The last whole run that still fits; values are non-negative, so totals never fall.
            int low = 0, high = runs.Length;
            while (low < high)
            {
                var middle = (low + high + 1) / 2;
                if (totals[middle] <= capacity)
                {
                    low = middle;
                }
                else
                {
                    high = middle - 1;
                }
            }
            if (low == runs.Length)
            {
                return counts[low];
            }
            var next = runs[low];
            var room = next.Value > 0 ? (capacity - totals[low]) / (BigInteger)next.Value : (BigInteger)next.Count;
            return counts[low] + BigInteger.Min(room, next.Count);
        }
    }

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

    private static long GuardOutput(BigInteger value) =>
        value > MaxBoundValue ? throw new BoundOverflowException() : (long)value;
}
