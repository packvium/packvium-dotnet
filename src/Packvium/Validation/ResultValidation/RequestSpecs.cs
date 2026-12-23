using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Packvium.Serialization;
using Packvium.Units;

namespace Packvium.Validation.ResultChecks;

/// <summary>The request's item and container types, read independently of the engine's own model. O(request size).</summary>
internal static class RequestSpecs
{
    /// <summary>The six axis-aligned exit directions a placement could be slid out through.</summary>
    public static readonly ImmutableArray<string> ExitDirections = ["+x", "-x", "+y", "-y", "+z", "-z"];

    /// <summary>Python's ASCII whitespace, what <c>str.strip</c> removes from an ASCII name.</summary>
    private static readonly char[] AsciiSpace = [' ', '\t', '\n', '\r', '\v', '\f'];

    /// <summary>Every name the engines read in <c>units.length</c>, stripped and lowered, to the unit it means.</summary>
    private static readonly Dictionary<string, string> RequestLengthUnits = new(System.StringComparer.Ordinal)
    {
        ["mm"] = "mm", ["cm"] = "cm", ["m"] = "m", ["in"] = "in", ["inch"] = "inch", ["inches"] = "inches",
        ["ft"] = "ft", ["tick"] = "tick", ["ticks"] = "ticks", ["millimeter"] = "mm", ["millimeters"] = "mm",
    };

    private static readonly ImmutableArray<JsonValue> UprightRotations = [.. Geometry.Upright.Select(code => (JsonValue)new JsonString(code))];

    private static readonly ImmutableArray<JsonValue> BoxRotations = [.. Geometry.Orientations.Select(code => (JsonValue)new JsonString(code))];

    private static readonly JsonString ConvexHull = new("convex_hull");

    /// <summary>
    /// A field the request schema types boolean: absent or null is its default, and any other
    /// non-boolean is refused, as every engine refuses it, rather than read by truthiness.
    /// </summary>
    public static bool Flag(JsonValue raw, string key, bool fallback, string where) => Json.Get(raw, key) switch
    {
        JsonNull => fallback,
        JsonBool flag => flag.Value,
        _ => throw MalformedResultException.ContractBreak($"{where}.{key} must be a boolean"),
    };

    /// <summary>
    /// <c>units.length</c> as every engine reads it: <c>units</c> or <c>units.length</c> absent or null
    /// is millimetres; a <c>units</c> that is not an object, a key other than <c>length</c> (the first
    /// in code-point order), or a length unit the engines do not know, is refused naming the field
    /// rather than failing inside the arithmetic.
    /// </summary>
    public static string LengthUnit(JsonValue request)
    {
        var units = Json.Get(request, "units");
        if (units is JsonNull)
        {
            return "mm";
        }
        if (units is not JsonObject)
        {
            throw MalformedResultException.ContractBreak("units must be an object");
        }
        var unknown = ((JsonObject)units).Keys.Where(key => key != "length").Order(Packvium.Units.CodePointComparer.Instance)
            .FirstOrDefault();
        if (unknown is not null)
        {
            throw MalformedResultException.ContractBreak($"units.{unknown} is not a known field");
        }
        var length = Json.Get(units, "length");
        if (length is JsonNull)
        {
            return "mm";
        }
        var key = length is JsonString text ? text.Value.Trim(AsciiSpace) : string.Empty;
        if (!key.All(char.IsAscii) || !RequestLengthUnits.TryGetValue(key.ToLowerInvariant(), out var code))
        {
            throw MalformedResultException.ContractBreak("units.length must be one of mm, cm, m, in, ft");
        }
        return code;
    }

    /// <summary>
    /// The codes an item may be placed in: its list, or the six legacy codes, narrowed to the
    /// upright ones under <c>keep_upright</c>. A signed code counts only on a hull -- the engines
    /// refuse it anywhere else -- so a box placed in one reads as a forbidden rotation.
    /// </summary>
    private static ImmutableArray<JsonValue> AllowedRotations(JsonValue raw, bool keepUpright)
    {
        var listed = Json.Get(raw, "allowed_rotations");
        var rotations = listed is JsonNull ? BoxRotations : Json.List(listed, "allowed_rotations");
        if (!Json.PyEquals(Json.Get(raw, "shape_type"), ConvexHull))
        {
            rotations = [.. rotations.Where(code => BoxRotations.Any(box => Json.PyEquals(box, code)))];
        }
        if (keepUpright)
        {
            rotations = [.. rotations.Where(code => UprightRotations.Any(upright => Json.PyEquals(upright, code)))];
        }
        return rotations;
    }

    public static Ordered<ItemSpec> Items(JsonValue request, string unit)
    {
        var items = new Ordered<ItemSpec>();
        var index = 0;
        foreach (var raw in Json.Items(Json.At(request, "items"), "request.items"))
        {
            var where = $"items[{index++}]";
            var keepUpright = Flag(raw, "keep_upright", false, where);
            var stackable = Flag(raw, "stackable", true, where);
            var mustBeOnFloor = Flag(raw, "must_be_on_floor", false, where);
            var rotations = AllowedRotations(raw, keepUpright);
            if (rotations.IsEmpty)
            {
                throw MalformedResultException.ContractBreak($"{where}.allowed_rotations must allow at least one rotation after keep_upright");
            }
            var spec = new ItemSpec
            {
                AllowedRotations = rotations,
                Id = Json.RequireString(Json.At(raw, "id"), "an item id"),
                Dimensions = TickUnits.Dimensions(Json.At(raw, "dimensions"), unit),
                Weight = TickUnits.ToTicks(Json.Field(raw, "weight", new JsonInteger(0)), "g", TickUnits.Weight),
                Quantity = Json.WholeField(raw, "quantity", new JsonInteger(1), where),
                Stackable = stackable,
                MustBeOnFloor = mustBeOnFloor,
                MaxTopLoad = Measured(raw, "max_top_load", "g", TickUnits.Weight),
                MinimumSupportRatio = TickUnits.RatioOf(Json.Field(raw, "minimum_support_ratio", new JsonInteger(0))),
                Tags = TagSet.Of(Json.Field(raw, "tags", Json.EmptyList), "tags"),
                EligibleContainerTags = TagSet.Of(Json.Field(raw, "eligible_container_tags", Json.EmptyList), "eligible_container_tags"),
                MaxStackedItems = Json.WholeField(raw, "max_stacked_items", JsonNull.Instance, where),
                GroundContactRule = Json.Get(raw, "ground_contact_rule"),
                NestingHeight = Measured(raw, "nesting_height", unit, TickUnits.Length),
                IncompatibleTags = TagSet.Of(Json.Field(raw, "incompatible_tags", Json.EmptyList), "incompatible_tags"),
                StopIndex = Json.WholeField(raw, "stop_index", JsonNull.Instance, where),
                Value = Json.WholeField(raw, "value", JsonNull.Instance, where),
                ShapeType = Json.Get(raw, "shape_type", new JsonString("rigid_cuboid")),
                HullVertices = Hull(raw, unit),
                CompressionRatioPpm = Json.Get(raw, "compression_ratio") is JsonNull ? null
                    // The solvers' ratio rule, applied once: floor(ratio * 1000000 + 0.5) on the double.
                    : PartsPerMillion.Of(TickUnits.RatioOf(Json.Get(raw, "compression_ratio"))),
                MaxCompressionPressureKpa = Json.Get(raw, "max_compression_pressure_kpa"),
                StackingGroup = Json.Get(raw, "stacking_group"),
                AcceptsStackingGroups = Json.Truthy(Json.Get(raw, "accepts_stacking_groups"))
                    ? TagSet.Of(Json.Get(raw, "accepts_stacking_groups"), "accepts_stacking_groups")
                    : TagSet.Empty,
            };
            items.Set(spec.Id, spec);
        }
        return items;
    }

    public static Ordered<ContainerSpec> Containers(JsonValue request, string unit)
    {
        var containers = new Ordered<ContainerSpec>();
        foreach (var raw in Json.Items(Json.At(request, "containers"), "request.containers"))
        {
            var outer = Json.Get(raw, "outer_dimensions");
            var machine = Json.Get(raw, "made_to_measure");
            var boundary = Json.Get(raw, "deformable_boundary");
            var flatBag = boundary is not JsonNull;
            var standing = flatBag && Json.Get(boundary, "orientation") is JsonString { Value: "standing" };
            var obstacles = Obstacles(raw, unit);
            var axles = Axles(raw, unit);
            var declared = TickUnits.Dimensions(Json.At(raw, "inner_dimensions"), unit);
            if (standing)
            {
                declared = [declared[1], declared[2], declared[0]];
            }
            var (inner, deck) = FrameAndDeck(declared, Json.Get(raw, "pallet_overhang_limit"), unit);
            var spec = new ContainerSpec
            {
                Obstacles = obstacles,
                Axles = axles,
                Id = Json.At(raw, "id"),
                Inner = inner,
                AccessDirections = AccessDirections(raw),
                Outer = outer is JsonNull ? null : TickUnits.Dimensions(outer, unit),
                CostMinor = Json.WholeField(raw, "cost_minor", new JsonInteger(0), "container"),
                MaxPayload = Measured(raw, "max_payload", "g", TickUnits.Weight),
                MaxItems = Json.WholeField(raw, "max_items", JsonNull.Instance, "container"),
                Quantity = Json.WholeField(raw, "quantity", JsonNull.Instance, "container"),
                Tags = TagSet.Of(Json.Field(raw, "tags", Json.EmptyList), "tags"),
                TagLimits = TagLimits(raw),
                VoidFillReserveRatio = TickUnits.RatioOf(Json.Field(raw, "void_fill_reserve_ratio", new JsonInteger(0))),
                TareWeight = TickUnits.ToTicks(Json.Field(raw, "tare_weight", new JsonInteger(0)), "g", TickUnits.Weight),
                MaxStackDensity = Measured(raw, "max_stack_density", "g", TickUnits.Weight),
                RateTable = RateTable(Json.Get(raw, "rate_table")),
                FlatBag = flatBag,
                SideGusset = Gusset(boundary, "side_gusset_depth", unit),
                BottomGusset = Gusset(boundary, "bottom_gusset_depth", unit),
                Standing = standing,
                ReportsAchievedExtent = flatBag || machine is not JsonNull || deck is not null,
                MadeToMeasure = machine is JsonNull ? null : Machine(machine, unit),
                Deck = deck,
            };
            containers.Set(spec.Id, spec);
        }
        return containers;
    }

    /// <summary>A gusseted bag's side or bottom gusset depth in ticks, else 0.</summary>
    private static BigInteger Gusset(JsonValue boundary, string name, string unit) =>
        boundary is JsonNull || Json.Get(boundary, name) is var depth && depth is JsonNull
            ? BigInteger.Zero
            : TickUnits.ToTicks(depth, unit, TickUnits.Length);

    /// <summary>A pallet's solving frame and the deck inside it, else the declared size and no deck.</summary>
    private static (ImmutableArray<BigInteger> Inner, DeckSpec? Deck) FrameAndDeck(ImmutableArray<BigInteger> declared, JsonValue limit, string unit)
    {
        if (limit is JsonNull)
        {
            return (declared, null);
        }
        var overhangX = TickUnits.ToTicks(Json.At(limit, "length"), unit, TickUnits.Length);
        var overhangY = TickUnits.ToTicks(Json.At(limit, "width"), unit, TickUnits.Length);
        return ([declared[0] + 2 * overhangX, declared[1] + 2 * overhangY, declared[2]],
            new DeckSpec(overhangX, overhangY, declared[0], declared[1]));
    }

    /// <summary><c>None if raw.get(key) is None else to_ticks(...)</c>.</summary>
    private static BigInteger? Measured(JsonValue raw, string key, string unit, UnitTable table) =>
        Json.Get(raw, key) is var value && value is JsonNull ? null : TickUnits.ToTicks(value, unit, table);


    private static ImmutableArray<TickVector>? Hull(JsonValue raw, string unit)
    {
        var declared = Json.Get(raw, "hull_vertices");
        if (declared is JsonNull)
        {
            return null;
        }
        return [.. Json.Items(declared, "hull_vertices").Select(vertex => new TickVector(
            TickUnits.ToTicks(Json.At(vertex, "x"), unit, TickUnits.Length),
            TickUnits.ToTicks(Json.At(vertex, "y"), unit, TickUnits.Length),
            TickUnits.ToTicks(Json.At(vertex, "z"), unit, TickUnits.Length)))];
    }

    /// <summary>A rate table with its two lists held to the list shape the engines admit (F-13).</summary>
    private static JsonValue RateTable(JsonValue table)
    {
        if (table is JsonObject)
        {
            Json.List(Json.Get(table, "weight_brackets_g"), "rate_table.weight_brackets_g");
            Json.List(Json.Get(table, "prices_minor"), "rate_table.prices_minor");
        }
        return table;
    }

    /// <summary>The declared exit directions, kept in <see cref="ExitDirections"/> order.</summary>
    private static ImmutableArray<string> AccessDirections(JsonValue raw)
    {
        var declared = Json.List(Json.Field(raw, "access_directions", Json.EmptyList), "access_directions");
        foreach (var direction in declared)
        {
            Json.HashKey(direction);
        }
        return [.. ExitDirections.Where(direction => declared.Any(named => Json.IsText(named, direction)))];
    }

    private static ImmutableArray<Cuboid> Obstacles(JsonValue raw, string unit)
    {
        var boxes = ImmutableArray.CreateBuilder<Cuboid>();
        foreach (var obstacle in Json.Items(Json.Field(raw, "obstacles", Json.EmptyList), "obstacles"))
        {
            var additional = Json.Items(Json.Field(obstacle, "additional_boxes", Json.EmptyList), "additional_boxes");
            foreach (var component in additional.Insert(0, obstacle))
            {
                var origin = Json.Get(component, "origin", Json.EmptyObject);
                var sides = TickUnits.Dimensions(Json.At(component, "dimensions"), unit);
                boxes.Add(new Cuboid(
                    TickUnits.ToTicks(Json.Get(origin, "x", new JsonInteger(0)), unit, TickUnits.Length),
                    TickUnits.ToTicks(Json.Get(origin, "y", new JsonInteger(0)), unit, TickUnits.Length),
                    TickUnits.ToTicks(Json.Get(origin, "z", new JsonInteger(0)), unit, TickUnits.Length),
                    sides[0], sides[1], sides[2]));
            }
        }
        return boxes.ToImmutable();
    }

    /// <summary><c>{str(tag): int(limit)}</c>, sorted by tag as the reference iterates it.</summary>
    private static ImmutableArray<KeyValuePair<string, BigInteger>> TagLimits(JsonValue raw)
    {
        if (Json.Field(raw, "tag_limits", Json.EmptyObject) is not JsonObject declared)
        {
            throw MalformedResultException.ShapeBreak("tag_limits must be an object");
        }
        return [.. declared.Members
            .Select(member => new KeyValuePair<string, BigInteger>(member.Key, Json.PyInt(member.Value, "tag_limits")))
            .OrderBy(limit => limit.Key, CodePointComparer.Instance)];
    }

    private static ImmutableArray<Axle>? Axles(JsonValue raw, string unit)
    {
        var declared = Json.Get(raw, "axles");
        if (declared is JsonNull)
        {
            return null;
        }
        return [.. Json.Items(declared, "axles").Select(axle => new Axle(
            TickUnits.ToTicks(Json.At(axle, "position"), unit, TickUnits.Length),
            Measured(axle, "max_load", "g", TickUnits.Weight)))];
    }

    private static MachineSpec Machine(JsonValue raw, string unit)
    {
        ImmutableArray<BigInteger> Sides(string name) =>
            Json.Get(raw, name) is var value && value is JsonNull ? [0, 0, 0] : TickUnits.Dimensions(value, unit);

        var price = Json.Get(raw, "cost_per_square_metre_minor");
        var tare = Json.Get(raw, "tare_per_square_metre");
        return new MachineSpec(
            Sides("minimum"),
            Sides("increment"),
            Json.Truthy(price) ? price : new JsonInteger(0),
            tare is JsonNull ? BigInteger.Zero : TickUnits.ToTicks(tare, "g", TickUnits.Weight),
            Sides("outer_allowance"));
    }
}
