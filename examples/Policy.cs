using System;
using System.Linq;
using Packvium.Serialization;
using Node = System.Text.Json.Nodes.JsonObject;
using NodeArray = System.Text.Json.Nodes.JsonArray;
using JsonNode = System.Text.Json.Nodes.JsonNode;

namespace Packvium.Examples;

/// <summary>
/// Policy rules: eligibility that carries a name, a version and a site.
///
/// Run it:
///
///     dotnet run --project examples -- policy
///
/// Tags already say "these two never share a box" (<c>incompatible_tags</c>) and "this item
/// needs that kind of box" (<c>eligible_container_tags</c>). A compliance team needs more than
/// the rule: which rule refused an item, which version of it, and that a rule written for one
/// warehouse does not fire in another.
///
/// The request's <c>policy</c> carries that. Each rule has an <c>id</c>, a <c>version</c>, an
/// <c>effective_at</c> and a <c>priority</c>, and names exactly one form. This example uses two:
///
/// - <c>separate_tags</c>: no container may hold both tags.
/// - <c>require_container_tag</c>: an item with <c>item_tag</c> may only enter a container with
///   <c>container_tag</c>.
///
/// A rule may be scoped with <c>applies_to</c>, here to one <c>facility</c>; the request says
/// which facility it ships from in <c>policy.shipment</c>.
///
/// This is not the commerce <c>EvaluatePolicy</c> that Fulfilment.cs uses. That one answers a
/// question about a shipment (may this order fly?) before any packing. This one is part of the
/// packing request and constrains every placement.
/// </summary>
public static class Policy
{
    // Counted work decides where the search stops, so a busy host cannot change the answer; the
    // wall clock is only a safety fuse against a genuine hang. lowest_cost makes the cheap carton
    // the natural choice, so any move into the dearer box is the policy's doing.
    private const string Order = """
        {
          "units": {"length": "mm"},
          "configuration": {"objective": "lowest_cost", "time_limit_ms": 60000, "effort_budget": {"max_restarts": 8}},
          "items": [
            {"id": "power-bank", "quantity": 1, "weight": "400 g", "tags": ["lithium"],
             "dimensions": {"length": "150", "width": "80", "height": "30"}},
            {"id": "bleach", "quantity": 1, "weight": "1100 g", "tags": ["chemical"],
             "dimensions": {"length": "90", "width": "90", "height": "250"}},
            {"id": "coffee", "quantity": 2, "weight": "1 kg", "tags": ["food"],
             "dimensions": {"length": "120", "width": "80", "height": "220"}}
          ]
        }
        """;

    private const string Carton = """
        {"id": "carton", "cost_minor": 80, "max_payload": "15 kg",
         "inner_dimensions": {"length": "400", "width": "300", "height": "300"}}
        """;

    private const string DangerousGoodsBox = """
        {"id": "dg-box", "cost_minor": 450, "max_payload": "10 kg", "tags": ["dangerous_goods"],
         "inner_dimensions": {"length": "300", "width": "200", "height": "200"}}
        """;

    // Only the Hamburg site's carrier insists on a rated box for lithium cells.
    private const string Rules = """
        [
          {"id": "chemicals-apart-from-food", "version": 1, "effective_at": 0, "priority": 10,
           "separate_tags": {"tag": "chemical", "from_tag": "food"}},
          {"id": "lithium-in-dg-box", "version": 1, "effective_at": 0, "priority": 20,
           "applies_to": {"facility": "hamburg"},
           "require_container_tag": {"item_tag": "lithium", "container_tag": "dangerous_goods"}}
        ]
        """;

    public static void Run()
    {
        Console.WriteLine("one order, packed four ways");
        Show("  no rules at all", Pack(null, [Carton, DangerousGoodsBox], rules: "[]"));
        Show("  from hamburg", Pack("hamburg", [Carton, DangerousGoodsBox]));
        Show("  from munich", Pack("munich", [Carton, DangerousGoodsBox]));
        Show("  facility not stated", Pack(null, [Carton, DangerousGoodsBox]));

        // Without rules everything shares one carton. separate_tags applies everywhere, so the
        // bleach always gets a carton of its own; require_container_tag applies only in Hamburg,
        // where the power bank moves into the dearer rated box. A facility nobody stated is not
        // a wildcard: a rule that names a facility never takes part in a shipment that does not
        // declare one, so a missing fact cannot quietly switch a site's rule on everywhere.

        // When no offered container can ever satisfy a rule, the refusal is proven from the
        // request alone and cites the rule as id@version. Hamburg without its rated box:
        Console.WriteLine("\nhamburg, no dangerous-goods box in stock");
        Show("  carton only", Pack("hamburg", [Carton]));

        // A segregation rule never proves an item unplaceable: whether the bleach fits depends on
        // what else was packed. With one carton left in stock the bleach is left behind, and its
        // reason is the stock that ran out, inferred rather than proven. Only a rule no offered
        // container can ever satisfy is cited on the item itself.
        Console.WriteLine("\none carton left in stock");
        var lastCarton = (Node)JsonNode.Parse(Carton)!;
        lastCarton["quantity"] = 1;
        Show("  from munich", Pack("munich", [lastCarton.ToJsonString()]));
    }

    private static JsonObject Pack(string? facility, string[] containers, string rules = Rules)
    {
        // as_of is request data, never the host clock: reading a clock would let one request
        // pack differently on different days.
        var policy = new Node { ["as_of"] = 0, ["rules"] = JsonNode.Parse(rules) };
        if (facility is not null)
        {
            policy["shipment"] = new Node { ["facility"] = facility };
        }
        var request = (Node)JsonNode.Parse(Order)!;
        request["containers"] = new NodeArray([.. containers.Select(container => JsonNode.Parse(container))]);
        request["policy"] = policy;
        return JsonApi.PackFromJson(JsonReader.Parse(request.ToJsonString()));
    }

    private static void Show(string label, JsonObject result)
    {
        Console.WriteLine($"{label}: cost {((JsonInteger)((JsonArray)result.Require("score")).Items[1]).Value}");
        foreach (var container in Objects(result, "containers"))
        {
            var contents = Objects(container, "placements").Select(placement => Text(placement, "item_type")).Order(StringComparer.Ordinal);
            Console.WriteLine($"    {Text(container, "container_type"),-7} {string.Join(", ", contents)}");
        }
        foreach (var unpacked in Objects(result, "unpacked_items"))
        {
            Console.WriteLine($"    left behind: {Text(unpacked, "item_id")} ({Text(unpacked, "reason")}, "
                              + $"{Text((JsonObject)unpacked.Require("proof"), "level")})");
            foreach (var detail in ((JsonArray)unpacked.Require("details")).Items.Cast<JsonString>())
            {
                Console.WriteLine($"      {detail.Value}");
            }
        }
    }

    private static JsonObject[] Objects(JsonObject value, string key) =>
        [.. ((JsonArray)value.Require(key)).Items.Cast<JsonObject>()];

    private static string Text(JsonObject value, string key) => ((JsonString)value.Require(key)).Value;
}
