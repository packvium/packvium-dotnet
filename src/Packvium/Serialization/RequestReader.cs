using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Packvium.Constraints;
using Packvium.Domain;
using Packvium.Units;

namespace Packvium.Serialization;

/// <summary>A request read into domain objects, plus what the result writer needs from it.</summary>
public sealed record PackingCall(
    PackingConfig Configuration,
    ImmutableArray<IPlacementConstraint> PlacementConstraints,
    ImmutableArray<Item> Items,
    ImmutableArray<Container> Containers,
    ImmutableArray<FixedPlacement> FixedPlacements,
    ImmutableArray<JsonObject> CatalogVersionsUsed,
    string OutputLengthUnit,
    string OutputWeightUnit,
    string? Currency = null)
{
    /// <summary>The 1.9 signature: a call that declares no currency.</summary>
    public PackingCall(PackingConfig Configuration, ImmutableArray<IPlacementConstraint> PlacementConstraints,
        ImmutableArray<Item> Items, ImmutableArray<Container> Containers, ImmutableArray<FixedPlacement> FixedPlacements,
        ImmutableArray<JsonObject> CatalogVersionsUsed, string OutputLengthUnit, string OutputWeightUnit)
        : this(Configuration, PlacementConstraints, Items, Containers, FixedPlacements, CatalogVersionsUsed,
            OutputLengthUnit, OutputWeightUnit, null)
    {
    }

    /// <summary>The 1.9 deconstruction, the eight fields before <see cref="Currency"/>.</summary>
    public void Deconstruct(out PackingConfig Configuration, out ImmutableArray<IPlacementConstraint> PlacementConstraints,
        out ImmutableArray<Item> Items, out ImmutableArray<Container> Containers,
        out ImmutableArray<FixedPlacement> FixedPlacements, out ImmutableArray<JsonObject> CatalogVersionsUsed,
        out string OutputLengthUnit, out string OutputWeightUnit)
    {
        Configuration = this.Configuration;
        PlacementConstraints = this.PlacementConstraints;
        Items = this.Items;
        Containers = this.Containers;
        FixedPlacements = this.FixedPlacements;
        CatalogVersionsUsed = this.CatalogVersionsUsed;
        OutputLengthUnit = this.OutputLengthUnit;
        OutputWeightUnit = this.OutputWeightUnit;
    }
}

/// <summary>
/// The JSON adapter, up to the point it hands domain objects to the packer. It reads every
/// field in the order every Packvium engine reads it, so the first refusal is the same one.
/// </summary>
public static class RequestReader
{
    private static readonly JsonObject Empty = new([]);

    /// <summary>
    /// Reads a JSON request. A request that is not one any engine may answer is refused with an
    /// <see cref="InvalidRequestException"/> (or its subclass <see cref="FixedPlacementException"/>)
    /// naming the bad value: the schema's rules first, then whatever building the model refuses.
    /// </summary>
    public static PackingCall Read(JsonValue document)
    {
        if (document is not JsonObject raw)
        {
            throw new InvalidRequestException("wrong_type", string.Empty, "must be an object");
        }
        UnsupportedFields.Reject(raw);
        RequestRules.Check(raw);
        var data = WithoutNullOptionals(raw);
        try
        {
            return Build(data);
        }
        catch (ObjectRefusal refusal)
        {
            // A model's own refusal names a reason for the object API; the rule table did not
            // name this value, and every engine reports that as invalid_value with no field.
            throw new InvalidRequestException("invalid_value", string.Empty, refusal.Detail);
        }
        catch (Exception error) when (IsUnnamedRefusal(error))
        {
            throw new InvalidRequestException("invalid_value", string.Empty, error.Message);
        }
    }

    /// <summary>
    /// Whatever the rule table did not name still reaches the caller as a request error. Only
    /// building the model runs inside this, never the solve, so a solver defect is never dressed
    /// up as the caller's mistake; an error that already carries its own code passes unchanged.
    /// </summary>
    private static bool IsUnnamedRefusal(Exception error) =>
        error is (ArgumentException or ArithmeticException or FormatException or KeyNotFoundException or InvalidCastException)
            and not InvalidRequestException and not InvalidDirectionException;

    private static PackingCall Build(JsonObject data)
    {
        var unit = PythonCoercion.Str(PythonCoercion.Object(data.GetPresent("units") ?? Empty).Get("length")
                                      ?? new JsonString("mm"));
        var configuration = ReadConfiguration(PythonCoercion.Object(data.GetPresent("configuration") ?? Empty), unit);
        var references = CatalogVersionsUsed(data.Get("catalog_versions_used") ?? new JsonArray([]));
        // Rules compile into the constraint pipeline, so an illegal candidate is refused during
        // search rather than filtered out of a finished answer.
        var policy = PolicyReader.Read(data.Get("policy"));
        var items = PythonCoercion.Iterate(data.Require("items"))
            .Select(raw => ReadItem(PythonCoercion.Object(raw), unit)).ToImmutableArray();
        var containers = PythonCoercion.Iterate(data.Require("containers"))
            .Select(raw => ReadContainer(PythonCoercion.Object(raw), unit)).ToImmutableArray();
        var fixedPlacements = FixedPlacementShapes.Read(data.Get("fixed_placements"), unit,
            FixedPlacementShapes.HullItemTypes(data.Get("items")));
        var output = PythonCoercion.Object(data.Get("output") ?? Empty);
        return new PackingCall(configuration, policy.Constraints(), items, containers, fixedPlacements, references,
            output.GetPresent("length_unit") is { } lengthUnit ? PythonCoercion.Str(lengthUnit) : Units.Length.OutputCode(unit),
            output.GetPresent("weight_unit") is { } weightUnit ? PythonCoercion.Str(weightUnit) : "g",
            (data.GetPresent("currency") as JsonString)?.Value);
    }

    /// <summary>
    /// The request with every null optional removed, where the rule table already treats null as
    /// absent: the model builders take their defaults from a missing key. Only the request's own
    /// records are cleaned -- <c>metadata</c> and the like are echoed back and keep their nulls.
    /// </summary>
    internal static JsonObject WithoutNullOptionals(JsonObject data)
    {
        var request = WithoutNulls(data);
        // units.length: null is millimetres and output.length_unit: null the request's unit.
        foreach (var key in (ReadOnlySpan<string>)["units", "output", "configuration"])
        {
            if (request.Get(key) is JsonObject block && WithoutNulls(block) is var cleaned && !ReferenceEquals(cleaned, block))
            {
                request = request.With(key, cleaned);
            }
        }
        if (request.Get("configuration") is JsonObject configuration
            && configuration.Get("effort_budget") is JsonObject effort && WithoutNulls(effort) is var budget
            && !ReferenceEquals(budget, effort))
        {
            request = request.With("configuration", configuration.With("effort_budget", budget));
        }
        // The rule table has already required both lists and every entry in them to be objects.
        foreach (var key in (ReadOnlySpan<string>)["items", "containers"])
        {
            var entries = (JsonArray)request.Require(key);
            ImmutableArray<JsonValue> cleaned = [.. entries.Items.Select(entry => (JsonValue)RecordWithoutNulls((JsonObject)entry))];
            if (!cleaned.Select((entry, index) => ReferenceEquals(entry, entries.Items[index])).All(same => same))
            {
                request = request.With(key, new JsonArray(cleaned));
            }
        }
        return request;
    }

    private static JsonObject RecordWithoutNulls(JsonObject entry)
    {
        var record = WithoutNulls(entry);
        return record.Get("rate_table") is JsonObject table && WithoutNulls(table) is var cleaned && !ReferenceEquals(cleaned, table)
            ? record.With("rate_table", cleaned)
            : record;
    }

    /// <summary>The record without its null members; the record itself when it has none, so a clean request is not copied.</summary>
    private static JsonObject WithoutNulls(JsonObject record) =>
        record.Members.Any(member => member.Value is JsonNull)
            ? new JsonObject(record.Members.Where(member => member.Value is not JsonNull))
            : record;

    /// <summary>
    /// A boolean field as written, null or absent read as its default. Never cast: a truthiness
    /// reading would take <c>"no"</c> as yes, so anything but a boolean is the model's refusal.
    /// </summary>
    private static bool Flag(JsonObject raw, string name, bool fallback) => raw.GetPresent(name) switch
    {
        null => fallback,
        JsonBool flag => flag.Value,
        _ => throw new ObjectRefusal("wrong_type", $"{name} must be a boolean"),
    };

    internal static PackingConfig ReadConfiguration(JsonObject cfg, string unit)
    {
        var profile = SolverProfiles.Parse(StrictString(cfg.Get("solver_profile") ?? new JsonString("balanced")));
        var quality = profile == SolverProfile.Quality;
        return new PackingConfig(
            profile,
            timeLimitMs: IntOr(cfg, "time_limit_ms", 1000),
            topK: IntOr(cfg, "alternatives", 3),
            seed: IntOr(cfg, "seed", 42),
            maxContainers: PythonCoercion.RawInt(cfg.Get("max_containers")),
            clearance: Measures.Length(cfg.Get("clearance") ?? new JsonInteger(0), unit),
            minimumSupportRatio: PythonCoercion.Float(cfg.Get("minimum_support_ratio") ?? new JsonInteger(0)),
            exactItemLimit: IntOr(cfg, "exact_item_limit", 7),
            multiStartOrders: IntOr(cfg, "multi_start_orders", 8),
            maxCandidatesPerItem: IntOr(cfg, "max_candidates_per_item", quality ? 16 : 1),
            maxCandidatePoints: IntOr(cfg, "max_candidate_points", 4096),
            solvers: PythonCoercion.StringMembers(cfg.Get("solvers") ?? new JsonArray([])).ToImmutableArray(),
            objective: PythonCoercion.Str(cfg.Get("objective") ?? new JsonString("default")),
            effortBudget: ReadEffortBudget(cfg.GetPresent("effort_budget")),
            dimensionalWeightDivisor: PythonCoercion.RawInt(cfg.Get("dimensional_weight_divisor")),
            dimensionalWeightLengthUnit: PythonCoercion.Str(cfg.Get("dimensional_weight_length_unit") ?? new JsonString("in")),
            dimensionalWeightWeightUnit: PythonCoercion.Str(cfg.Get("dimensional_weight_weight_unit") ?? new JsonString("lb")),
            requirePlacementCoordinates: Flag(cfg, "require_placement_coordinates", true),
            containerPlanBeamWidth: IntOr(cfg, "container_plan_beam_width", quality ? 16 : 1),
            containerPlanNodeLimit: IntOr(cfg, "container_plan_node_limit", quality ? 100_000 : 1));
    }

    private static EffortBudget? ReadEffortBudget(JsonValue? raw)
    {
        if (raw is null)
        {
            return null;
        }
        var budget = PythonCoercion.Object(raw);
        return new EffortBudget(
            PythonCoercion.RawInt(budget.Get("max_candidates_evaluated")),
            PythonCoercion.RawInt(budget.Get("max_placement_attempts")),
            PythonCoercion.RawInt(budget.Get("max_search_nodes")),
            PythonCoercion.RawInt(budget.Get("max_restarts")));
    }

    /// <summary>One <c>items[]</c> entry, read as every engine reads it; the lock layer sizes its reservations with it.</summary>
    internal static Item ReadItem(JsonObject raw, string unit)
    {
        var rotations = raw.Get("allowed_rotations") is { } authored
            ? PythonCoercion.Iterate(authored).Select(value => Rotations.Parse(StrictString(value))).ToImmutableArray()
            : Rotations.All;
        return new Item(
            PythonCoercion.Str(raw.Require("id")),
            Measures.Dimensions(raw.Require("dimensions"), unit),
            Measures.Weight(raw.Get("weight") ?? new JsonInteger(0)),
            quantity: checked((int)PythonCoercion.Int(raw.Get("quantity") ?? new JsonInteger(1))),
            allowedRotations: rotations,
            keepUpright: Flag(raw, "keep_upright", false),
            stackable: Flag(raw, "stackable", true),
            mustBeOnFloor: Flag(raw, "must_be_on_floor", false),
            maxTopLoad: raw.GetPresent("max_top_load") is { } topLoad ? Measures.Weight(topLoad) : null,
            maxStackedItems: PythonCoercion.RawInt(raw.Get("max_stacked_items")),
            minimumSupportRatio: PythonCoercion.Float(raw.Get("minimum_support_ratio") ?? new JsonInteger(0)),
            group: OptionalString(raw.Get("group")),
            tags: PythonCoercion.TagMembers(raw.Get("tags") ?? new JsonArray([])),
            incompatibleTags: PythonCoercion.TagMembers(raw.Get("incompatible_tags") ?? new JsonArray([])),
            priority: PythonCoercion.Int(raw.Get("priority") ?? new JsonInteger(0)),
            eligibleContainerTags: PythonCoercion.TagMembers(raw.Get("eligible_container_tags") ?? new JsonArray([])),
            groundContactRule: OptionalString(raw.Get("ground_contact_rule")),
            metadata: Metadata(raw.Get("metadata")),
            nestingHeight: raw.GetPresent("nesting_height") is { } nesting ? Measures.Length(nesting, unit) : null,
            stopIndex: PythonCoercion.RawInt(raw.Get("stop_index")),
            value: PythonCoercion.RawInt(raw.Get("value")),
            shapeType: ShapeTypes.Parse(StrictString(raw.Get("shape_type") ?? new JsonString("rigid_cuboid"))),
            hullVertices: raw.GetPresent("hull_vertices") is { } vertices ? HullVertices(vertices, unit) : null,
            compressionRatioPpm: raw.GetPresent("compression_ratio") is { } ratio
                ? Compression.RatioToPpm(PythonCoercion.Float(ratio))
                : null,
            maxCompressionPressureKpa: PythonCoercion.RawInt(raw.Get("max_compression_pressure_kpa")),
            stackingGroup: OptionalString(raw.Get("stacking_group")),
            acceptsStackingGroups: PythonCoercion.StringMembers(raw.Get("accepts_stacking_groups") ?? new JsonArray([])));
    }

    /// <summary>
    /// Vertices cross the wire as non-negative offsets, read through <see cref="Units.Length"/>. A
    /// coordinate past the 64-bit tick range is held as a stand-in above the hull coordinate limit,
    /// equal stand-ins for equal values, so the hull's own rules refuse it exactly as they refuse the
    /// value itself. O(vertices).
    /// </summary>
    private static ImmutableArray<Vertex> HullVertices(JsonValue raw, string unit)
    {
        var beyondRange = new Dictionary<System.Numerics.BigInteger, long>();
        long Coordinate(JsonObject vertex, string axis)
        {
            try
            {
                return Measures.Length(vertex.Require(axis), unit).Ticks;
            }
            catch (TickRangeException error) when (error.Ticks is { } ticks)
            {
                if (!beyondRange.TryGetValue(ticks, out var standIn))
                {
                    beyondRange[ticks] = standIn = long.MaxValue - beyondRange.Count;
                }
                return standIn;
            }
        }
        return [.. PythonCoercion.Iterate(raw).Select(value =>
        {
            var vertex = Subscriptable(value);
            return new Vertex(Coordinate(vertex, "x"), Coordinate(vertex, "y"), Coordinate(vertex, "z"));
        })];
    }

    /// <summary><c>vertex["x"]</c> on a value that is not a mapping, refused with Python's own text.</summary>
    private static JsonObject Subscriptable(JsonValue value) => value switch
    {
        JsonObject vertex => vertex,
        JsonString => throw new ArgumentException("string indices must be integers, not 'str'"),
        JsonArray => throw new ArgumentException("list indices must be integers or slices, not str"),
        _ => throw new ArgumentException($"'{PythonCoercion.TypeName(value)}' object is not subscriptable"),
    };

    private static AxisAlignedBox Box(JsonObject raw, string unit)
    {
        // A null origin, and a null coordinate in one, is zero.
        var origin = PythonCoercion.Object(raw.GetPresent("origin") ?? Empty);
        var zero = new JsonInteger(0);
        return new AxisAlignedBox(
            new Point(Measures.Length(origin.GetPresent("x") ?? zero, unit).Ticks,
                Measures.Length(origin.GetPresent("y") ?? zero, unit).Ticks, Measures.Length(origin.GetPresent("z") ?? zero, unit).Ticks),
            Measures.Dimensions(raw.Require("dimensions"), unit));
    }

    internal static Container ReadContainer(JsonObject raw, string unit)
    {
        var obstacles = PythonCoercion.Iterate(raw.Get("obstacles") ?? new JsonArray([])).Select(value =>
        {
            var obstacle = PythonCoercion.Object(value);
            // `str()` of whatever the id is: no rule types it, and it never reaches a result.
            return new Obstacle(PythonRepr.Str(obstacle.Require("id")), Box(obstacle, unit),
                PythonCoercion.Iterate(obstacle.GetPresent("additional_boxes") ?? new JsonArray([]))
                    .Select(box => Box(PythonCoercion.Object(box), unit)).ToImmutableArray());
        }).ToImmutableArray();
        var container = new Container(
            PythonCoercion.Str(raw.Require("id")),
            Measures.Dimensions(raw.Require("inner_dimensions"), unit),
            outerDimensions: raw.GetPresent("outer_dimensions") is { } outer ? Measures.Dimensions(outer, unit) : null,
            tareWeight: Measures.Weight(raw.Get("tare_weight") ?? new JsonInteger(0)),
            maxPayload: raw.GetPresent("max_payload") is { } payload ? Measures.Weight(payload) : null,
            costMinor: PythonCoercion.Int(raw.Get("cost_minor") ?? new JsonInteger(0)),
            rateTable: raw.GetPresent("rate_table") is { } table ? ReadRateTable(PythonCoercion.Object(table)) : null,
            quantity: HeldQuantity(raw, out var statedQuantity),
            obstacles: obstacles,
            tags: PythonCoercion.TagMembers(raw.Get("tags") ?? new JsonArray([])),
            maxItems: raw.GetPresent("max_items") is { } maxItems ? PythonCoercion.Int(maxItems) : null,
            voidFillReserveRatio: PythonCoercion.Float(raw.Get("void_fill_reserve_ratio") ?? new JsonInteger(0)),
            tagLimits: PythonCoercion.Object(raw.Get("tag_limits") ?? Empty).Members
                .Select(member => new KeyValuePair<string, long>(member.Key, PythonCoercion.Int(member.Value)))
                .ToImmutableArray(),
            metadata: Metadata(raw.Get("metadata")),
            maxStackDensity: raw.GetPresent("max_stack_density") is { } density ? Measures.Weight(density) : null,
            axles: raw.GetPresent("axles") is { } axles ? ReadAxles(axles, unit) : null,
            accessDirections: PythonCoercion.StringMembers(raw.Get("access_directions") ?? new JsonArray([])),
            deformableBoundary: raw.GetPresent("deformable_boundary") is { } boundary
                ? PythonCoercion.Str(PythonCoercion.Object(boundary).Require("kind"))
                : null,
            madeToMeasure: raw.GetPresent("made_to_measure") is { } machine
                ? ReadMadeToMeasure(PythonCoercion.Object(machine), unit)
                : null,
            palletOverhangLimit: raw.GetPresent("pallet_overhang_limit") is { } limit
                ? ReadOverhangLimit(PythonCoercion.Object(limit), unit)
                : null,
            sideGussetDepth: GussetDepth(raw, "side_gusset_depth", unit),
            bottomGussetDepth: GussetDepth(raw, "bottom_gusset_depth", unit),
            bagOrientation: raw.GetPresent("deformable_boundary") is JsonObject boundaryObject
                            && boundaryObject.GetPresent("orientation") is { } orientation
                ? PythonCoercion.Str(orientation)
                : FlatBag.Flat);
        return statedQuantity is > int.MaxValue ? container.WithExactQuantity(statedQuantity) : container;
    }

    /// <summary>
    /// A container type's quantity as an <see cref="int"/>, held there past its range, and as stated:
    /// the rules admit up to 2^53 - 1, which the admission ceilings and the bound read exactly.
    /// </summary>
    private static int? HeldQuantity(JsonObject raw, out long? stated)
    {
        stated = raw.GetPresent("quantity") is { } quantity ? PythonCoercion.Int(quantity) : null;
        return stated is { } value ? (int)Math.Clamp(value, int.MinValue, int.MaxValue) : null;
    }

    private static Length? GussetDepth(JsonObject container, string name, string unit) =>
        container.GetPresent("deformable_boundary") is JsonObject bag && bag.GetPresent(name) is { } depth
            ? Measures.Length(depth, unit)
            : null;

    private static OverhangLimit ReadOverhangLimit(JsonObject raw, string unit) =>
        new(Measures.Length(raw.Require("length"), unit), Measures.Length(raw.Require("width"), unit));

    /// <summary>A <c>made_to_measure</c> block: an absent or null axis triple reads as zero, an absent price as none.</summary>
    private static MadeToMeasure ReadMadeToMeasure(JsonObject raw, string unit)
    {
        Triple Sides(string name)
        {
            if (raw.GetPresent(name) is not { } value)
            {
                return default;
            }
            var sides = PythonCoercion.Object(value);
            return new Triple(Measures.Length(sides.Require("length"), unit).Ticks,
                Measures.Length(sides.Require("width"), unit).Ticks, Measures.Length(sides.Require("height"), unit).Ticks);
        }
        var price = raw.GetPresent("cost_per_square_metre_minor") is { } cost
            ? PythonCoercion.Int(cost)
            : 0;
        return new MadeToMeasure(Sides("minimum"), Sides("increment"), price,
            raw.GetPresent("tare_per_square_metre") is { } tare ? Measures.Weight(tare).Ticks : 0, Sides("outer_allowance"));
    }

    private static RateTable ReadRateTable(JsonObject raw) => new(
        PythonCoercion.Iterate(raw.Require("weight_brackets_g")).Select(PythonCoercion.Int),
        PythonCoercion.Iterate(raw.Require("prices_minor")).Select(PythonCoercion.Int),
        PythonCoercion.Int(raw.Get("minimum_charge_minor") ?? new JsonInteger(0)),
        PythonCoercion.Int(raw.Get("fuel_surcharge_permille") ?? new JsonInteger(0)),
        raw.GetPresent("currency") is JsonString currency ? currency.Value : null);

    private static (Axle Front, Axle Rear) ReadAxles(JsonValue raw, string unit)
    {
        var pair = PythonCoercion.Iterate(raw).ToList();
        if (pair.Count != 2)
        {
            throw new ArgumentException(pair.Count < 2
                ? $"not enough values to unpack (expected 2, got {pair.Count})"
                : "too many values to unpack (expected 2)");
        }
        return (ReadAxle(PythonCoercion.Object(pair[0]), unit), ReadAxle(PythonCoercion.Object(pair[1]), unit));
    }

    private static Axle ReadAxle(JsonObject raw, string unit) => new(
        Measures.Length(raw.Require("position"), unit),
        raw.GetPresent("max_load") is { } maxLoad ? Measures.Weight(maxLoad) : null);

    /// <summary>The reference validates the shape of every catalog reference and keeps it verbatim.</summary>
    private static ImmutableArray<JsonObject> CatalogVersionsUsed(JsonValue raw)
    {
        if (raw is not JsonArray array)
        {
            throw new ArgumentException("catalog_versions_used must be an array");
        }
        string[] required = ["catalog_id", "effective_at", "resolved_at", "version"];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var references = ImmutableArray.CreateBuilder<JsonObject>();
        for (var index = 0; index < array.Items.Length; index++)
        {
            if (array.Items[index] is not JsonObject reference
                || !reference.Keys.Order(StringComparer.Ordinal).SequenceEqual(required))
            {
                throw new ArgumentException(
                    $"catalog_versions_used[{index}] must contain exactly ['catalog_id', 'effective_at', 'resolved_at', 'version']");
            }
            if (reference.Require("catalog_id") is not JsonString { Value.Length: > 0 } catalogId)
            {
                throw new ArgumentException($"catalog_versions_used[{index}].catalog_id must be non-empty");
            }
            if (!seen.Add(catalogId.Value))
            {
                throw new ArgumentException(
                    $"catalog_versions_used contains ambiguous duplicate '{catalogId.Value}'");
            }
            var admitted = reference;
            foreach (var (field, minimum) in (ReadOnlySpan<(string, int)>)[("version", 1), ("effective_at", 0), ("resolved_at", 0)])
            {
                var given = reference.Require(field);
                var number = JsonValues.WholeNumber(given) ?? (given as JsonInteger)?.Value;
                if (number is not { } value || value < minimum)
                {
                    throw new ArgumentException($"catalog_versions_used[{index}].{field} must be >= {minimum}");
                }
                if (value > long.MaxValue)
                {
                    throw new ArgumentException($"catalog_versions_used[{index}].{field} must be <= {long.MaxValue}");
                }
                admitted = admitted.With(field, new JsonInteger(value));
            }
            references.Add(admitted);
        }
        return references.ToImmutable();
    }

    private static long IntOr(JsonObject raw, string key, long fallback) =>
        raw.Get(key) is { } value ? PythonCoercion.Int(value) : fallback;

    /// <summary>A value an enum constructor reads: only a string equal to a member's value is one.</summary>
    private static string StrictString(JsonValue value) =>
        value is JsonString text
            ? text.Value
            : throw new ArgumentException($"{PythonJson.Dumps(value, sortKeys: false)} is not a valid value");

    private static string? OptionalString(JsonValue? value) => value switch
    {
        null or JsonNull => null,
        JsonString text => text.Value,
        _ => throw new ArgumentException($"a {PythonCoercion.TypeName(value)} is not accepted where a string is expected"),
    };

    private static FrozenDictionary<string, object?>? Metadata(JsonValue? value) => value switch
    {
        null => null,
        JsonObject obj => obj.Members.ToFrozenDictionary(member => member.Key, member => (object?)member.Value, StringComparer.Ordinal),
        _ => throw new ArgumentException("metadata must be an object"),
    };
}
