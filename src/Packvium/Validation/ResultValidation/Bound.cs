using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Packvium.Serialization;

namespace Packvium.Validation.ResultChecks;

/// <summary>
/// One container type as the bound reads it, null wherever the request sets no limit.
/// <paramref name="CostMinor"/> is the request's value, read as an integer only when it is charged.
/// </summary>
internal sealed record BoundContainer(BigInteger InnerVolume, BigInteger BaseArea, BigInteger Height, BigInteger Usable,
    JsonValue CostMinor, BigInteger? Payload, BigInteger? MaxItems, BigInteger? Quantity);

/// <summary>
/// The conditional lower bound on the objective vector, recomputed from the request with the
/// validator's own copy of the formulas (it shares no code with the engine's bound), and the bound,
/// gap and status a result states held to it. A result that states no <c>lower_bound</c> makes no
/// claim, so its absence is never an issue. Over t item types and c container types it costs
/// O(t log t + c log c) once per result, and O(t + c) memory: instances are taken as value runs,
/// so a quantity of a million costs one entry.
/// </summary>
internal static class Bound
{
    /// <summary>Every sum the bound forms stays at or below 10^30; past it no bound is stated.</summary>
    private static readonly BigInteger MaxBoundSum = BigInteger.Pow(10, 30);

    /// <summary>No stated bound or gap passes 2^53 - 1, the largest integer every binding holds exactly.</summary>
    private static readonly BigInteger MaxBoundValue = (BigInteger.One << 53) - 1;

    /// <summary>
    /// Where each covered objective reads (L0, L1, L2, L3, L4) in its own score order, a term
    /// standing for the one key only that objective ranks by.
    /// </summary>
    private static readonly Dictionary<string, Key[]> Orders = new(System.StringComparer.Ordinal)
    {
        ["default"] = [L(0), L(1), L(2), L(3), L(4)],
        ["lowest_cost"] = [L(0), L(2), L(1), L(3), L(4)],
        ["maximum_value"] = [L(0), new(0, Term.ValueForgone), L(1), L(2), L(3)],
        ["open_dimension_height"] = [L(0), new(0, Term.AchievedHeight), L(1), L(2), L(3)],
        ["maximum_volume"] = [new(0, Term.UnpackedVolumePpm), L(0), L(1), L(2), L(3)],
        ["shipping_cost"] = [L(0), new(0, Term.Billed), L(1), L(3), L(4)],
        ["lowest_landed_cost"] = [L(0), new(0, Term.Billed), L(1), L(3), L(4)],
    };

    private static readonly ImmutableArray<string> GapNames = ["gap_key", "absolute_gap", "relative_gap"];

    /// <summary>Values sorted ascending, each with how many instances carry it.</summary>
    private readonly record struct Run(BigInteger Value, BigInteger Count);

    /// <summary>The key only one objective ranks by; <see cref="Position"/> reads the five shared ones.</summary>
    private enum Term
    {
        Position,
        ValueForgone,
        AchievedHeight,
        UnpackedVolumePpm,
        /// <summary>What a carrier bills: summed billed weight, or summed landed charge.</summary>
        Billed,
    }

    /// <summary>One entry of an objective's order: a position in (L0..L4), or its own term.</summary>
    private readonly record struct Key(int Position, Term Term);

    /// <summary>The request as the bound reads it.</summary>
    private sealed record Inputs(List<Run> Volumes, List<Run> Weights, bool Shrinks, List<BoundContainer> Types);

    private static Key L(int position) => new(position, Term.Position);

    /// <summary>The bound and the gap a result states, recomputed from the request, and the one route to optimal they open.</summary>
    public static void Check(JsonValue request, JsonValue result, Ordered<ItemSpec> items, Ordered<ContainerSpec> containers,
        ImmutableArray<BigInteger> score, List<ResultIssue> issues)
    {
        var fact = Json.At(result, "optimality");
        var status = Json.At(result, "status");
        var (bound, withheld) = Stated(request, status, items, containers);
        var departure = bound is null ? null : Departure(score, bound.Value);
        var below = departure is { Sign: < 0 };
        if (below)
        {
            var key = departure!.Value.Index;
            issues.Add(Issues.Of("score_below_bound", $"score[{key}] is {score[key]}, below its lower bound {bound!.Value[key]}"));
        }
        var emitted = Json.Get(fact, "lower_bound");
        if (emitted is not JsonNull && bound is { } known && departure is { } miss
            && score[miss.Index] - known[miss.Index] > MaxBoundValue)
        {
            issues.Add(Issues.Of("optimality_gap_mismatch", $"the gap exceeds the portable result ceiling"));
        }
        var wellFormed = WellFormed(emitted);
        if (emitted is JsonNull)
        {
            if (GapNames.Any(name => Json.Get(fact, name) is not JsonNull))
            {
                issues.Add(Issues.Of("optimality_gap_mismatch", $"a gap is reported without lower_bound"));
            }
        }
        else if (wellFormed is null)
        {
            issues.Add(Issues.Of("optimality_bound_mismatch", $"lower_bound must be a list of 1 to 5 non-negative integers"));
        }
        else if (bound is null)
        {
            issues.Add(Issues.Of("optimality_bound_mismatch", $"lower_bound is reported where no bound is stated: {withheld}"));
        }
        else if (below)
        {
            issues.Add(Issues.Of("optimality_bound_mismatch", $"lower_bound is reported for a score below the recomputed bound"));
        }
        else
        {
            CheckReported(wellFormed.Value, score, bound.Value, departure, fact, issues);
        }
        CheckStatus(result, fact, status, score, bound is not null && departure is null, wellFormed, issues);
    }

    private static void CheckStatus(JsonValue result, JsonValue fact, JsonValue status, ImmutableArray<BigInteger> score,
        bool attained, ImmutableArray<BigInteger>? emitted, List<ResultIssue> issues)
    {
        var complete = Json.Truthy(Json.At(result, "complete"));
        if (Json.IsText(status, "optimal") && !(complete && attained))
        {
            issues.Add(Issues.Of("result_fact_mismatch",
                $"status 'optimal' requires a complete result that attains the recomputed lower bound"));
        }
        var claimsAttainment = emitted is { } stated && stated.SequenceEqual(score);
        if (Json.IsText(status, "feasible") && complete && claimsAttainment)
        {
            issues.Add(Issues.Of("result_fact_mismatch",
                $"status is 'feasible', but the result attains its lower_bound; expected 'optimal'"));
        }
        if (Json.IsText(Json.Get(fact, "code"), "proven_optimal") && !claimsAttainment)
        {
            issues.Add(Issues.Of("unproven_optimality_claim",
                $"optimality.code is 'proven_optimal' without an attained lower_bound"));
        }
    }

    /// <summary><c>lower_bound</c> is the recomputed prefix, and the gap agrees with it and the score.</summary>
    private static void CheckReported(ImmutableArray<BigInteger> emitted, ImmutableArray<BigInteger> score,
        ImmutableArray<BigInteger> bound, (int Index, int Sign)? departure, JsonValue fact, List<ResultIssue> issues)
    {
        var prefix = bound.Take(emitted.Length).ToList();
        if (!emitted.SequenceEqual(prefix))
        {
            issues.Add(Issues.Of("optimality_bound_mismatch", $"reported {PyFormat.IntList(emitted)}, recomputed {PyFormat.IntList(prefix)}"));
        }
        var length = departure is { } miss ? miss.Index + 1 : bound.Length;
        if (emitted.Length != length)
        {
            issues.Add(Issues.Of("optimality_gap_mismatch", $"lower_bound has {emitted.Length} entries, expected {length}"));
        }
        BigInteger? key = null, absolute = null;
        (BigInteger Numerator, BigInteger Denominator)? relative = null;
        if (departure is { } gap)
        {
            key = gap.Index;
            absolute = score[gap.Index] - bound[gap.Index];
            relative = bound[gap.Index].IsZero ? null : (absolute.Value, bound[gap.Index]);
        }
        if (!IntegerMatches(Json.Get(fact, "gap_key"), key))
        {
            issues.Add(Issues.Of("optimality_gap_mismatch", $"gap_key should be {Text(key)}"));
        }
        if (!IntegerMatches(Json.Get(fact, "absolute_gap"), absolute))
        {
            issues.Add(Issues.Of("optimality_gap_mismatch", $"absolute_gap should be {Text(absolute)}"));
        }
        if (!RatioMatches(Json.Get(fact, "relative_gap"), relative))
        {
            var text = relative is { } pair ? $"{PyFormat.Int(pair.Numerator)}/{PyFormat.Int(pair.Denominator)}" : "absent";
            issues.Add(Issues.Of("optimality_gap_mismatch", $"relative_gap should be {text}"));
        }
    }

    private static string Text(BigInteger? expected) => expected is { } value ? PyFormat.Int(value) : "absent";

    private static bool IntegerMatches(JsonValue actual, BigInteger? expected) =>
        expected is { } value ? Json.StrictInt(actual) == value : actual is JsonNull;

    private static bool RatioMatches(JsonValue actual, (BigInteger Numerator, BigInteger Denominator)? expected)
    {
        if (expected is not { } pair)
        {
            return actual is JsonNull;
        }
        return actual is JsonObject record && record.Keys.Length == 2
               && Json.StrictInt(Json.Get(record, "numerator")) == pair.Numerator
               && Json.StrictInt(Json.Get(record, "denominator")) == pair.Denominator;
    }

    /// <summary>The emitted bound when it is a list of 1 to 5 non-negative integers (not booleans), or null.</summary>
    private static ImmutableArray<BigInteger>? WellFormed(JsonValue emitted)
    {
        if (emitted is not JsonArray list || list.Items.Length is < 1 or > 5
            || !list.Items.All(value => Json.StrictInt(value) is { Sign: >= 0 }))
        {
            return null;
        }
        return [.. list.Items.Select(value => Json.StrictInt(value)!.Value)];
    }

    /// <summary>
    /// The first position where <paramref name="score"/> leaves <paramref name="bound"/>, with the sign
    /// of the difference: lexicographic, because each bound holds only over packings attaining the
    /// ones before it.
    /// </summary>
    private static (int Index, int Sign)? Departure(ImmutableArray<BigInteger> score, ImmutableArray<BigInteger> bound)
    {
        for (var index = 0; index < System.Math.Min(score.Length, bound.Length); index++)
        {
            if (score[index] != bound[index])
            {
                return (index, score[index] > bound[index] ? 1 : -1);
            }
        }
        return null;
    }

    /// <summary>The bound in the objective's score order, or null with the reason none is stated.</summary>
    private static (ImmutableArray<BigInteger>? Bound, string Withheld) Stated(JsonValue request, JsonValue status,
        Ordered<ItemSpec> items, Ordered<ContainerSpec> containers)
    {
        var objective = Json.Field(Json.Field(request, "configuration", Json.EmptyObject), "objective", new JsonString("default"));
        Json.HashKey(objective);
        if (objective is not JsonString { Value: var name } || !Orders.TryGetValue(name, out var order))
        {
            return (null, $"objective {PyFormat.Repr(objective)} has no bound");
        }
        if (containers.Values.Any(spec => spec.MadeToMeasure is not null))
        {
            return (null, "a container is made to measure");
        }
        if (Json.IsText(status, "infeasible"))
        {
            return (null, "status is 'infeasible'");
        }
        if (Json.IsText(status, "invalid_result"))
        {
            return (null, "status is 'invalid_result'");
        }
        var inputs = BoundInputs(items, containers);
        if (LowerBound(inputs) is not { } vector)
        {
            return (null, "the request is past a declared ceiling");
        }
        BigInteger billed = 0;
        if (order.Any(key => key.Term == Term.Billed))
        {
            if (BilledTerm(name, Json.Field(request, "configuration", Json.EmptyObject), containers, inputs, vector) is not { } term)
            {
                return (null, "no priceable inventory carries a packing that attains the count bound");
            }
            billed = term;
        }
        ImmutableArray<BigInteger> stated = [.. order.Select(key => key.Term switch
        {
            Term.Position => vector[key.Position],
            Term.Billed => billed,
            _ => ObjectiveTerm(key.Term, items, inputs, vector[0]),
        })];
        if (stated.Any(value => value > MaxBoundValue))
        {
            return (null, $"the {name} key is past the portable ceiling");
        }
        return (stated, string.Empty);
    }

    /// <summary>
    /// The request as the bound reads it: every instance, fixed placements included (they are part
    /// of their item's quantity), and every declared container type.
    /// </summary>
    private static Inputs BoundInputs(Ordered<ItemSpec> items, Ordered<ContainerSpec> containers)
    {
        var specs = items.Values.ToList();
        var volumes = Runs(specs.Select(spec => new Run(spec.NominalVolume, Json.Int(spec.Quantity, "quantity"))));
        var weights = Runs(specs.Select(spec => new Run(spec.Weight, Json.Int(spec.Quantity, "quantity"))));
        var shrinks = specs.Any(spec => Json.Int(spec.Quantity, "quantity") > 0
                                        && (spec.NestingHeight is not null || Json.IsText(spec.ShapeType, "convex_hull")
                                            || Json.IsText(spec.ShapeType, "compressible")));
        return new Inputs(volumes, weights, shrinks, [.. containers.Values.Select(Of)]);
    }

    /// <summary>
    /// The key only one objective ranks by, each conditional on L0 like the five: the least value
    /// forgone and the least summed top of a packing leaving <paramref name="unpacked"/> behind, and
    /// the least unpacked share of requested volume any packing scores. O(t + c).
    /// </summary>
    private static BigInteger ObjectiveTerm(Term term, Ordered<ItemSpec> items, Inputs inputs, BigInteger unpacked)
    {
        if (term == Term.ValueForgone)
        {
            var values = Runs(items.Values.Select(spec => new Run(
                Json.Truthy(spec.Value) ? Json.Int(spec.Value, "value") : BigInteger.Zero, Json.Int(spec.Quantity, "quantity"))));
            return Smallest(values, unpacked);
        }
        if (inputs.Shrinks)
        {
            return 0;
        }
        if (term == Term.AchievedHeight)
        {
            var placed = Count(inputs.Volumes) - unpacked;
            var floors = inputs.Types.Select(type => type.BaseArea).Where(area => area > 0).ToList();
            return placed > 0 && floors.Count > 0 ? Exact.CeilDiv(Smallest(inputs.Volumes, placed), floors.Max()) : 0;
        }
        var requested = Total(inputs.Volumes);
        var capacity = CapacityTotal(inputs.Types.Select(type => (BigInteger?)type.Usable), [.. inputs.Types.Select(type => type.Quantity)]);
        if (requested.IsZero || capacity is not { } usable)
        {
            return 0;
        }
        return Exact.CeilDiv(BigInteger.Max(0, requested - usable) * PartsPerMillion.Scale, requested);
    }

    /// <summary>
    /// The billed key of <c>shipping_cost</c> or <c>lowest_landed_cost</c>, recomputed from the
    /// request alone, or null when no priceable inventory carries a packing that leaves exactly L0
    /// behind. Each opened container bills at least max(tare, dimensional) -- the dimensional weight
    /// of its declared outer size, else its declared floor and height, and 0 for a bag, whose billed
    /// package can be smaller -- and at least its tare plus what it carries. A rate-table bracket is
    /// reachable from a floor within it; there a container carries at most the bracket's bound less
    /// its tare (and its max_payload), so at most the lightest-first count under that, its usable
    /// volume and max_items. The cheapest reachable charge over the L1 containers, the cheapest
    /// cover of the placed weight and of the placed count each bound the charge; the largest is
    /// stated. O(c b t + c b log(c b)) for t runs and b brackets per type.
    /// </summary>
    private static BigInteger? BilledTerm(string objective, JsonValue configuration, Ordered<ContainerSpec> containers,
        Inputs inputs, ImmutableArray<BigInteger> bound)
    {
        var divisor = Json.Get(configuration, "dimensional_weight_divisor");
        if (divisor is JsonNull)
        {
            return null;
        }
        var billing = new ObjectiveCheck.Billing(divisor,
            Json.Get(configuration, "dimensional_weight_length_unit", new JsonString("in")),
            Json.Get(configuration, "dimensional_weight_weight_unit", new JsonString("lb")));
        var (unpacked, opened) = (bound[0], bound[1]);
        var placed = Count(inputs.Volumes) - unpacked;
        var specs = containers.Values.ToList();
        var floors = specs.Select(spec => BigInteger.Max(spec.TareWeight,
            spec.FlatBag ? BigInteger.Zero : billing.DimensionalWeight(DeclaredSize(spec)))).ToList();
        if (objective == "shipping_cost")
        {
            if (opened.IsZero)
            {
                return 0;
            }
            var byFloor = LeastOfInventory(floors.Zip(inputs.Types, (floor, type) => (floor, type.Quantity)), opened);
            var byTare = LeastOfInventory(specs.Zip(inputs.Types, (spec, type) => (spec.TareWeight, type.Quantity)), opened);
            return byFloor is { } floorSum && byTare is { } tareSum
                ? BigInteger.Max(floorSum, tareSum + Smallest(inputs.Weights, placed))
                : null;
        }
        if (opened.IsZero || placed.IsZero)
        {
            return 0;
        }
        var cheapest = new List<(BigInteger Value, BigInteger? Quantity)>();
        var byWeight = new List<(BigInteger Cost, BigInteger Capacity, BigInteger? Quantity)>();
        var byItems = new List<(BigInteger Cost, BigInteger Capacity, BigInteger? Quantity)>();
        for (var index = 0; index < specs.Count; index++)
        {
            var (spec, type, floor) = (specs[index], inputs.Types[index], floors[index]);
            var charges = new List<BigInteger>();
            foreach (var (limit, charge) in ReachableBrackets(spec.RateTable, floor))
            {
                var carried = limit - spec.TareWeight;
                if (spec.MaxPayload is { } payload)
                {
                    carried = BigInteger.Min(carried, payload);
                }
                var count = Fit(inputs.Weights, carried);
                if (!inputs.Shrinks)
                {
                    count = BigInteger.Min(count, Fit(inputs.Volumes, type.Usable));
                }
                if (type.MaxItems is { } maxItems)
                {
                    count = BigInteger.Min(count, maxItems);
                }
                charges.Add(charge);
                byWeight.Add((charge, carried, type.Quantity));
                byItems.Add((charge, count, type.Quantity));
            }
            if (charges.Count > 0)
            {
                cheapest.Add((charges.Min(), type.Quantity));
            }
        }
        BigInteger?[] terms =
        [
            LeastOfInventory(cheapest, opened),
            FractionalCover(byWeight, Smallest(inputs.Weights, placed)),
            FractionalCover(byItems, placed),
        ];
        return terms.Any(term => term is null) ? null : terms.Max(term => term!.Value);
    }

    /// <summary>What a carrier measures before anything is packed: the declared outer size, else the inner size, a pallet's deck under its frame height.</summary>
    private static ImmutableArray<BigInteger> DeclaredSize(ContainerSpec spec) =>
        spec.Outer ?? (spec.Deck is { } deck ? [deck.Length, deck.Width, spec.Inner[2]] : spec.Inner);

    /// <summary>
    /// Each rate-table bracket whose bound a container of this floor can be billed within, as
    /// (bound in weight ticks, charge in minor units): the price floored at the minimum charge,
    /// then the fuel surcharge rounded up. O(b).
    /// </summary>
    private static IEnumerable<(BigInteger Limit, BigInteger Charge)> ReachableBrackets(JsonValue table, BigInteger floor)
    {
        if (!Json.Truthy(table))
        {
            yield break;
        }
        var minimum = Json.PyInt(Json.Field(table, "minimum_charge_minor", new JsonInteger(0)), "minimum_charge_minor");
        var permille = Json.PyInt(Json.Field(table, "fuel_surcharge_permille", new JsonInteger(0)), "fuel_surcharge_permille");
        var brackets = Json.Items(Json.At(table, "weight_brackets_g"), "weight_brackets_g");
        var prices = Json.Items(Json.At(table, "prices_minor"), "prices_minor");
        foreach (var (grams, price) in brackets.Zip(prices))
        {
            var limit = Json.PyInt(grams, "bracket") * TickUnits.TicksPerGram;
            if (floor > limit)
            {
                continue;
            }
            var basePrice = BigInteger.Max(Json.PyInt(price, "price"), minimum);
            yield return (limit, basePrice + Exact.CeilDiv(basePrice * permille, 1000));
        }
    }

    /// <summary>The <paramref name="count"/> smallest of {value repeated quantity}, summed; null if fewer exist. O(c log c).</summary>
    private static BigInteger? LeastOfInventory(IEnumerable<(BigInteger Value, BigInteger? Quantity)> values, BigInteger count)
    {
        BigInteger total = 0;
        foreach (var (value, quantity) in Json.StableSort([.. values], (left, right) => left.Value.CompareTo(right.Value)))
        {
            if (count <= 0)
            {
                break;
            }
            var taken = quantity is { } stock ? BigInteger.Min(stock, count) : count;
            total += value * taken;
            count -= taken;
        }
        return count > 0 ? null : total;
    }

    /// <summary>
    /// The least cost covering <paramref name="need"/> from (cost, capacity, quantity) offers taken
    /// fractionally, rounded up, or null when they cannot cover it: greedy by cost per unit is
    /// optimal for one covering constraint. Only the last offer is taken in part, so the total is
    /// whole offers plus one ceiling. O(m log m) for m offers.
    /// </summary>
    private static BigInteger? FractionalCover(List<(BigInteger Cost, BigInteger Capacity, BigInteger? Quantity)> offers,
        BigInteger need)
    {
        if (need <= 0)
        {
            return 0;
        }
        var ranked = Json.StableSort([.. offers.Where(offer => offer.Capacity > 0)],
            (left, right) => (left.Cost * right.Capacity).CompareTo(right.Cost * left.Capacity));
        BigInteger total = 0;
        foreach (var (cost, capacity, quantity) in ranked)
        {
            if (quantity is not { } stock || stock * capacity >= need)
            {
                return total + Exact.CeilDiv(cost * need, capacity);
            }
            total += cost * stock;
            need -= capacity * stock;
        }
        return null;
    }

    /// <summary>
    /// (L0, L1, L2, L3, L4) over every instance the request declares, fixed placements included (they
    /// are part of their item's quantity), and every declared container type; null where the one
    /// refusal predicate withholds it. An instance that can occupy less than its box drops every
    /// volume term, because nominal volumes then stop summing.
    /// </summary>
    private static ImmutableArray<BigInteger>? LowerBound(Inputs inputs)
    {
        var (volumes, weights, shrinks, types) = (inputs.Volumes, inputs.Weights, inputs.Shrinks, inputs.Types);
        var quantities = types.Select(type => type.Quantity).ToList();
        var usable = CapacityTotal(types.Select(type => (BigInteger?)type.Usable), quantities);
        var payload = CapacityTotal(types.Select(type => type.Payload), quantities);
        var slots = CapacityTotal(types.Select(type => type.MaxItems), quantities);
        BigInteger?[] guarded = [Total(volumes), Total(weights), usable, payload, slots];
        if (guarded.Any(total => total > MaxBoundSum))
        {
            return null;
        }
        var count = Count(volumes);
        var placeable = count;
        if (types.Count > 0)
        {
            if (!shrinks)
            {
                placeable = BigInteger.Min(placeable, Fit(volumes, usable));
            }
            placeable = BigInteger.Min(placeable, Fit(weights, payload));
            if (slots is { } limit)
            {
                placeable = BigInteger.Min(placeable, limit);
            }
        }
        else
        {
            placeable = 0;
        }
        var opened = ContainerBound(volumes, weights, shrinks, placeable, types);
        ImmutableArray<BigInteger> bound =
        [
            count - placeable,
            opened,
            CostBound(types, opened),
            UnusedBound(volumes, shrinks, placeable, types, opened),
            HeightBound(volumes, shrinks, placeable, types, opened),
        ];
        return bound.Any(value => value > MaxBoundValue) ? null : bound;
    }

    private static BoundContainer Of(ContainerSpec spec)
    {
        var volume = spec.Volume;
        var reserved = PartsPerMillion.Reserve(volume, PartsPerMillion.Of(spec.VoidFillReserveRatio));
        return new BoundContainer(volume, spec.Inner[0] * spec.Inner[1], spec.Inner[2], volume - reserved, spec.CostMinor,
            spec.MaxPayload, Json.OptionalInt(spec.MaxItems, "max_items"), Json.OptionalInt(spec.Quantity, "quantity"));
    }

    private static List<Run> Runs(IEnumerable<Run> runs) => Json.StableSort([.. runs], (left, right) => left.Value.CompareTo(right.Value));

    private static BigInteger Count(List<Run> runs) => runs.Aggregate(BigInteger.Zero, (sum, run) => sum + run.Count);

    private static BigInteger Total(List<Run> runs) => runs.Aggregate(BigInteger.Zero, (sum, run) => sum + (run.Value * run.Count));

    /// <summary>
    /// The sum of value times quantity, or null when it is unbounded: some type sets no limit, or an
    /// unlimited quantity of a type whose limit is positive. A type that holds nothing adds 0.
    /// </summary>
    private static BigInteger? CapacityTotal(IEnumerable<BigInteger?> values, List<BigInteger?> quantities)
    {
        BigInteger total = 0;
        foreach (var (value, quantity) in values.Zip(quantities))
        {
            if (value is not { } declared)
            {
                return null;
            }
            if (quantity is not { } stock)
            {
                if (declared > 0)
                {
                    return null;
                }
                continue;
            }
            total += declared * stock;
        }
        return total;
    }

    /// <summary>How many of the smallest values sum to at most <paramref name="capacity"/>; all of them when unlimited.</summary>
    private static BigInteger Fit(List<Run> runs, BigInteger? capacity)
    {
        if (capacity is not { } limit)
        {
            return Count(runs);
        }
        if (limit < 0)
        {
            return 0;
        }
        BigInteger taken = 0, used = 0;
        foreach (var run in runs)
        {
            var room = run.Value.IsZero ? run.Count : BigInteger.Min(run.Count, Exact.FloorDiv(limit - used, run.Value));
            taken += room;
            used += run.Value * room;
            if (room < run.Count)
            {
                break;
            }
        }
        return taken;
    }

    /// <summary>The sum of the <paramref name="count"/> smallest values.</summary>
    private static BigInteger Smallest(IEnumerable<Run> runs, BigInteger count)
    {
        BigInteger total = 0;
        foreach (var run in runs)
        {
            if (count <= 0)
            {
                break;
            }
            var taken = BigInteger.Min(run.Count, count);
            total += run.Value * taken;
            count -= taken;
        }
        return total;
    }

    private static BigInteger Largest(List<Run> runs, BigInteger count) => Smallest(Enumerable.Reverse(runs), count);

    /// <summary>L1, given L0: the largest capacity of every kind granted to every container.</summary>
    private static BigInteger ContainerBound(List<Run> volumes, List<Run> weights, bool shrinks, BigInteger placed,
        List<BoundContainer> types)
    {
        if (placed <= 0 || types.Count == 0)
        {
            return 0;
        }
        BigInteger bound = 1;
        var largestVolume = types.Max(type => type.Usable);
        if (!shrinks && largestVolume > 0)
        {
            bound = BigInteger.Max(bound, Exact.CeilDiv(Smallest(volumes, placed), largestVolume));
        }
        if (types.All(type => type.Payload is not null) && types.Max(type => type.Payload!.Value) is var payload && payload > 0)
        {
            bound = BigInteger.Max(bound, Exact.CeilDiv(Smallest(weights, placed), payload));
        }
        if (types.All(type => type.MaxItems is not null) && types.Max(type => type.MaxItems!.Value) is var slots && slots > 0)
        {
            bound = BigInteger.Max(bound, Exact.CeilDiv(placed, slots));
        }
        return bound;
    }

    /// <summary>L2: the <paramref name="opened"/> cheapest containers the inventory holds, greedily by cost.</summary>
    private static BigInteger CostBound(List<BoundContainer> types, BigInteger opened)
    {
        BigInteger total = 0;
        foreach (var type in Json.StableSort([.. types], (left, right) => Json.Compare(left.CostMinor, right.CostMinor)))
        {
            if (opened <= 0)
            {
                break;
            }
            var taken = type.Quantity is { } quantity ? BigInteger.Min(quantity, opened) : opened;
            total += Json.Int(type.CostMinor, "cost_minor") * taken;
            opened -= taken;
        }
        return total;
    }

    /// <summary>L3: the summed per-container ppm, less the opened - 1 the ceilings can lose.</summary>
    private static BigInteger UnusedBound(List<Run> volumes, bool shrinks, BigInteger placed, List<BoundContainer> types,
        BigInteger opened)
    {
        var inner = types.Select(type => type.InnerVolume).Where(volume => volume > 0).ToList();
        if (opened <= 0 || shrinks || inner.Count == 0)
        {
            return 0;
        }
        var filled = Exact.CeilDiv(Largest(volumes, placed) * PartsPerMillion.Scale, inner.Min());
        return BigInteger.Max(0, (opened * PartsPerMillion.Scale) - filled - (opened - 1));
    }

    /// <summary>
    /// L4: the placed volume over the widest floor, in the tallest container, less the opened - 1
    /// the per-container floors can lose.
    /// </summary>
    private static BigInteger HeightBound(List<Run> volumes, bool shrinks, BigInteger placed, List<BoundContainer> types,
        BigInteger opened)
    {
        var floors = types.Select(type => type.BaseArea).Where(area => area > 0).ToList();
        var heights = types.Select(type => type.Height).Where(height => height > 0).ToList();
        if (opened <= 0 || shrinks || floors.Count == 0 || heights.Count == 0)
        {
            return 0;
        }
        var required = Exact.CeilDiv(Smallest(volumes, placed), floors.Max());
        return BigInteger.Max(0, Exact.FloorDiv(required * PartsPerMillion.Scale, heights.Max()) - (opened - 1));
    }
}
