using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Packvium.Units;

namespace Packvium.Serialization;

/// <summary>A public request field this engine has not implemented, refused rather than silently ignored.</summary>
public sealed class UnsupportedFeatureException(string message) : ArgumentException(message)
{
    public const string Code = "unsupported_feature";
}

/// <summary>
/// The reference's <c>reject_unsupported</c>: public request fields no engine may accept yet,
/// by the scope they appear in. A field a caller can set and the solver ignores is worse than
/// a refusal, so the guard runs before anything else is read.
/// </summary>
public static class UnsupportedFields
{
    /// <summary>
    /// Scope to field names, in the reference's scope order. Every list is empty while this
    /// engine is caught up; <c>pallet_overhang_limit</c> left the container list in 1.10.0.
    /// </summary>
    public static ImmutableArray<(string Scope, ImmutableArray<string> Fields)> ByScope { get; } =
    [
        ("request", []),
        ("configuration", []),
        ("item", []),
        ("container", []),
    ];

    /// <summary>Throws naming every unsupported field the request sets, each once, in code-point order. O(n f).</summary>
    public static void Reject(JsonObject request)
    {
        var found = new SortedSet<string>(CodePointComparer.Instance);
        found.UnionWith(Fields("request").Where(field => request.Get(field) is not null));
        if (request.Get("configuration") is JsonObject configuration)
        {
            found.UnionWith(Fields("configuration").Where(field => configuration.Get(field) is not null)
                .Select(field => $"configuration.{field}"));
        }
        foreach (var (scope, collection) in (ReadOnlySpan<(string, string)>)[("item", "items"), ("container", "containers")])
        {
            var entries = request.Get(collection) is JsonArray array ? array.Items.OfType<JsonObject>() : [];
            found.UnionWith(entries.SelectMany(entry => Fields(scope).Where(field => entry.Get(field) is not null))
                .Select(field => $"{scope}.{field}"));
        }
        found.UnionWith(MadeToMeasureCombinations(request));
        found.UnionWith(PalletOverhangCombinations(request));
        if (found.Count == 0)
        {
            return;
        }
        throw new UnsupportedFeatureException(
            $"unsupported_feature: the .NET engine does not yet implement {string.Join(", ", found)}; "
            + "the request was rejected instead of silently ignoring public fields");
    }

    /// <summary>
    /// The made-to-measure combinations still refused; a void-fill reserve left the list in 1.10.0.
    /// Each reads a container dimension or position the fabricated box does not keep. Checked on
    /// the raw request, before any request error, with the same type guards every engine applies.
    /// O(containers + fixed placements).
    /// </summary>
    private static SortedSet<string> MadeToMeasureCombinations(JsonObject request)
    {
        var found = new SortedSet<string>(CodePointComparer.Instance);
        var measured = new HashSet<string>(StringComparer.Ordinal);
        var entries = request.Get("containers") is JsonArray array ? array.Items.OfType<JsonObject>() : [];
        foreach (var entry in entries)
        {
            if (entry.GetPresent("made_to_measure") is null)
            {
                continue;
            }
            if (entry.Get("id") is JsonString id)
            {
                measured.Add(id.Value);
            }
            if (entry.GetPresent("axles") is not null)
            {
                found.Add("container.made_to_measure+axles");
            }
            if (entry.Get("obstacles") is JsonArray { Items.Length: > 0 })
            {
                found.Add("container.made_to_measure+obstacles");
            }
        }
        if (measured.Count > 0 && request.Get("fixed_placements") is JsonArray fixedPlacements
            && fixedPlacements.Items.OfType<JsonObject>().Any(entry =>
                entry.Get("container_type") is JsonString { Value: var type } && measured.Contains(type)))
        {
            found.Add("fixed_placements+container.made_to_measure");
        }
        return found;
    }

    /// <summary>
    /// The combinations a pallet with an overhang limit refuses. Obstacles and axles are placed in
    /// the declared frame the widened frame moves; doors and route corridors would need a wall the
    /// overhang crosses; a reserve is a share of a volume the limit leaves undefined; a box cut to
    /// measure has no deck. A flat bag beside it is a request error instead. O(items + containers).
    /// </summary>
    private static SortedSet<string> PalletOverhangCombinations(JsonObject request)
    {
        var found = new SortedSet<string>(CodePointComparer.Instance);
        var entries = request.Get("containers") is JsonArray array ? array.Items.OfType<JsonObject>() : [];
        var pallets = false;
        foreach (var entry in entries.Where(entry => entry.GetPresent("pallet_overhang_limit") is not null))
        {
            pallets = true;
            foreach (var (name, present) in PalletCombinations(entry))
            {
                if (present)
                {
                    found.Add($"container.pallet_overhang_limit+{name}");
                }
            }
        }
        var items = request.Get("items") is JsonArray itemArray ? itemArray.Items.OfType<JsonObject>() : [];
        if (pallets && items.Any(item => item.GetPresent("stop_index") is not null))
        {
            found.Add("container.pallet_overhang_limit+item.stop_index");
        }
        return found;
    }

    private static (string Name, bool Present)[] PalletCombinations(JsonObject entry) =>
    [
        ("access_directions", entry.Get("access_directions") is JsonArray { Items.Length: > 0 }),
        ("axles", entry.GetPresent("axles") is not null),
        ("made_to_measure", entry.GetPresent("made_to_measure") is not null),
        ("obstacles", entry.Get("obstacles") is JsonArray { Items.Length: > 0 }),
        ("void_fill_reserve_ratio", IsPositiveNumber(entry.Get("void_fill_reserve_ratio"))),
    ];

    private static bool IsPositiveNumber(JsonValue? value) => value switch
    {
        JsonInteger integer => integer.Value.Sign > 0,
        JsonFloat number => number.Value > 0,
        _ => false,
    };

    private static ImmutableArray<string> Fields(string scope) => ByScope.First(entry => entry.Scope == scope).Fields;
}
