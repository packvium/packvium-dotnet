using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Packvium.Serialization;
using Packvium.Units;

namespace Packvium.Validation.ResultChecks;

/// <summary>
/// The participating policy rules, resolved from the request alone (docs/POLICY-RULES.md). A second
/// implementation of the engines' resolution, so a bug they share cannot hide behind agreement.
/// </summary>
internal static class PolicyRules
{
    /// <summary>
    /// The rules in force at <c>as_of</c> that apply to the shipment, the latest version of each id
    /// kept, in citation order: priority descending, then id by code point. O(rules log rules).
    /// </summary>
    public static ImmutableArray<JsonValue> Resolve(JsonValue request)
    {
        if (Json.Get(request, "policy") is not JsonObject policy)
        {
            return [];
        }
        if (Json.Get(policy, "rules") is not JsonArray { Items.Length: > 0 } declared)
        {
            return [];
        }
        var shipment = Json.Get(policy, "shipment");
        if (Json.Get(policy, "as_of") is not JsonInteger { Value.Sign: >= 0 } asOf || !PolicyRuleForms.IsReadableShipment(shipment))
        {
            return [];
        }
        var latest = new Dictionary<string, JsonValue>(System.StringComparer.Ordinal);
        foreach (var rule in declared.Items)
        {
            if (!PolicyRuleForms.IsReadable(rule) || Json.Int(Json.At(rule, "effective_at"), "effective_at") > asOf.Value)
            {
                continue;
            }
            if (!AppliesToShipment(rule, shipment))
            {
                continue;
            }
            var id = Json.Text(Json.At(rule, "id"), "id");
            if (!latest.TryGetValue(id, out var current) || Supersedes(rule, current))
            {
                latest[id] = rule;
            }
        }
        return [.. latest.Values
            .OrderByDescending(rule => Json.Int(Json.At(rule, "priority"), "priority"))
            .ThenBy(rule => Json.Text(Json.At(rule, "id"), "id"), CodePointComparer.Instance)];
    }

    /// <summary>The rules that name a <c>require_container_tag</c> form, for the reason proofs, in the same order.</summary>
    public static ImmutableArray<JsonValue> ContainerTagSubset(ImmutableArray<JsonValue> rules) =>
        [.. rules.Where(rule => Json.Contains(rule, "require_container_tag"))];

    /// <summary>Every fact the rule's <c>applies_to</c> names equals the shipment's; absent scope applies to all.</summary>
    private static bool AppliesToShipment(JsonValue rule, JsonValue shipment) =>
        Json.Get(rule, "applies_to") is not JsonObject scope
        || scope.Members.All(fact => Json.PyEquals(ShipmentFact(shipment, fact.Key), fact.Value));

    private static JsonValue ShipmentFact(JsonValue shipment, string fact) =>
        shipment is JsonObject facts ? facts.Get(fact) ?? JsonNull.Instance : JsonNull.Instance;

    /// <summary>Whether <c>candidate</c> outranks <c>current</c> on <c>(effective_at, version)</c>.</summary>
    private static bool Supersedes(JsonValue candidate, JsonValue current)
    {
        var byEffect = Json.Int(Json.At(candidate, "effective_at"), "effective_at").CompareTo(Json.Int(Json.At(current, "effective_at"), "effective_at"));
        return byEffect != 0
            ? byEffect > 0
            : Json.Int(Json.At(candidate, "version"), "version").CompareTo(Json.Int(Json.At(current, "version"), "version")) > 0;
    }
}
