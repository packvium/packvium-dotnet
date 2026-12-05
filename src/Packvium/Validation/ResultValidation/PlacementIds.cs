using System.Collections.Generic;
using System.Linq;
using System.Text;
using Packvium.Serialization;

namespace Packvium.Validation.ResultChecks;

/// <summary>
/// Every reported placement carries its <c>placement_id</c>, the canonical JSON of
/// <c>[container id, x, y, z, item type, orientation]</c> with the position in ticks, and no two
/// carry the same one. Written here rather than shared with the engine, so the validator stays an
/// independent statement of the contract.
/// </summary>
internal static class PlacementIds
{
    /// <summary>
    /// Reads the result as reported: a lattice summary has no placement objects, so it has no ids
    /// to check. O(placements).
    /// </summary>
    public static void Check(JsonValue result, List<ResultIssue> issues)
    {
        var seen = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var container in Json.Items(Json.At(result, "containers"), "result.containers"))
        {
            var containerId = Json.Get(container, "id", new JsonString(string.Empty));
            foreach (var placement in Json.Items(Json.At(container, "placements"), "placements"))
            {
                var expected = Expected(containerId, placement);
                var reported = Json.Get(placement, "placement_id");
                var where = $"{PyFormat.Str(Json.At(placement, "item_id"))} in {PyFormat.Str(containerId)}";
                if (reported is not JsonString { Value: var id })
                {
                    issues.Add(Issues.Of("placement_id_mismatch", $"{where}: no placement_id, expected {expected}"));
                    continue;
                }
                if (id != expected)
                {
                    issues.Add(Issues.Of("placement_id_mismatch", $"{where}: reported {id}, expected {expected}"));
                }
                if (!seen.Add(id))
                {
                    issues.Add(Issues.Of("duplicate_placement_id", $"{id}"));
                }
            }
        }
    }

    private static string Expected(JsonValue containerId, JsonValue placement)
    {
        var position = Json.At(placement, "position");
        var ticks = "xyz".Select(axis => PyFormat.Str(Json.At(Json.At(position, axis.ToString()), "ticks")));
        var names = new[] { containerId, Json.At(placement, "item_type"), Json.At(placement, "orientation") }
            .Select(value => Quoted(PyFormat.Str(value))).ToArray();
        return "[" + string.Join(",", ticks.Prepend(names[0]).Append(names[1]).Append(names[2])) + "]";
    }

    /// <summary>
    /// A string as a placement id spells it: RFC 8785's escapes, and a lone UTF-16 surrogate as
    /// its lowercase escape, as ECMAScript's <c>JSON.stringify</c> writes it. O(length).
    /// </summary>
    private static string Quoted(string text)
    {
        var written = new StringBuilder("\"");
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (char.IsHighSurrogate(character) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            {
                written.Append(character).Append(text[++index]);
                continue;
            }
            written.Append(character switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\b' => "\\b",
                '\t' => "\\t",
                '\n' => "\\n",
                '\f' => "\\f",
                '\r' => "\\r",
                < ' ' => $"\\u{(int)character:x4}",
                _ when char.IsSurrogate(character) => $"\\u{(int)character:x4}",
                _ => character.ToString(),
            });
        }
        return written.Append('"').ToString();
    }
}
