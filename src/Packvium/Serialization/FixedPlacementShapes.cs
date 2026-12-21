using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Packvium.Domain;
using Packvium.Units;

namespace Packvium.Serialization;

/// <summary>
/// The request's <c>fixed_placements</c> as JSON gives them, or a refusal naming the first entry that is not the schema's shape. Nothing is coerced:
/// <c>"1"</c> and <c>true</c> are not instances, and a list is not a position. An absent or null
/// field is no fixed placements. O(f) for f entries.
/// </summary>
public static class FixedPlacementShapes
{
    /// <summary>The six unsigned orientation codes, the only ones a box may be fixed in.</summary>
    public static readonly ImmutableArray<string> Orientations = ["LWH", "LHW", "WLH", "WHL", "HLW", "HWL"];

    private static readonly string[] RequiredFields = ["item_type", "container_type", "orientation"];

    private static readonly string[] Fields = [.. RequiredFields, "container_instance", "position", "placement_id"];

    private static readonly string[] Axes = ["x", "y", "z"];

    /// <summary>
    /// The entries, each checked, then read into domain placements in request order.
    /// <paramref name="hullTypes"/> names the item types that are hulls, the only ones a signed
    /// orientation may fix.
    /// </summary>
    public static ImmutableArray<FixedPlacement> Read(JsonValue? raw, string unit, IReadOnlySet<string>? hullTypes = null)
    {
        hullTypes ??= new HashSet<string>();
        if (raw is null or JsonNull)
        {
            return [];
        }
        if (raw is not JsonArray entries)
        {
            throw Malformed("fixed_placements is a list", "/fixed_placements");
        }
        for (var index = 0; index < entries.Items.Length; index++)
        {
            RequireEntryShape(entries.Items[index], $"fixed_placements[{index}]", JsonPointer.Of("fixed_placements", index), unit,
                hullTypes);
        }
        return [.. entries.Items.Cast<JsonObject>().Select(entry => ReadEntry(entry, unit))];
    }

    /// <summary>The 1.9 signature: no item type is a hull.</summary>
    public static ImmutableArray<FixedPlacement> Read(JsonValue? raw, string unit) => Read(raw, unit, null);

    /// <summary>
    /// The ids of the requested item types that are <c>convex_hull</c>, read from JSON items as
    /// written; anything that is not an item object names no hull. O(items).
    /// </summary>
    public static IReadOnlySet<string> HullItemTypes(JsonValue? items) =>
        items is JsonArray list
            ? list.Items.OfType<JsonObject>()
                .Where(item => item.Get("shape_type") is JsonString { Value: "convex_hull" } && item.Get("id") is JsonString)
                .Select(item => ((JsonString)item.Require("id")).Value)
                .ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// A fixed placement's optional <c>placement_id</c> restates the id its result placement will
    /// carry; null is absent, a non-string is <c>malformed</c> and a string naming another placement
    /// <c>invalid_value</c>. O(1).
    /// </summary>
    private static void RequirePlacementId(JsonValue? value, string containerId, Point position, string itemType,
        string orientation, string where, string field)
    {
        if (value is null or JsonNull)
        {
            return;
        }
        if (value is not JsonString { Value: var identifier })
        {
            throw Malformed($"{where}.placement_id is a string", field + "/placement_id");
        }
        RequestFieldRules.PlacementIdNames(identifier, containerId, position, itemType, orientation, where, field);
    }

    /// <summary>
    /// A point is an object of <c>x</c>, <c>y</c> and <c>z</c> measures; units are the length
    /// parser's. <paramref name="error"/> builds the refusal from its message and the pointer of
    /// the bad value.
    /// </summary>
    public static void RequirePointShape(JsonValue? point, string where, string field, Func<string, string, Exception> error)
    {
        if (point is not JsonObject members)
        {
            throw error($"{where} is a point object", field);
        }
        var unknown = members.Keys.Where(key => !Axes.Contains(key, StringComparer.Ordinal))
            .Order(CodePointComparer.Instance).ToList();
        if (unknown.Count > 0)
        {
            throw error($"{where} cannot carry {Names(unknown)}", field);
        }
        foreach (var axis in Axes)
        {
            if (members.Get(axis) is JsonNull or JsonBool or JsonArray)
            {
                throw error($"{where}.{axis} is a measure", field + JsonPointer.Of(axis));
            }
        }
    }

    /// <summary>A list of names as canonical JSON, the spelling every engine shares.</summary>
    public static string Names(IEnumerable<string> names) =>
        JsonValues.Spelling(new JsonArray([.. names.Select(name => (JsonValue)new JsonString(name))]));

    private static FixedPlacementException Malformed(string detail, string field) => new(detail, "malformed", field);

    private static void RequireEntryShape(JsonValue raw, string where, string field, string unit,
        IReadOnlySet<string> hullTypes)
    {
        if (raw is not JsonObject entry)
        {
            throw Malformed($"{where} is an object", field);
        }
        var unknown = entry.Keys.Where(key => !Fields.Contains(key, StringComparer.Ordinal)).Order(CodePointComparer.Instance).ToList();
        if (unknown.Count > 0)
        {
            throw Malformed($"{where} cannot carry {Names(unknown)}", field);
        }
        var missing = RequiredFields.Where(name => !entry.Contains(name)).ToList();
        if (missing.Count > 0)
        {
            throw Malformed($"{where} needs {Names(missing)}", field);
        }
        foreach (var name in (ReadOnlySpan<string>)["item_type", "container_type"])
        {
            if (entry.Require(name) is not JsonString { Value.Length: > 0 })
            {
                throw Malformed($"{where}.{name} is a non-empty string", field + JsonPointer.Of(name));
            }
        }
        var itemType = ((JsonString)entry.Require("item_type")).Value;
        RequestFieldRules.FixedOrientation((entry.Require("orientation") as JsonString)?.Value, hullTypes.Contains(itemType),
            where, field + "/orientation");
        // A null instance or position is the default, as for every optional field (docs/ERRORS.md).
        if (JsonValues.WholeNumber(entry.GetPresent("container_instance") ?? new JsonInteger(1)) is not (>= 1 and var instance))
        {
            throw Malformed($"{where}.container_instance counts from 1", field + "/container_instance");
        }
        var position = entry.GetPresent("position") ?? new JsonObject([]);
        RequirePointShape(position, $"{where}.position", field + "/position", Malformed);
        var point = (JsonObject)position;
        foreach (var axis in Axes)
        {
            if (point.Get(axis) is { } coordinate)
            {
                RequireCoordinate(coordinate, $"{where}.position.{axis}", $"{field}/position/{axis}", unit);
            }
        }
        long Ticks(string axis) => point.Get(axis) is { } value ? CoordinateTicks(value, unit) : 0;
        RequirePlacementId(entry.Get("placement_id"), $"{((JsonString)entry.Require("container_type")).Value}#{instance}",
            new Point(Ticks("x"), Ticks("y"), Ticks("z")), itemType, ((JsonString)entry.Require("orientation")).Value,
            where, field);
    }

    /// <summary>
    /// Where a coordinate past 2^53 - 1 ticks is read. Every container is at most 2^53 - 1 ticks on
    /// a side, so admission finds the entry outside its container, as the reference does with its
    /// exact integers (docs/ERRORS.md), and no sum of a position and a side overflows.
    /// </summary>
    private const long BeyondExact = CanonicalJsonWriter.MaxExactMagnitude + 1;

    private static void RequireCoordinate(JsonValue value, string where, string field, string unit)
    {
        long ticks;
        try
        {
            ticks = CoordinateTicks(value, unit);
        }
        catch (Exception error) when (error is ArgumentException or ArithmeticException or FormatException
                                          or KeyNotFoundException)
        {
            throw error.Message.Contains("cannot be negative", StringComparison.Ordinal)
                ? Malformed($"{where} cannot be negative", field)
                : Malformed($"{where} is a measure", field);
        }
        if (ticks < 0)
        {
            throw Malformed($"{where} cannot be negative", field);
        }
    }

    /// <summary>
    /// A coordinate's ticks, at most <see cref="BeyondExact"/>. A whole number past 2^53 - 1, or a
    /// measure past a <c>long</c>, is still a length; a negative whole one reads as -1.
    /// </summary>
    private static long CoordinateTicks(JsonValue value, string unit)
    {
        if (JsonValues.BeyondExactRange(value))
        {
            return value is JsonInteger { Value.Sign: < 0 } or JsonFloat { Value: < 0 } ? -1 : BeyondExact;
        }
        try
        {
            return Math.Min(Measures.Length(value, unit).Ticks, BeyondExact);
        }
        catch (TickRangeException)
        {
            return BeyondExact;
        }
    }

    private static FixedPlacement ReadEntry(JsonObject entry, string unit)
    {
        var position = (JsonObject?)entry.GetPresent("position") ?? new JsonObject([]);
        long Axis(string axis) => position.Get(axis) is { } value ? CoordinateTicks(value, unit) : 0;
        return new FixedPlacement(
            ((JsonString)entry.Require("item_type")).Value,
            ((JsonString)entry.Require("container_type")).Value,
            new Point(Axis("x"), Axis("y"), Axis("z")),
            Rotations.Parse(((JsonString)entry.Require("orientation")).Value),
            JsonValues.WholeNumber(entry.GetPresent("container_instance") ?? new JsonInteger(1))!.Value,
            entry.Get("placement_id") is JsonString identifier ? identifier.Value : null);
    }
}
