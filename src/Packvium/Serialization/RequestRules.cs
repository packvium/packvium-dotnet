using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Packvium.Domain;
using Packvium.Units;

namespace Packvium.Serialization;

/// <summary>
/// The request schema's rules over the raw JSON, before any model is built: the first violation wins, in the order every engine
/// follows -- units, output, currency, configuration, each item, item ids, each container, container ids -- and is refused with an
/// <see cref="InvalidRequestException"/> naming its reason, pointer and fixed detail. Every schema
/// <c>minimum</c> is a floor and no length or weight is negative. O(size of the request).
/// </summary>
public static class RequestRules
{
    private static readonly string[] SolverProfileNames = ["fast", "balanced", "quality", "exact_small"];

    private static readonly string[] ObjectiveNames =
        ["default", "lowest_cost", "shipping_cost", "lowest_landed_cost", "open_dimension_height", "maximum_value",
        "maximum_volume"];

    private static readonly string[] AccessDirectionNames = ["+x", "-x", "+y", "-y", "+z", "-z"];

    // The schema's closed vocabularies, each refused as not_allowed at its own pointer.
    private static readonly string[] SolverNames =
        ["grid", "extreme_points", "homogeneous_blocks", "layer", "maximal_spaces", "exact_small"];

    private static readonly string[] LengthUnitCodes = [.. Units.Length.Codes];

    private static readonly string[] WeightUnitCodes = [.. Units.Weight.Codes];

    private static readonly string[] GroundContactRuleNames = ["free", "covered", "single", "multiple"];

    private static readonly string[] ShapeTypeNames = ["rigid_cuboid", "convex_hull", "compressible"];

    /// <summary>Every key the request schema's <c>configuration</c> declares; it sets <c>additionalProperties: false</c>.</summary>
    private static readonly HashSet<string> ConfigurationFields = new(
    [
        "alternatives", "clearance", "container_plan_beam_width", "container_plan_node_limit",
        "dimensional_weight_divisor", "dimensional_weight_length_unit", "dimensional_weight_weight_unit",
        "effort_budget", "exact_item_limit", "max_candidate_points", "max_candidates_per_item", "max_containers",
        "minimum_support_ratio", "multi_start_orders", "objective", "require_placement_coordinates", "seed",
        "solver_profile", "solvers", "time_limit_ms",
    ], StringComparer.Ordinal);

    private static readonly (string Name, long Minimum)[] ConfigurationIntegers =
    [
        ("time_limit_ms", 1), ("alternatives", 1), ("max_containers", 1), ("exact_item_limit", 1),
        ("multi_start_orders", 1), ("max_candidates_per_item", 1), ("max_candidate_points", 16),
        ("container_plan_beam_width", 1), ("container_plan_node_limit", 1), ("dimensional_weight_divisor", 1),
        // D-5: a seed is any exact integer, so its floor is the range's own.
        ("seed", -CanonicalJsonWriter.MaxExactMagnitude),
    ];

    private static readonly string[] EffortLimits =
        ["max_candidates_evaluated", "max_placement_attempts", "max_search_nodes", "max_restarts"];

    private static readonly HashSet<string> EffortFields = new(EffortLimits, StringComparer.Ordinal);

    private static readonly string[] Sides = ["length", "width", "height"];

    private static readonly HashSet<string> UnitsFields = new(["length"], StringComparer.Ordinal);

    /// <summary>The two axes <c>pallet_overhang_limit</c> requires, in the order they are checked.</summary>
    private static readonly string[] PalletOverhangAxes = ["length", "width"];

    private static readonly HashSet<string> PalletOverhangFields = new(PalletOverhangAxes, StringComparer.Ordinal);

    private static readonly string[] Axes = ["x", "y", "z"];

    /// <summary>The item fields the request schema types boolean, in schema order.</summary>
    private static readonly string[] ItemTagLists = ["tags", "incompatible_tags", "eligible_container_tags"];
    private static readonly string[] ItemBooleans = ["keep_upright", "stackable", "must_be_on_floor"];

    private enum Kind
    {
        Length,
        Weight,
    }

    /// <summary>Refuses the request with its first violation, or returns.</summary>
    public static void Check(JsonValue data)
    {
        var request = RequireObject(data, string.Empty);
        var unit = CheckUnits(request.GetPresent("units"));
        CheckOutput(request.GetPresent("output"));
        var currency = request.GetPresent("currency");
        if (currency is not null)
        {
            CurrencyCode(currency, "/currency");
        }
        CheckConfiguration(request.GetPresent("configuration"), unit);
        var items = RequiredList(request, "items", string.Empty);
        for (var index = 0; index < items.Items.Length; index++)
        {
            CheckItem(items.Items[index], JsonPointer.Of("items", index), unit);
        }
        RequireUniqueIds(items, "items");
        var containers = RequiredList(request, "containers", string.Empty);
        for (var index = 0; index < containers.Items.Length; index++)
        {
            CheckContainer(containers.Items[index], JsonPointer.Of("containers", index), unit, (currency as JsonString)?.Value);
        }
        RequireUniqueIds(containers, "containers");
        TotalWeight(items, containers, unit);
        TotalMoney(items, containers, unit);
        AdmissionCeiling.TotalItemUnits(items.Items.Select(
            raw => (long)(JsonValues.WholeNumber(((JsonObject)raw).GetPresent("quantity")) ?? 1)));
        TotalBilledWeight(request.GetPresent("configuration") as JsonObject, items, containers, unit);
    }

    /// <summary>The request's length unit, admitted with the ordinary request's error and field.</summary>
    internal static string CheckUnits(JsonValue? raw)
    {
        if (raw is null)
        {
            return "mm";
        }
        var units = RequireObject(raw, "/units");
        // {"length": "cm", "weight": "kg"} used to read every bare weight as grams.
        KnownFields(units, "/units", UnitsFields);
        var length = units.GetPresent("length");
        if (length is null)
        {
            return "mm";
        }
        if (length is not JsonString { Value: var text } || !Units.Length.Knows(text))
        {
            throw new InvalidRequestException("invalid_unit", "/units/length", $"has an unknown unit {JsonValues.Spelling(length)}");
        }
        return text;
    }

    private static void CheckOutput(JsonValue? raw)
    {
        if (raw is null)
        {
            return;
        }
        var output = RequireObject(raw, "/output");
        Optional(output, "length_unit", "/output", (value, field) => OneOf(value, field, LengthUnitCodes));
        Optional(output, "weight_unit", "/output", (value, field) => OneOf(value, field, WeightUnitCodes));
    }

    private static void CheckConfiguration(JsonValue? raw, string unit)
    {
        if (raw is null)
        {
            return;
        }
        var configuration = RequireObject(raw, "/configuration");
        KnownFields(configuration, "/configuration", ConfigurationFields);
        Optional(configuration, "solver_profile", "/configuration", (value, field) => OneOf(value, field, SolverProfileNames));
        Optional(configuration, "objective", "/configuration", (value, field) => OneOf(value, field, ObjectiveNames));
        Optional(configuration, "solvers", "/configuration", (value, field) => EachOneOf(value, field, SolverNames));
        Optional(configuration, "dimensional_weight_length_unit", "/configuration",
            (value, field) => OneOf(value, field, LengthUnitCodes));
        Optional(configuration, "dimensional_weight_weight_unit", "/configuration",
            (value, field) => OneOf(value, field, WeightUnitCodes));
        foreach (var (name, minimum) in ConfigurationIntegers)
        {
            OptionalInteger(configuration, name, "/configuration", minimum);
        }
        OptionalRatio(configuration, "minimum_support_ratio", "/configuration", 1);
        OptionalMeasure(configuration, "clearance", "/configuration", Kind.Length, unit);
        Optional(configuration, "require_placement_coordinates", "/configuration", Boolean);
        if (configuration.GetPresent("effort_budget") is { } effort)
        {
            var budget = RequireObject(effort, "/configuration/effort_budget");
            KnownFields(budget, "/configuration/effort_budget", EffortFields);
            foreach (var name in EffortLimits)
            {
                OptionalInteger(budget, name, "/configuration/effort_budget", 1);
            }
        }
    }

    private static void CheckItem(JsonValue raw, string where, string unit)
    {
        var item = RequireObject(raw, where);
        RequiredString(item, "id", where);
        OptionalInteger(item, "quantity", where, 1);
        Dimensions(Required(item, "dimensions", where), where + "/dimensions", unit);
        OptionalMeasure(item, "weight", where, Kind.Weight, "g");
        OptionalMeasure(item, "max_top_load", where, Kind.Weight, "g");
        OptionalMeasure(item, "nesting_height", where, Kind.Length, unit);
        Optional(item, "nesting_height", where, (value, field) => NestingBelowHeight(value, field, item, unit));
        OptionalInteger(item, "max_stacked_items", where, 1);
        OptionalInteger(item, "stop_index", where, 0);
        OptionalInteger(item, "value", where, 0);
        OptionalInteger(item, "max_compression_pressure_kpa", where, 0);
        OptionalRatio(item, "minimum_support_ratio", where, 1);
        OptionalRatio(item, "compression_ratio", where, null);
        Optional(item, "stacking_group", where, StackingGroupName);
        Optional(item, "accepts_stacking_groups", where, StackingGroupNames);
        Optional(item, "allowed_rotations", where, (value, field) => AllowedRotations(value, field, item));
        Optional(item, "ground_contact_rule", where, (value, field) => OneOf(value, field, GroundContactRuleNames));
        Optional(item, "shape_type", where, (value, field) => OneOf(value, field, ShapeTypeNames));
        Optional(item, "hull_vertices", where, HullVertexCount);
        foreach (var name in ItemTagLists)
        {
            Optional(item, name, where, TagList);
        }
        foreach (var name in ItemBooleans)
        {
            Optional(item, name, where, Boolean);
        }
        if (item.GetPresent("allowed_rotations") is JsonArray listed
            && !listed.Items.Any(code => item.GetPresent("keep_upright") is not JsonBool { Value: true }
                                         || code is JsonString { Value: var text } && Rotations.TryParse(text, out var rotation)
                                         && rotation.IsUpright()))
        {
            throw new InvalidRequestException("invalid_value", where + JsonPointer.Of("allowed_rotations"),
                "must allow at least one rotation after keep_upright");
        }
    }

    /// <summary>
    /// Each code from the item's vocabulary: all 24 for a hull, the six legacy codes for anything
    /// else, where a signed code is a rule broken rather than an unknown word. The shape is read as
    /// written, so a shape no engine knows is not a hull. O(len(raw)).
    /// </summary>
    private static void AllowedRotations(JsonValue raw, string where, JsonObject item)
    {
        var hull = item.GetPresent("shape_type") is JsonString { Value: "convex_hull" };
        var values = RequireList(raw, where);
        for (var index = 0; index < values.Items.Length; index++)
        {
            RequestFieldRules.RefuseOrientation((values.Items[index] as JsonString)?.Value, hull, where + JsonPointer.Of(index),
                (reason, field, detail) => new InvalidRequestException(reason, field, detail));
        }
    }

    /// <summary>Only the count: the cap exists so no per-vertex work runs on an oversized hull. O(1).</summary>
    private static void HullVertexCount(JsonValue raw, string field)
    {
        if (RequireList(raw, field).Items.Length > Hull.MaximumHullVertices)
        {
            throw new InvalidRequestException("above_maximum", field, $"must have at most {Hull.MaximumHullVertices} vertices");
        }
    }

    /// <summary>Only JSON <c>true</c> or <c>false</c>: a truthiness reading would pack <c>"no"</c> as yes.</summary>
    private static void Boolean(JsonValue value, string field)
    {
        if (value is not JsonBool)
        {
            throw new InvalidRequestException("wrong_type", field, "must be a boolean");
        }
    }

    /// <summary>
    /// A nested copy sinks by less than its own height, or it would vanish into the one below,
    /// compared in ticks. Both measures have passed their own rules already. O(1).
    /// </summary>
    private static void NestingBelowHeight(JsonValue value, string field, JsonObject item, string unit)
    {
        var height = ((JsonObject)item.Require("dimensions")).Require("height");
        if (Measures.Length(value, unit).Ticks >= Measures.Length(height, unit).Ticks)
        {
            throw new InvalidRequestException("invalid_value", field, "must be less than the item's height");
        }
    }

    private static void StackingGroupName(JsonValue value, string field)
    {
        if (value is not JsonString { Value: var name })
        {
            throw new InvalidRequestException("wrong_type", field, "must be a string");
        }
        if (name.Length == 0)
        {
            throw new InvalidRequestException("invalid_value", field, "must not be empty");
        }
    }

    /// <summary>A list of tags, each a string; an empty tag is a tag like any other. O(length).</summary>
    private static void TagList(JsonValue raw, string where)
    {
        var tags = RequireList(raw, where);
        for (var index = 0; index < tags.Items.Length; index++)
        {
            if (tags.Items[index] is not JsonString)
            {
                throw new InvalidRequestException("wrong_type", where + JsonPointer.Of(index), "must be a string");
            }
        }
    }

    private static void StackingGroupNames(JsonValue raw, string where)
    {
        var names = RequireList(raw, where);
        for (var index = 0; index < names.Items.Length; index++)
        {
            StackingGroupName(names.Items[index], where + JsonPointer.Of(index));
        }
    }

    private static void CheckContainer(JsonValue raw, string where, string unit, string? currency)
    {
        var container = RequireObject(raw, where);
        RequiredString(container, "id", where);
        OptionalInteger(container, "quantity", where, 1);
        var inner = Dimensions(Required(container, "inner_dimensions", where), where + "/inner_dimensions", unit);
        Optional(container, "outer_dimensions", where, (value, field) => Dimensions(value, field, unit));
        foreach (var name in (ReadOnlySpan<string>)["tare_weight", "max_payload", "max_stack_density"])
        {
            OptionalMeasure(container, name, where, Kind.Weight, "g");
        }
        OptionalInteger(container, "max_items", where, 1);
        OptionalInteger(container, "cost_minor", where, 0);
        OptionalRatio(container, "void_fill_reserve_ratio", where, 1);
        Optional(container, "access_directions", where, AccessDirections);
        Optional(container, "tag_limits", where, TagLimits);
        Optional(container, "tags", where, TagList);
        Optional(container, "rate_table", where, (value, field) => RateTable(value, field, currency));
        Optional(container, "obstacles", where, (value, field) => Obstacles(value, field, unit, inner));
        Optional(container, "deformable_boundary", where,
            (value, field) => DeformableBoundary(container, value, field, where, unit));
        Optional(container, "made_to_measure", where, (value, field) => MadeToMeasureRules(container, value, field, where, unit));
        Optional(container, "pallet_overhang_limit", where,
            (value, field) => PalletOverhangLimit(container, value, field, unit));
        // Last of the container fields, so an existing error always wins.
        Optional(container, "axles", where, (value, field) => Axles(value, field, unit, Ticks(container.Require("inner_dimensions"), unit)[0]));
    }

    /// <summary>The front and the rear axle, in that order, on the container's own length. O(1).</summary>
    private static void Axles(JsonValue raw, string field, string unit, long length)
    {
        var axles = RequireList(raw, field);
        if (axles.Items.Length != 2)
        {
            throw new InvalidRequestException("invalid_value", field, "must list exactly the front and the rear axle");
        }
        Span<long> positions = stackalloc long[2];
        for (var index = 0; index < positions.Length; index++)
        {
            var at = field + JsonPointer.Of(index);
            var axle = RequireObject(axles.Items[index], at);
            positions[index] = Measure(Required(axle, "position", at), new Field(at, "position"), Kind.Length, unit);
            OptionalMeasure(axle, "max_load", at, Kind.Weight, "g");
        }
        if (positions[0] >= positions[1])
        {
            throw new InvalidRequestException("invalid_value", field, "must place the front axle nearer the origin than the rear axle");
        }
        if (positions[1] > length)
        {
            throw new InvalidRequestException("invalid_value", field, "must lie within inner_dimensions length");
        }
    }

    /// <summary>Both axes, each a non-negative length, and a solving frame inside the admission ceiling. O(1).</summary>
    private static void PalletOverhangLimit(JsonObject container, JsonValue raw, string field, string unit)
    {
        var limit = RequireObject(raw, field);
        KnownFields(limit, field, PalletOverhangFields);
        Span<long> overhang = stackalloc long[2];
        for (var axis = 0; axis < 2; axis++)
        {
            overhang[axis] = Measure(Required(limit, PalletOverhangAxes[axis], field),
                new Field(field, PalletOverhangAxes[axis]), Kind.Length, unit);
        }
        RequestFieldRules.PalletFrame(Ticks(container.Require("inner_dimensions"), unit), overhang[0], overhang[1], field);
    }

    /// <summary>Container fields a flat bag refuses, in reporting order.</summary>
    private static readonly string[] BagExclusions =
    [
        "obstacles", "axles", "access_directions", "max_stack_density", "outer_dimensions", "void_fill_reserve_ratio",
        "made_to_measure", "pallet_overhang_limit",
    ];

    private static readonly HashSet<string> DeformableBoundaryFields = new(["kind"], StringComparer.Ordinal);

    /// <summary>The keys a gusseted bag's boundary may carry: the side gusset (1.10), the bottom gusset and orientation (1.11).</summary>
    private static readonly HashSet<string> GussetedBagFields =
        new(["bottom_gusset_depth", "kind", "orientation", "side_gusset_depth"], StringComparer.Ordinal);

    /// <summary>Every key the request schema's <c>made_to_measure</c> declares; it sets <c>additionalProperties: false</c>.</summary>
    private static readonly HashSet<string> MadeToMeasureFields = new(
        ["cost_per_square_metre_minor", "increment", "minimum", "outer_allowance", "tare_per_square_metre"],
        StringComparer.Ordinal);

    /// <summary>
    /// The boundary object top to bottom -- kind, unknown keys, the gussets, the orientation --
    /// then the container fields a bag refuses. O(1).
    /// </summary>
    private static void DeformableBoundary(JsonObject container, JsonValue raw, string field, string where, string unit)
    {
        var boundary = RequireObject(raw, field);
        var kind = Required(boundary, "kind", field);
        OneOf(kind, field + JsonPointer.Of("kind"), FlatBag.Kinds);
        var gusseted = kind is JsonString { Value: FlatBag.GussetedBag };
        KnownFields(boundary, field, gusseted ? GussetedBagFields : DeformableBoundaryFields);
        if (gusseted)
        {
            GussetedBag(container, boundary, field, unit);
        }
        foreach (var name in BagExclusions)
        {
            if (SetBesideABag(name, container.GetPresent(name)))
            {
                throw new InvalidRequestException("not_allowed", where + JsonPointer.Of(name),
                    "cannot be combined with deformable_boundary");
            }
        }
    }

    /// <summary>
    /// The side gusset, then the bottom one, each a positive length within its fold; with neither,
    /// the side gusset is reported missing as in 1.10. Then the orientation, and a standing bag's
    /// bottom gusset. O(1).
    /// </summary>
    private static void GussetedBag(JsonObject container, JsonObject boundary, string field, string unit)
    {
        var side = boundary.GetPresent("side_gusset_depth");
        var bottom = boundary.GetPresent("bottom_gusset_depth");
        if (side is null && bottom is null)
        {
            Required(boundary, "side_gusset_depth", field);
        }
        var inner = Ticks(container.Require("inner_dimensions"), unit);
        if (side is not null)
        {
            GussetDepth(side, field + JsonPointer.Of("side_gusset_depth"), inner[1], "exceeds inner_dimensions width", unit);
        }
        if (bottom is not null)
        {
            GussetDepth(bottom, field + JsonPointer.Of("bottom_gusset_depth"), 2 * inner[0],
                "exceeds twice inner_dimensions length", unit);
        }
        if (boundary.GetPresent("orientation") is not { } orientation)
        {
            return;
        }
        OneOf(orientation, field + JsonPointer.Of("orientation"), BagOrientations);
        if (orientation is JsonString { Value: FlatBag.Standing } && bottom is null)
        {
            throw new InvalidRequestException("missing_field", field + JsonPointer.Of("bottom_gusset_depth"),
                "is required when orientation is standing");
        }
    }

    /// <summary>A length, positive once read in ticks, and no deeper than its fold allows. O(1).</summary>
    private static void GussetDepth(JsonValue value, string field, long deepest, string tooDeep, string unit)
    {
        var depth = Measure(value, field, Kind.Length, unit);
        if (depth == 0)
        {
            throw new InvalidRequestException("invalid_value", field, "must be positive");
        }
        if (depth > deepest)
        {
            throw new InvalidRequestException("invalid_value", field, tooDeep);
        }
    }

    /// <summary>An empty obstacle list and a zero reserve change nothing, so only they are let through.</summary>
    private static bool SetBesideABag(string name, JsonValue? value) => name switch
    {
        "obstacles" => value is JsonArray { Items.Length: > 0 },
        "void_fill_reserve_ratio" => value switch
        {
            JsonInteger integer => integer.Value.Sign > 0,
            JsonFloat number => number.Value > 0,
            _ => false,
        },
        _ => value is not null,
    };

    /// <summary>
    /// The made-to-measure rules: shape top to bottom, then each axis, then the price.
    /// Run after every other container field, so an existing error always wins. O(1).
    /// </summary>
    private static void MadeToMeasureRules(JsonObject container, JsonValue raw, string field, string where, string unit)
    {
        var machine = RequireObject(raw, field);
        KnownFields(machine, field, MadeToMeasureFields);
        Required(machine, "minimum", field);
        Required(machine, "increment", field);
        foreach (var name in (ReadOnlySpan<string>)["minimum", "increment", "outer_allowance"])
        {
            Optional(machine, name, field, (value, at) => Dimensions(value, at, unit, positive: false));
        }
        OptionalInteger(machine, "cost_per_square_metre_minor", field, 0);
        OptionalMeasure(machine, "tare_per_square_metre", field, Kind.Weight, "g");
        if (container.GetPresent("outer_dimensions") is not null)
        {
            throw new InvalidRequestException("not_allowed", where + JsonPointer.Of("outer_dimensions"),
                "cannot be combined with made_to_measure");
        }
        var inner = Ticks(container.Require("inner_dimensions"), unit);
        var minimum = Ticks(machine.Require("minimum"), unit);
        var increment = Ticks(machine.Require("increment"), unit);
        for (var axis = 0; axis < 3; axis++)
        {
            var side = Sides[axis];
            if (minimum[axis] == 0)
            {
                throw new InvalidRequestException("invalid_value", field + JsonPointer.Of("minimum", side), "must be positive");
            }
            if (increment[axis] == 0)
            {
                throw new InvalidRequestException("invalid_value", field + JsonPointer.Of("increment", side), "must be positive");
            }
            if (minimum[axis] > inner[axis])
            {
                throw new InvalidRequestException("invalid_value", field + JsonPointer.Of("minimum", side),
                    "exceeds inner_dimensions");
            }
            if ((inner[axis] - minimum[axis]) % increment[axis] != 0)
            {
                throw new InvalidRequestException("invalid_value", field + JsonPointer.Of("increment", side),
                    "does not divide inner_dimensions minus minimum");
            }
        }
        var price = JsonValues.WholeNumber(machine.GetPresent("cost_per_square_metre_minor")) ?? 0;
        var fee = JsonValues.WholeNumber(container.GetPresent("cost_minor")) ?? 0;
        if (Domain.MadeToMeasure.BoxCostMinorFor(price, fee, inner) > CanonicalJsonWriter.MaxExactMagnitude)
        {
            throw new InvalidRequestException("invalid_value", field + JsonPointer.Of("cost_per_square_metre_minor"),
                $"prices the largest box above {CanonicalJsonWriter.MaxExactMagnitude.ToString(CultureInfo.InvariantCulture)}");
        }
    }

    private static Triple Ticks(JsonValue raw, string unit)
    {
        var sides = (JsonObject)raw;
        return new Triple(Measures.Length(sides.Require("length"), unit).Ticks,
            Measures.Length(sides.Require("width"), unit).Ticks, Measures.Length(sides.Require("height"), unit).Ticks);
    }

    /// <summary>
    /// A box's three sides, each a measure, then what they enclose. A box that holds or is something
    /// has no empty side; a made-to-measure step states its own rule for zero. Returns the ticks. O(1).
    /// </summary>
    private static Triple Dimensions(JsonValue raw, string where, string unit, bool positive = true)
    {
        var sides = RequireObject(raw, where);
        Span<long> ticks = stackalloc long[3];
        for (var axis = 0; axis < 3; axis++)
        {
            var field = new Field(where, Sides[axis]);
            ticks[axis] = Measure(Required(sides, Sides[axis], where), field, Kind.Length, unit);
            if (positive && ticks[axis] == 0)
            {
                throw new InvalidRequestException("invalid_value", field.ToString(), "must be positive");
            }
        }
        var box = new Triple(ticks[0], ticks[1], ticks[2]);
        AdmissionCeiling.Enclosure(box, where);
        return box;
    }

    /// <summary>
    /// The total over the raw request, once every item and container has passed its own rules. An
    /// absent or null quantity counts once: the reference fails outright on a null one.
    /// </summary>
    private static void TotalWeight(JsonArray items, JsonArray containers, string unit)
    {
        AdmissionCeiling.TotalWeightTicks(
            items.Items.Select(raw => (JsonObject)raw)
                .Select(item => (WeightOf(item, "weight"), JsonValues.WholeNumber(item.GetPresent("quantity")) ?? 1)),
            containers.Items.Select(raw => HeaviestTare((JsonObject)raw, unit)));
    }

    private static long WeightOf(JsonObject holder, string name) =>
        holder.GetPresent(name) is { } value ? Measures.Weight(value).Ticks : 0;

    /// <summary>
    /// The most one container of this type can weigh empty, in ticks: its declared tare, and with a
    /// machine the board of its largest box as well. O(1).
    /// </summary>
    private static BigInteger HeaviestTare(JsonObject container, string unit)
    {
        var declared = WeightOf(container, "tare_weight");
        return container.GetPresent("made_to_measure") is JsonObject machine
            ? Domain.MadeToMeasure.BoxTareTicksFor(WeightOf(machine, "tare_per_square_metre"), declared,
                Ticks(container.Require("inner_dimensions"), unit))
            : declared;
    }

    /// <summary>
    /// The money the containers the items can open could sum to, read from the raw request once
    /// every item and container has passed its own rules: each type's quantity, its cost (the
    /// made-to-measure price of its largest box when it has a machine) and its rate table's top
    /// bracket landed. O(items + c log c) for c container types.
    /// </summary>
    private static void TotalMoney(JsonArray items, JsonArray containers, string unit)
    {
        var itemCount = items.Items.Aggregate(BigInteger.Zero,
            (sum, raw) => sum + (JsonValues.WholeNumber(((JsonObject)raw).GetPresent("quantity")) ?? 1));
        AdmissionCeiling.TotalMoneyMinor(itemCount, containers.Items.Select(raw => ContainerMoney((JsonObject)raw, unit)));
    }

    /// <summary>
    /// The weight a billing objective could sum, read from the raw request once every field has passed
    /// its own rule. A null objective is <c>default</c>, and null units are inches and pounds. O(items + c log c).
    /// </summary>
    private static void TotalBilledWeight(JsonObject? configuration, JsonArray items, JsonArray containers, string unit)
    {
        if (configuration is null)
        {
            return;
        }
        var divisor = JsonValues.WholeNumber(configuration.GetPresent("dimensional_weight_divisor"));
        var objective = (configuration.GetPresent("objective") as JsonString)?.Value;
        if (!AdmissionCeiling.BillsDimensionalWeight(objective, divisor))
        {
            return;
        }
        static string UnitOf(JsonObject configuration, string name, string fallback) =>
            (configuration.GetPresent(name) as JsonString)?.Value ?? fallback;
        var itemCount = BigInteger.Zero;
        var itemWeight = BigInteger.Zero;
        foreach (var raw in items.Items)
        {
            var item = (JsonObject)raw;
            BigInteger quantity = JsonValues.WholeNumber(item.GetPresent("quantity")) ?? 1;
            itemCount += quantity;
            itemWeight += quantity * (item.GetPresent("weight") is { } weight ? Measures.Weight(weight).Ticks : 0);
        }
        AdmissionCeiling.TotalBilledWeight(itemCount, itemWeight, divisor!.Value,
            UnitOf(configuration, "dimensional_weight_length_unit", "in"),
            UnitOf(configuration, "dimensional_weight_weight_unit", "lb"),
            containers.Items.Select(raw => BilledContainer((JsonObject)raw, unit)),
            JsonValues.WholeNumber(configuration.GetPresent("max_containers")));
    }

    private static AdmissionCeiling.BilledContainer BilledContainer(JsonObject container, string unit)
    {
        var overhangLength = 0L;
        var overhangWidth = 0L;
        if (container.GetPresent("pallet_overhang_limit") is JsonObject limit)
        {
            overhangLength = Measures.Length(limit.Require("length"), unit).Ticks;
            overhangWidth = Measures.Length(limit.Require("width"), unit).Ticks;
        }
        Triple? outer = container.GetPresent("outer_dimensions") is { } declared ? Ticks(declared, unit) : null;
        return new AdmissionCeiling.BilledContainer(JsonValues.WholeNumber(container.GetPresent("quantity")),
            Ticks(container.Require("inner_dimensions"), unit), outer, overhangLength, overhangWidth,
            (long)HeaviestTare(container, unit));
    }

    private static (BigInteger? Quantity, BigInteger Cost, BigInteger Landed) ContainerMoney(JsonObject container, string unit)
    {
        var fee = JsonValues.WholeNumber(container.GetPresent("cost_minor")) ?? 0;
        BigInteger cost = container.GetPresent("made_to_measure") is JsonObject machine
            ? Domain.MadeToMeasure.BoxCostMinorFor(JsonValues.WholeNumber(machine.GetPresent("cost_per_square_metre_minor")) ?? 0,
                fee, Ticks(container.Require("inner_dimensions"), unit))
            : fee;
        var landed = container.GetPresent("rate_table") is JsonObject table
            ? RequestFieldRules.TopBracketLandedMinor(
                table.GetPresent("prices_minor") is JsonArray prices
                    ? [.. prices.Items.Select(price => JsonValues.WholeNumber(price) ?? 0)]
                    : [],
                JsonValues.WholeNumber(table.GetPresent("minimum_charge_minor")) ?? 0,
                JsonValues.WholeNumber(table.GetPresent("fuel_surcharge_permille")) ?? 0)
            : BigInteger.Zero;
        BigInteger? quantity = JsonValues.WholeNumber(container.GetPresent("quantity"));
        return (quantity, cost, landed);
    }

    /// <summary>
    /// Code-point order, as every engine walks them: a JavaScript object puts integer-like keys
    /// first, so insertion order would name a different bad tag there.
    /// </summary>
    private static void AccessDirections(JsonValue raw, string where) => EachOneOf(raw, where, AccessDirectionNames);

    private static void EachOneOf(JsonValue raw, string where, string[] allowed)
    {
        var values = RequireList(raw, where);
        for (var index = 0; index < values.Items.Length; index++)
        {
            OneOf(values.Items[index], where + JsonPointer.Of(index), allowed);
        }
    }

    /// <summary>
    /// The schema closes this object: a key it does not name is refused, never ignored. The first
    /// unknown key in code-point order is named, the order every engine can share. O(k log k).
    /// </summary>
    private static void KnownFields(JsonObject value, string where, HashSet<string> known)
    {
        var unknown = value.Keys.Where(key => !known.Contains(key)).Order(CodePointComparer.Instance).FirstOrDefault();
        if (unknown is not null)
        {
            throw new InvalidRequestException("not_allowed", where + JsonPointer.Of(unknown), "is not a known field");
        }
    }

    private static void TagLimits(JsonValue raw, string where)
    {
        var limits = RequireObject(raw, where);
        foreach (var tag in limits.Keys.Order(CodePointComparer.Instance))
        {
            Integer(limits.Require(tag), new Field(where, tag), 1);
        }
    }

    private static void RateTable(JsonValue raw, string where, string? currency)
    {
        var table = RequireObject(raw, where);
        foreach (var (name, minimum) in (ReadOnlySpan<(string, int)>)[("weight_brackets_g", 1), ("prices_minor", 0)])
        {
            if (table.GetPresent(name) is not { } values)
            {
                continue;
            }
            var list = RequireList(values, where + JsonPointer.Of(name));
            for (var index = 0; index < list.Items.Length; index++)
            {
                Integer(list.Items[index], where + JsonPointer.Of(name, index), minimum);
            }
        }
        OptionalInteger(table, "minimum_charge_minor", where, 0);
        OptionalInteger(table, "fuel_surcharge_permille", where, 0);
        Optional(table, "currency", where, (value, field) => RateTableCurrency(value, field, currency));
        RequestFieldRules.TopBracketLanded(
            table.GetPresent("prices_minor") is JsonArray prices
                ? [.. prices.Items.Select(price => JsonValues.WholeNumber(price) ?? 0)]
                : [],
            JsonValues.WholeNumber(table.GetPresent("minimum_charge_minor")) ?? 0,
            JsonValues.WholeNumber(table.GetPresent("fuel_surcharge_permille")) ?? 0, where);
    }

    /// <summary>A three-letter ISO 4217 shape, never checked against a code list: the engines only echo it. O(1).</summary>
    private static void CurrencyCode(JsonValue value, string field)
    {
        if (value is not JsonString { Value: var text })
        {
            throw new InvalidRequestException("wrong_type", field, "must be a string");
        }
        RequestFieldRules.CurrencyText(text, field);
    }

    private static void RateTableCurrency(JsonValue value, string field, string? currency)
    {
        CurrencyCode(value, field);
        RequestFieldRules.RateTableCurrency(((JsonString)value).Value, field, currency);
    }

    private static void Obstacles(JsonValue raw, string where, string unit, Triple inner)
    {
        var entries = RequireList(raw, where);
        for (var index = 0; index < entries.Items.Length; index++)
        {
            var at = where + JsonPointer.Of(index);
            var obstacle = RequireObject(entries.Items[index], at);
            PlacedBox(obstacle, at, unit, inner);
            if (obstacle.GetPresent("additional_boxes") is not { } extra)
            {
                continue;
            }
            var boxes = at + JsonPointer.Of("additional_boxes");
            var list = RequireList(extra, boxes);
            for (var position = 0; position < list.Items.Length; position++)
            {
                var part = boxes + JsonPointer.Of(position);
                PlacedBox(RequireObject(list.Items[position], part), part, unit, inner);
            }
        }
    }

    /// <summary>
    /// An optional <c>origin</c> and required <c>dimensions</c>: an obstacle, or one more box of it,
    /// read in the request's unit like every other length, and lying inside the container. A null
    /// origin or coordinate is zero. O(1).
    /// </summary>
    private static void PlacedBox(JsonObject box, string at, string unit, Triple inner)
    {
        Span<long> start = stackalloc long[3];
        if (box.GetPresent("origin") is { } origin)
        {
            var point = RequireObject(origin, at + "/origin");
            for (var axis = 0; axis < 3; axis++)
            {
                if (point.GetPresent(Axes[axis]) is { } coordinate)
                {
                    start[axis] = Measure(coordinate, new Field(at + "/origin", Axes[axis]), Kind.Length, unit);
                }
            }
        }
        var sides = Dimensions(Required(box, "dimensions", at), at + "/dimensions", unit);
        for (var axis = 0; axis < 3; axis++)
        {
            if (start[axis] + sides[axis] > inner[axis])
            {
                throw new InvalidRequestException("invalid_value", at, "lies outside inner_dimensions");
            }
        }
    }

    // ------------------------------------------------------------------------- primitives

    private static void Integer(JsonValue value, Field field, long minimum)
    {
        if (JsonValues.WholeNumber(value) is not { } number)
        {
            RefuseNonInteger(value, field, minimum);
            return;
        }
        if (number < minimum)
        {
            throw new InvalidRequestException("below_minimum", field.ToString(), $"must be at least {minimum.ToString(CultureInfo.InvariantCulture)}");
        }
    }

    /// <summary>A whole number past 2^53 - 1 is out of range, not mistyped: say which way.</summary>
    private static void RefuseNonInteger(JsonValue value, Field field, long minimum)
    {
        BigInteger? whole = value switch
        {
            JsonInteger integer => integer.Value,
            JsonFloat number when double.IsInteger(number.Value) => new BigInteger(number.Value),
            _ => null,
        };
        if (whole is { } wholeValue && wholeValue < minimum)
        {
            throw new InvalidRequestException("below_minimum", field.ToString(), $"must be at least {minimum.ToString(CultureInfo.InvariantCulture)}");
        }
        if (whole is not null)
        {
            throw new InvalidRequestException("above_maximum", field.ToString(),
                $"must be at most {CanonicalJsonWriter.MaxExactMagnitude.ToString(CultureInfo.InvariantCulture)}");
        }
        throw new InvalidRequestException("wrong_type", field.ToString(), "must be an integer");
    }

    private static void Ratio(JsonValue value, Field field, int? maximum)
    {
        var (negative, aboveBound) = value switch
        {
            JsonInteger integer => (integer.Value.Sign < 0, maximum is { } bound && integer.Value > bound),
            JsonFloat number => (number.Value < 0, maximum is { } bound && number.Value > bound),
            _ => throw new InvalidRequestException("wrong_type", field.ToString(), "must be a number"),
        };
        if (negative)
        {
            throw new InvalidRequestException("below_minimum", field.ToString(), "must be at least 0");
        }
        if (aboveBound)
        {
            throw new InvalidRequestException("above_maximum", field.ToString(), $"must be at most {maximum}");
        }
    }

    private static readonly string[] BagOrientations = [.. FlatBag.Orientations];

    private static void OneOf(JsonValue value, Field field, string[] allowed)
    {
        if (value is JsonString { Value: var text } && allowed.Contains(text, StringComparer.Ordinal))
        {
            return;
        }
        throw new InvalidRequestException("not_allowed", field.ToString(),
            $"must be one of {CanonicalJsonWriter.Write(new JsonArray([.. allowed.Select(name => (JsonValue)new JsonString(name))]))}");
    }

    private static JsonObject RequireObject(JsonValue value, Field field) =>
        value as JsonObject ?? throw new InvalidRequestException("wrong_type", field.ToString(), "must be an object");

    private static JsonArray RequireList(JsonValue value, Field field) =>
        value as JsonArray ?? throw new InvalidRequestException("wrong_type", field.ToString(), "must be a list");

    /// <summary>
    /// A measure is an integer, a string or <c>{value, unit}</c>, and never negative; a length is at
    /// most <see cref="AdmissionCeiling.MaxLengthTicks"/> ticks and a weight at most
    /// <see cref="AdmissionCeiling.MaxWeightTicks"/>. Returns its ticks.
    /// </summary>
    private static long Measure(JsonValue value, Field field, Kind kind, string unit)
    {
        var shaped = value switch
        {
            JsonInteger or JsonString or JsonObject => true,
            JsonFloat => JsonValues.WholeNumber(value) is not null || WholeBeyondExact(value),
            _ => false,
        };
        if (!shaped)
        {
            throw new InvalidRequestException("wrong_type", field.ToString(), "must be a measure");
        }
        if (value is JsonObject measure)
        {
            if (!measure.Contains("value"))
            {
                throw new InvalidRequestException("wrong_type", field.ToString(), "must be a measure");
            }
            var stated = measure.Get("unit") ?? new JsonString(unit);
            if (stated is not JsonString { Value: var text } || !(kind == Kind.Length ? Units.Length.Knows(text) : Units.Weight.Knows(text)))
            {
                throw new InvalidRequestException("invalid_unit", field.ToString(), $"has an unknown unit {JsonValues.Spelling(stated)}");
            }
        }
        var amount = value is JsonObject wrapped ? wrapped.Require("value") : value;
        if (WholeBeyondExact(amount))
        {
            // Past 2^53 - 1 a JSON number is the same whole number to every engine however its parser
            // stored it: a length that large is past the ceiling in every unit, and a weight that large
            // must be a string, which every engine reads exactly.
            if (IsNegative(amount))
            {
                throw new InvalidRequestException("negative_measure", field.ToString(), "cannot be negative");
            }
            throw kind == Kind.Length
                ? AdmissionCeiling.AboveMaximum(field.ToString(), AdmissionCeiling.MaxLengthText)
                : new InvalidRequestException("invalid_value", field.ToString(),
                    $"must be written as a string past {AdmissionCeiling.MaxLengthText}");
        }
        long ticks;
        try
        {
            ticks = kind == Kind.Length ? Measures.Length(value, unit).Ticks : Measures.Weight(value, unit).Ticks;
        }
        catch (TickRangeException)
        {
            throw AdmissionCeiling.AboveMaximum(field.ToString(),
                kind == Kind.Length ? AdmissionCeiling.MaxLengthText : AdmissionCeiling.MaxWeightText);
        }
        catch (Exception error) when (error is ArgumentException or ArithmeticException or FormatException
                                          or KeyNotFoundException)
        {
            if (error.Message.Contains("cannot be negative", StringComparison.Ordinal))
            {
                throw new InvalidRequestException("negative_measure", field.ToString(), "cannot be negative");
            }
            throw new InvalidRequestException("wrong_type", field.ToString(), "must be a measure");
        }
        if (kind == Kind.Length && ticks > AdmissionCeiling.MaxLengthTicks)
        {
            throw AdmissionCeiling.AboveMaximum(field.ToString(), AdmissionCeiling.MaxLengthText);
        }
        return ticks;
    }

    /// <summary>A whole JSON number, integer or integral float, past 2^53 - 1 either way.</summary>
    private static bool WholeBeyondExact(JsonValue value) => value switch
    {
        JsonInteger integer => BigInteger.Abs(integer.Value) > CanonicalJsonWriter.MaxExactMagnitude,
        JsonFloat number => double.IsInteger(number.Value) && Math.Abs(number.Value) > CanonicalJsonWriter.MaxExactMagnitude,
        _ => false,
    };

    private static bool IsNegative(JsonValue value) => value switch
    {
        JsonInteger integer => integer.Value.Sign < 0,
        JsonFloat number => number.Value < 0,
        _ => false,
    };

    // ------------------------------------------------------------------------- plumbing

    /// <summary>
    /// The pointer of a value being checked, spelled only when a rule refuses it: a valid request
    /// pays for no pointer strings.
    /// </summary>
    private readonly record struct Field(string Where, string? Name = null)
    {
        public static implicit operator Field(string pointer) => new(pointer);

        public override string ToString() => Name is null ? Where : Where + JsonPointer.Of(Name);
    }

    private static void OptionalInteger(JsonObject container, string name, string where, long minimum)
    {
        if (container.GetPresent(name) is { } value)
        {
            Integer(value, new Field(where, name), minimum);
        }
    }

    private static void OptionalRatio(JsonObject container, string name, string where, int? maximum)
    {
        if (container.GetPresent(name) is { } value)
        {
            Ratio(value, new Field(where, name), maximum);
        }
    }

    private static void OptionalMeasure(JsonObject container, string name, string where, Kind kind, string unit)
    {
        if (container.GetPresent(name) is { } value)
        {
            Measure(value, new Field(where, name), kind, unit);
        }
    }

    /// <summary>An optional field: absent and null are the default; anything else must pass.</summary>
    private static void Optional(JsonObject container, string name, string where, Action<JsonValue, string> check)
    {
        if (container.GetPresent(name) is { } value)
        {
            check(value, where + JsonPointer.Of(name));
        }
    }

    private static JsonValue Required(JsonObject container, string name, string where) =>
        container.GetPresent(name)
        ?? throw new InvalidRequestException("missing_field", where + JsonPointer.Of(name), "is required");

    private static JsonArray RequiredList(JsonObject container, string name, string where) =>
        RequireList(Required(container, name, where), where + JsonPointer.Of(name));

    private static void RequiredString(JsonObject container, string name, string where)
    {
        if (Required(container, name, where) is not JsonString)
        {
            throw new InvalidRequestException("wrong_type", where + JsonPointer.Of(name), "must be a string");
        }
    }

    /// <summary>Checked once every entry is well formed, so the later of two equal ids is named.</summary>
    private static void RequireUniqueIds(JsonArray entries, string key)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < entries.Items.Length; index++)
        {
            var identifier = ((JsonString)((JsonObject)entries.Items[index]).Require("id")).Value;
            if (!seen.Add(identifier))
            {
                throw new InvalidRequestException("duplicate_id", JsonPointer.Of(key, index, "id"),
                    $"repeats the id {CanonicalText.Spelling(identifier)}");
            }
        }
    }
}

/// <summary>RFC 6901 pointers: each part prefixed by <c>/</c>, with <c>~</c> and <c>/</c> in keys escaped.</summary>
public static class JsonPointer
{
    public static string Of(params object[] parts) => RequestPointer.Of(parts);

    /// <summary>One reference token: an array index, or a key with <c>~</c> and <c>/</c> escaped.</summary>
    public static string Of(string key) => RequestPointer.Of(key);

    public static string Of(int index) => "/" + index.ToString(CultureInfo.InvariantCulture);
}

/// <summary>JSON values judged as every engine can judge them: which numbers are integers, and how a refusal quotes a value.</summary>
public static class JsonValues
{
    private static readonly BigInteger MaxExact = CanonicalJsonWriter.MaxExactMagnitude;

    /// <summary>
    /// The integer a JSON value is: <c>1.0</c> is <c>1</c>, because JavaScript cannot tell them
    /// apart once the text is parsed; <c>true</c>, <c>"1"</c>, <c>1.5</c> and anything past
    /// 2^53 - 1 are not integers.
    /// </summary>
    public static long? WholeNumber(JsonValue? value) => value switch
    {
        JsonInteger integer when BigInteger.Abs(integer.Value) <= MaxExact => (long)integer.Value,
        JsonFloat number when double.IsInteger(number.Value) && Math.Abs(number.Value) <= CanonicalJsonWriter.MaxExactMagnitude
            => (long)number.Value,
        _ => null,
    };

    /// <summary>
    /// Whether a number is integral and past plus or minus 2^53 - 1, judged by value as
    /// <see cref="WholeNumber"/> judges it (D-6). An infinity or NaN is not integral.
    /// </summary>
    public static bool BeyondExactRange(JsonValue? value) => value switch
    {
        JsonInteger integer => BigInteger.Abs(integer.Value) > MaxExact,
        JsonFloat number => BeyondExactRange(number.Value),
        _ => false,
    };

    /// <summary><see cref="BeyondExactRange(JsonValue?)"/> for a double.</summary>
    public static bool BeyondExactRange(double value) =>
        double.IsInteger(value) && Math.Abs(value) > CanonicalJsonWriter.MaxExactMagnitude;

    /// <summary>How a refusal quotes a value: its canonical JSON, the one spelling every engine shares.</summary>
    public static string Spelling(JsonValue value)
    {
        try
        {
            return CanonicalJsonWriter.Write(value);
        }
        catch (CanonicalJsonException error)
        {
            return error.Code == "number_out_of_range" ? "an out-of-range number" : "an unspellable value";
        }
    }
}
