using System.Collections.Immutable;
using System.Linq;
using Packvium.Serialization;

namespace Packvium.Validation.ResultChecks;

/// <summary>
/// Whether an engine would admit a policy rule as written (docs/POLICY-RULES.md). The validator
/// judges a result, so a rule an engine would refuse is skipped, not reported. Kept here rather
/// than read from an engine, so a bug the engine shares cannot hide behind agreement with it.
/// </summary>
internal static class PolicyRuleForms
{
    private const string MaxKey = "max";

    private static readonly ImmutableArray<string> ShipmentFacts = ["facility", "customer", "carrier", "service"];

    private static readonly ImmutableArray<PolicyForm> Forms =
    [
        new("separate_tags", ["tag", "from_tag"]),
        new("require_container_tag", ["item_tag", "container_tag"]),
        new("limit_tag_per_container", ["tag", MaxKey]),
    ];

    /// <summary>A rule has exactly one form key, and the form's object holds exactly the form's keys.</summary>
    public static bool IsReadable(JsonValue rule)
    {
        if (rule is not JsonObject record)
        {
            return false;
        }
        var named = Forms.Where(form => record.Contains(form.Name)).ToImmutableArray();
        return named is [var form]
            && NonEmptyText(record.Get("id"))
            && AtLeast(record.Get("version"), 1)
            && AtLeast(record.Get("effective_at"), 0)
            && AtLeast(record.Get("priority"), 0)
            && IsReadableShipment(record.Get("applies_to"))
            && IsReadableForm(form, record.Get(form.Name));
    }

    /// <summary>An absent or null shipment, or an object of shipment facts holding non-empty text.</summary>
    public static bool IsReadableShipment(JsonValue? raw) => raw switch
    {
        null or JsonNull => true,
        JsonObject facts => facts.Keys.All(key => ShipmentFacts.Contains(key))
            && facts.Members.All(member => NonEmptyText(member.Value)),
        _ => false,
    };

    /// <summary>A whole number, in the sense of Python's <c>isinstance(value, int)</c> and not a boolean.</summary>
    private static bool AtLeast(JsonValue? value, int minimum) =>
        value is JsonInteger integer && integer.Value >= minimum;

    private static bool NonEmptyText(JsonValue? value) =>
        value is JsonString text && text.Value.Length > 0;

    private static bool IsReadableForm(PolicyForm form, JsonValue? raw) =>
        raw is JsonObject record
        && record.Keys.Length == form.Keys.Length
        && form.Keys.All(key => record.Contains(key))
        && form.Keys.All(key => key == MaxKey ? AtLeast(record.Get(key), 0) : NonEmptyText(record.Get(key)));

    private sealed record PolicyForm(string Name, ImmutableArray<string> Keys);
}
