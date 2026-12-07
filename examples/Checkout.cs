using System;
using System.Collections.Generic;
using System.Linq;
using Packvium.Serialization;
using Nodes = System.Text.Json.Nodes;

namespace Packvium.Examples;

/// <summary>
/// A shop's checkout: turn a cart into parcels.
///
/// Run it:
///
///     dotnet run --project examples -- checkout
///
/// This is the shape most projects start from. You already have product rows and cart lines in
/// your own format; the library wants a request. So there are two small methods between them:
/// <c>ToRequest</c> maps your records onto the request, and <c>Parcels</c> reads the result back
/// into something your checkout page can render. Everything Packvium-specific lives in those two
/// methods, and the rest of the shop never sees a tick or a placement.
///
/// The request is plain JSON, the same document every Packvium engine reads, so the mapping below
/// works unchanged if you later move the solve to another language or a queue worker.
/// </summary>
public static class Checkout
{
    /// <summary>A product row as a shop usually keeps it: sizes in centimetres, weight in grams.</summary>
    private sealed record Product(int[] SizeCm, int WeightG, bool ThisSideUp);

    /// <summary>A carton on your packing bench, with what it costs you in cents.</summary>
    private sealed record Box(string Id, int[] InnerCm, int MaxKg, int CostCents);

    /// <summary>One parcel to ship: the carton, how many of each SKU it holds, and its weight as printed.</summary>
    private sealed record Parcel(string Box, SortedDictionary<string, int> Contents, string Weight);

    // Your product table.
    private static readonly Dictionary<string, Product> Products = new(StringComparer.Ordinal)
    {
        ["kettle"] = new([24, 22, 26], 1300, true),
        ["mug"] = new([12, 9, 10], 350, false),
        ["cookbook"] = new([28, 22, 3], 900, false),
        ["floor-lamp"] = new([150, 30, 30], 4200, false),
    };

    // The cartons you stock.
    private static readonly Box[] Boxes =
    [
        new("small", [30, 25, 15], 5, 45),
        new("medium", [40, 30, 30], 12, 80),
        new("large", [60, 40, 40], 20, 140),
    ];

    public static void Run()
    {
        Show("a small order", [("mug", 2), ("cookbook", 1)]);
        Show("a bigger order", [("kettle", 4), ("mug", 6), ("cookbook", 4)]);
        Show("an order with something oversized", [("floor-lamp", 1), ("mug", 4)]);
    }

    /// <summary>Your cart, its lines in the order the customer added them, as a Packvium request.</summary>
    private static Nodes.JsonObject ToRequest(IReadOnlyList<(string Sku, int Quantity)> cart) => new()
    {
        ["units"] = new Nodes.JsonObject { ["length"] = "cm" },
        ["configuration"] = new Nodes.JsonObject
        {
            // Pay as little as possible for cartons, after packing everything that fits.
            ["objective"] = "lowest_cost",
            // Counted work decides where the search stops, so the same cart always gets the
            // same parcels. The time limit is a fuse against a hang, not a search limit.
            ["effort_budget"] = new Nodes.JsonObject { ["max_candidates_evaluated"] = 200_000 },
            ["time_limit_ms"] = 60_000,
        },
        ["items"] = new Nodes.JsonArray([.. cart.Select(line => (Nodes.JsonNode)new Nodes.JsonObject
        {
            ["id"] = line.Sku,
            ["quantity"] = line.Quantity,
            ["weight"] = $"{Products[line.Sku].WeightG} g",
            ["keep_upright"] = Products[line.Sku].ThisSideUp,
            ["dimensions"] = Measures(Products[line.Sku].SizeCm),
        })]),
        ["containers"] = new Nodes.JsonArray([.. Boxes.Select(box => (Nodes.JsonNode)new Nodes.JsonObject
        {
            ["id"] = box.Id,
            ["max_payload"] = $"{box.MaxKg} kg",
            ["cost_minor"] = box.CostCents,
            ["inner_dimensions"] = Measures(box.InnerCm),
        })]),
    };

    private static Nodes.JsonObject Measures(int[] edges) => new()
    {
        ["length"] = edges[0].ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["width"] = edges[1].ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["height"] = edges[2].ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary>The parcels to ship, and the SKUs that fit no carton you stock.</summary>
    private static (List<Parcel> Shipped, List<string> LeftOut) Parcels(IReadOnlyList<(string Sku, int Quantity)> cart)
    {
        var result = JsonApi.PackFromJson(JsonReader.Parse(ToRequest(cart).ToJsonString()));
        var shipped = new List<Parcel>();
        foreach (var container in Objects(result.Require("containers")))
        {
            var contents = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var placement in Objects(container.Require("placements")))
            {
                var sku = Text(placement.Require("item_type"));
                contents[sku] = contents.GetValueOrDefault(sku) + 1;
            }
            // `value` is the exact weight rendered in `unit`; here that is whole grams.
            var weight = (JsonObject)container.Require("gross_weight");
            shipped.Add(new Parcel(Text(container.Require("container_type")), contents,
                $"{Text(weight.Require("value"))} {Text(weight.Require("unit"))}"));
        }
        // An item that fits nowhere is not an error. It comes back with a reason, and the rest
        // of the cart is still packed.
        var leftOut = Objects(result.Require("unpacked_items")).Select(entry => Text(entry.Require("item_type")))
            .Distinct().Order(StringComparer.Ordinal).ToList();
        return (shipped, leftOut);
    }

    private static void Show(string title, IReadOnlyList<(string Sku, int Quantity)> cart)
    {
        var (shipped, leftOut) = Parcels(cart);
        Console.WriteLine();
        Console.WriteLine(title);
        foreach (var (parcel, number) in shipped.Select((parcel, index) => (parcel, index + 1)))
        {
            var contents = string.Join(", ", parcel.Contents.Select(entry => $"{entry.Value} x {entry.Key}"));
            Console.WriteLine($"  parcel {number}: {parcel.Box,-6} {parcel.Weight,7}  {contents}");
        }
        var boxCost = shipped.Sum(parcel => Boxes.Where(box => box.Id == parcel.Box).Sum(box => box.CostCents));
        Console.WriteLine($"  cartons cost {boxCost} cents");
        foreach (var sku in leftOut)
        {
            Console.WriteLine($"  {sku} fits none of our cartons: ship it in its own packaging");
        }
    }

    private static IEnumerable<JsonObject> Objects(JsonValue value) => ((JsonArray)value).Items.Cast<JsonObject>();

    private static string Text(JsonValue value) => value switch
    {
        JsonString text => text.Value,
        JsonInteger integer => integer.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => throw new InvalidOperationException($"expected a string or an integer, got {value}"),
    };
}
