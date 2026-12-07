using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Packvium.Commerce;
using Packvium.Domain;
using Packvium.Serialization;
using Packvium.Validation;
using Nodes = System.Text.Json.Nodes;

namespace Packvium.Examples;

/// <summary>
/// From a paid order to labelled parcels: eligibility, packing, a second opinion, a price.
///
/// Run it:
///
///     dotnet run --project examples -- fulfilment
///
/// Checkout.cs maps a cart onto a request and reads the parcels back. A warehouse needs more
/// around that call, and this example wires the pieces in the order a fulfilment job runs them:
///
/// 1. <c>CommerceApi.EvaluatePolicy</c> decides which carrier service the order may use at all.
/// 2. <c>JsonApi.PackFromJson</c> packs it, under the rules the goods come with.
/// 3. <c>ResultValidation.Validate</c> checks the plan against the request with code that shares
///    nothing with the solver, so a parcel is never labelled on the solver's word alone.
/// 4. <c>CommerceApi.Quote</c> prices every parcel from the tariff version you pinned.
///
/// Two kinds of trouble are kept apart on purpose. A request that is wrong (a quantity of zero
/// from a bad import) throws <c>InvalidRequestException</c>, and the job puts the order on hold.
/// An item that fits no carton is not an error: the rest of the order ships and the item is
/// handed to freight.
/// </summary>
public static class Fulfilment
{
    // Results carry exact integers: 16 000 length ticks to the millimetre, 8 000 000 weight
    // ticks to the gram. A carrier bills whole millimetres and grams, rounded up.
    private const long TicksPerMm = 16_000;
    private const long TicksPerGram = 8_000_000;

    private static readonly string[] Edges = ["length", "width", "height"];

    // What you publish: one tariff per carrier service, and the rules that say what may ship
    // how. You would load this from your own storage; a version's number is its position in
    // the list, so `tariff_version: 1` below always means the same prices.
    private static readonly JsonValue CommerceDocument = JsonReader.Parse("""
        {
          "tariffs": [
            {"carrier_id": "postway", "service_id": "air",
             "versions": [{"effective_at": 0, "dimensional_weight_divisor": 5000,
                           "cost_per_dimensional_kg_minor": {"domestic": 520, "eu": 890},
                           "minimum_charge_minor": 950, "fuel_surcharge_permille": 140, "accessorials": []}]},
            {"carrier_id": "postway", "service_id": "ground",
             "versions": [{"effective_at": 0, "dimensional_weight_divisor": 6000,
                           "cost_per_dimensional_kg_minor": {"domestic": 210, "eu": 380},
                           "minimum_charge_minor": 590, "fuel_surcharge_permille": 90, "accessorials": []}]}
          ],
          "policy_rules": [
            {"rule_id": "lithium-stays-on-the-ground",
             "versions": [{"scope": "service", "action": "reject", "priority": 10, "effective_at": 0,
                           "reason": "lithium batteries do not fly with this carrier",
                           "predicates": [
                             {"scope": "service", "field": "service", "operator": "equals", "value": "air"},
                             {"scope": "service", "field": "battery", "operator": "equals", "value": "lithium"}]}]}
          ],
          "catalogs": []
        }
        """);

    /// <summary>A product row; a rule left null is a rule the product does not have.</summary>
    private sealed record Product(int[] Mm, int Grams, string? Battery = null, bool? KeepUpright = null,
        bool? Stackable = null, string[]? Tags = null, string[]? IncompatibleTags = null);

    /// <summary>A carton on the bench.</summary>
    private sealed record Box(string Id, int[] Mm, int TareGrams, int MaxKg, int CostMinor);

    /// <summary>A paid order: where it goes, the service the customer chose, and its lines in order.</summary>
    private sealed record Order(string Id, string Zone, string Service, (string Sku, int Quantity)[] Lines);

    private static readonly Dictionary<string, Product> Products = new(StringComparer.Ordinal)
    {
        ["laptop"] = new([360, 250, 30], 2100, Battery: "lithium"),
        ["monitor"] = new([680, 430, 140], 5400, KeepUpright: true, Stackable: false),
        ["bleach"] = new([90, 90, 280], 1100, KeepUpright: true, Tags: ["chemical"], IncompatibleTags: ["food"]),
        ["coffee"] = new([120, 80, 220], 1000, Tags: ["food"]),
        ["desk"] = new([1600, 800, 60], 28000),
    };

    private static readonly Box[] Boxes =
    [
        new("S", [300, 200, 300], 180, 8, 50),
        new("M", [400, 300, 300], 260, 15, 85),
        new("L", [700, 450, 450], 520, 25, 160),
    ];

    public static void Run()
    {
        Fulfil(new("A-1001", "domestic", "air", [("coffee", 6), ("bleach", 2)]));
        Fulfil(new("A-1002", "eu", "air", [("laptop", 1), ("monitor", 1), ("desk", 1)]));
        Fulfil(new("A-1003", "domestic", "ground", [("coffee", 0)]));
        Fulfil(new("A-1004", "overseas", "ground", [("coffee", 1)]));
    }

    private static Nodes.JsonObject Measures(int[] edges) => new()
    {
        ["length"] = edges[0].ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["width"] = edges[1].ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["height"] = edges[2].ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary>The service the customer chose, or ground when a rule forbids it, and why.</summary>
    private static (string Service, string? Why) AllowedService(Order order)
    {
        foreach (var (sku, _) in order.Lines)
        {
            var request = new Nodes.JsonObject
            {
                ["scope"] = "service",
                ["context"] = new Nodes.JsonObject
                {
                    ["service"] = order.Service,
                    ["battery"] = Products[sku].Battery ?? "none",
                },
                ["as_of"] = 0,
            };
            var decision = (JsonObject)CommerceApi.EvaluatePolicy(CommerceDocument, JsonReader.Parse(request.ToJsonString()))
                .Require("decision");
            if (decision.Require("allowed") is JsonBool { Value: false })
            {
                var citation = (JsonObject)decision.Require("citation");
                return ("ground", $"{sku}: {((JsonString)citation.Require("reason")).Value}");
            }
        }
        return (order.Service, null);
    }

    private static JsonValue PackingRequest(Order order)
    {
        var items = new Nodes.JsonArray();
        foreach (var (sku, quantity) in order.Lines)
        {
            var product = Products[sku];
            var item = new Nodes.JsonObject
            {
                ["id"] = sku,
                ["quantity"] = quantity,
                ["weight"] = $"{product.Grams} g",
                ["dimensions"] = Measures(product.Mm),
            };
            // Only the rules a product actually has are sent; an absent field means "no rule".
            if (product.KeepUpright is { } upright)
            {
                item["keep_upright"] = upright;
            }
            if (product.Stackable is { } stackable)
            {
                item["stackable"] = stackable;
            }
            if (product.Tags is { } tags)
            {
                item["tags"] = new Nodes.JsonArray([.. tags.Select(tag => (Nodes.JsonNode)tag)]);
            }
            if (product.IncompatibleTags is { } incompatible)
            {
                item["incompatible_tags"] = new Nodes.JsonArray([.. incompatible.Select(tag => (Nodes.JsonNode)tag)]);
            }
            items.Add(item);
        }
        var request = new Nodes.JsonObject
        {
            ["units"] = new Nodes.JsonObject { ["length"] = "mm" },
            ["configuration"] = new Nodes.JsonObject
            {
                ["objective"] = "lowest_cost",
                // Nothing may hang in the air: three quarters of every base must rest on something.
                ["minimum_support_ratio"] = 0.75,
                ["effort_budget"] = new Nodes.JsonObject { ["max_candidates_evaluated"] = 200_000 },
                ["time_limit_ms"] = 60_000,
            },
            ["items"] = items,
            ["containers"] = new Nodes.JsonArray([.. Boxes.Select(box => (Nodes.JsonNode)new Nodes.JsonObject
            {
                ["id"] = box.Id,
                ["inner_dimensions"] = Measures(box.Mm),
                ["cost_minor"] = box.CostMinor,
                ["tare_weight"] = $"{box.TareGrams} g",
                ["max_payload"] = $"{box.MaxKg} kg",
            })]),
        };
        return JsonReader.Parse(request.ToJsonString());
    }

    /// <summary>
    /// One parcel through the pinned tariff. Whole grams and millimetres, rounded up. The answer
    /// is either a quote or a rejection with a code: a zone the tariff does not price is never a zero.
    /// </summary>
    private static JsonObject Price(JsonObject container, string service, string zone)
    {
        var grams = CeilDiv(Ticks(container.Require("gross_weight")), TicksPerGram);
        var outer = (JsonObject)container.Require("outer_dimensions");
        var volume = Edges.Aggregate(BigInteger.One, (product, edge) => product * CeilDiv(Ticks(outer.Require(edge)), TicksPerMm));
        var request = new Nodes.JsonObject
        {
            ["carrier_id"] = "postway",
            ["service_id"] = service,
            ["tariff_version"] = 1,
            ["zone"] = zone,
            ["actual_weight_g"] = (long)grams,
            ["volume_mm3"] = (long)volume,
        };
        return CommerceApi.Quote(CommerceDocument, JsonReader.Parse(request.ToJsonString()));
    }

    private static void Fulfil(Order order)
    {
        Console.WriteLine();
        Console.WriteLine($"order {order.Id} to zone {order.Zone}, customer chose {order.Service}");
        var (service, why) = AllowedService(order);
        if (why is not null)
        {
            Console.WriteLine($"  moved to {service}: {why}");
        }

        var request = PackingRequest(order);
        JsonObject result;
        try
        {
            result = JsonApi.PackFromJson(request);
        }
        catch (InvalidRequestException error)
        {
            // `Field` is a JSON Pointer into the request, `Reason` one of a closed set.
            Console.WriteLine($"  on hold: {error.Reason} at {error.Field} ({error.Detail})");
            return;
        }

        var issues = ResultValidation.Validate(request, result);
        if (issues.Length > 0)
        {
            Console.WriteLine("  on hold: the plan failed its check: " + string.Join("; ", issues));
            return;
        }
        var containers = Objects(result.Require("containers")).ToList();
        Console.WriteLine($"  plan checked: {containers.Count} parcel(s), no issues");

        var answers = containers.Select(container => Price(container, service, order.Zone)).ToList();
        var refused = answers.Where(answer => Text(answer.Require("status")) != "ok")
            .Select(answer => Text(((JsonObject)answer.Require("error")).Require("code"))).ToList();
        if (refused.Count > 0)
        {
            Console.WriteLine($"  on hold: no {service} price for zone {order.Zone} ({refused[0]})");
            return;
        }

        BigInteger total = 0;
        foreach (var (container, answer) in containers.Zip(answers))
        {
            var contents = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var placement in Objects(container.Require("placements")))
            {
                var sku = Text(placement.Require("item_type"));
                contents[sku] = contents.GetValueOrDefault(sku) + 1;
            }
            var quoted = (JsonObject)answer.Require("quote");
            total += ((JsonInteger)quoted.Require("total_minor")).Value;
            var listing = string.Join(", ", contents.Select(entry => $"{entry.Value} x {entry.Key}"));
            Console.WriteLine($"  {Text(container.Require("id")),-4} {listing}");
            Console.WriteLine($"       {quoted.Require("actual_weight_g").Integer()} g on the scale, billed as "
                              + $"{quoted.Require("billed_weight_g").Integer()} g, {quoted.Require("total_minor").Integer()} minor units");
        }
        Console.WriteLine($"  shipping by {service}: {total} minor units");

        foreach (var entry in Objects(result.Require("unpacked_items")))
        {
            Console.WriteLine($"  {Text(entry.Require("item_id"))} goes to freight: {Text(entry.Require("reason"))}");
        }
    }

    private static BigInteger CeilDiv(BigInteger numerator, BigInteger denominator) =>
        BigInteger.Divide(numerator + denominator - 1, denominator);

    private static BigInteger Ticks(JsonValue measure) => ((JsonInteger)((JsonObject)measure).Require("ticks")).Value;

    private static IEnumerable<JsonObject> Objects(JsonValue value) => ((JsonArray)value).Items.Cast<JsonObject>();

    private static string Text(JsonValue value) => ((JsonString)value).Value;

    private static BigInteger Integer(this JsonValue value) => ((JsonInteger)value).Value;
}
