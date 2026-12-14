using System;
using System.Linq;
using Packvium.Domain;
using Packvium.Serialization;

namespace Packvium.Examples;

/// <summary>
/// Shapes: items that do not fill their box.
///
/// Run it:
///
///     dotnet run --project examples -- shapes
///
/// <c>convex_hull</c> says how much of an item's box is solid, and the collision test is an
/// exact integer separating-axis test on the vertices. <c>compressible</c> says how much of
/// its height an item may give up under the load above it, and where it is crushed instead.
/// Both are opt-in, and refused rather than approximated wherever an engine cannot honour them.
/// The last two sections are containers rather than items: a bag whose sides fold out
/// (<c>gusseted_bag</c>) holds a thicker load than a flat one of the same width, and a pouch
/// with a bottom gusset can stand up on it.
/// </summary>
public static class Shapes
{
    private const string LowerWedge = """
        [{"x": "0", "y": "0", "z": "0"}, {"x": "100", "y": "0", "z": "0"}, {"x": "0", "y": "100", "z": "0"},
         {"x": "0", "y": "0", "z": "100"}, {"x": "100", "y": "0", "z": "100"}, {"x": "0", "y": "100", "z": "100"}]
        """;

    private const string UpperWedge = """
        [{"x": "100", "y": "100", "z": "0"}, {"x": "100", "y": "0", "z": "0"}, {"x": "0", "y": "100", "z": "0"},
         {"x": "100", "y": "100", "z": "100"}, {"x": "100", "y": "0", "z": "100"}, {"x": "0", "y": "100", "z": "100"}]
        """;

    public static void Run()
    {
        // Two triangular prisms cut from one 100 mm cube along the diagonal. As cuboids the
        // second has nowhere to go; as hulls they are complementary halves of one crate.
        Console.WriteLine("convex_hull -- two complementary wedges cut from one cube");
        Summarise("as cuboids", Request($"[{Wedge("wedge-lower", null)}, {Wedge("wedge-upper", null)}]", Crate("100", "100", "100")));
        Summarise("as hulls", Request($"[{Wedge("wedge-lower", LowerWedge)}, {Wedge("wedge-upper", UpperWedge)}]", Crate("100", "100", "100")));

        // compression_ratio is how much of its own height an item may lose under load; past
        // max_compression_pressure_kpa it is crushed and the load is refused. must_be_on_floor
        // keeps the cushion underneath, or the feature never engages.
        Console.WriteLine("\ncompressible -- a cushion that yields to the load above it");
        Load("brick 101 kg", 101);
        Load("brick 102 kg", 102);

        // Two copies of the same wedge meet along the diagonal only if the second is turned
        // half a revolution about the vertical axis: the signed rotation -L-W+H, which no
        // permutation of the axes reaches. A convex_hull item may list all 24 proper rotations;
        // the six legacy codes stay the default, and a signed code on anything but a hull is
        // refused.
        Console.WriteLine("\nconvex_hull -- two copies of one wedge");
        var everyRotation = "[" + string.Join(", ", Rotations.Every.Select(rotation => $"\"{rotation.Value()}\"")) + "]";
        Summarise("six rotations", TwoCopies(null));
        Summarise("all 24 rotations", TwoCopies(everyRotation));
        Console.WriteLine($"  {"orientations used",-22} {Orientations(TwoCopies(everyRotation))}");

        // A flat bag's rule is b + c <= W: the load's width plus its thickness within the flat
        // width. A gusseted bag folds side_gusset_depth of extra material into its sides, so the
        // rule reads b + c <= W + G. The books are 100 mm wide and 20 mm thick in a 150 mm pouch:
        // flat, it holds 50 mm of thickness, two books; a 25 mm gusset holds 75 mm, three.
        Console.WriteLine("\ndeformable_boundary -- one pouch, flat and gusseted");
        Summarise("flat_bag", Pouch("{\"kind\": \"flat_bag\"}"));
        Summarise("gusseted_bag, 25 mm", Pouch("{\"kind\": \"gusseted_bag\", \"side_gusset_depth\": \"25\"}"));

        // A bottom gusset is one panel of depth K folded into the closed end of the bag. Opened,
        // it lets the pouch stand on it: "orientation": "standing" inside deformable_boundary (on
        // a Container, bottomGussetDepth and bagOrientation). Standing needs a bottom gusset, so
        // one without it is refused. Standing turns the frame: the bag's length becomes the
        // vertical axis, so the solving frame is W x H x L -- x across the bag's width, y through
        // its depth, z up the bag. Two loops of film bound the load: a + b <= W + G round the
        // section, and 2(b + c) <= 2L + K down the front, across the bottom and up the back.
        // The bottles are 150 mm tall and may only stand upright (LWH). Lying flat, the pouch is
        // 100 mm thick, so no rotation they allow fits and each is refused as rotation_restricted.
        // Standing, the pouch is 300 mm tall: two bottles fill its 150 mm section (50 + 100); a
        // third would need 200.
        Console.WriteLine("\nbottom_gusset_depth: one pouch, lying flat and standing");
        Standing("flat, 60 mm gusset", "{\"kind\": \"gusseted_bag\", \"bottom_gusset_depth\": \"60\"}");
        Standing("standing, 60 mm gusset",
            "{\"kind\": \"gusseted_bag\", \"bottom_gusset_depth\": \"60\", \"orientation\": \"standing\"}");
    }

    private static void Standing(string label, string boundary)
    {
        var request = Request(
            """
            [{"id": "bottle", "quantity": 3, "weight": "300 g", "allowed_rotations": ["LWH"],
              "dimensions": {"length": "50", "width": "50", "height": "150"}}]
            """,
            """[{"id": "pouch", "quantity": 1, "deformable_boundary": """ + boundary
            + """, "inner_dimensions": {"length": "300", "width": "150", "height": "100"}}]""");
        var result = JsonApi.PackFromJson(JsonReader.Parse(request));
        var containers = ((JsonArray)result.Require("containers")).Items.Cast<JsonObject>().ToList();
        var unpacked = ((JsonArray)result.Require("unpacked_items")).Items.Cast<JsonObject>().ToList();
        var reasons = unpacked.Select(item => ((JsonString)item.Require("reason")).Value).Distinct().Order(StringComparer.Ordinal);
        Console.WriteLine($"  {label,-22} {containers.Count} pouch(es), {unpacked.Count} refused {Python.List(reasons)}");
        // achieved_dimensions is the parcel as it stands, in the standing frame: what a carrier
        // measures, and what dimensional weight is billed on.
        foreach (var achieved in containers.Select(container => (JsonObject)container.Require("achieved_dimensions")))
        {
            Console.WriteLine($"  {"",-22} achieved {Measure(achieved, "length")} x {Measure(achieved, "width")}"
                              + $" x {Measure(achieved, "height")} mm (across, deep, tall)");
        }
    }

    private static string Measure(JsonObject measures, string axis) =>
        ((JsonString)((JsonObject)measures.Require(axis)).Require("value")).Value;

    private static string TwoCopies(string? rotations) => Request(
        "[" + Wedge("wedge", LowerWedge, quantity: 2, rotations) + "]", Crate("100", "100", "100"));

    private static string Orientations(string request)
    {
        var result = JsonApi.PackFromJson(JsonReader.Parse(request));
        return string.Join(", ", ((JsonArray)result.Require("containers")).Items.Cast<JsonObject>()
            .SelectMany(container => ((JsonArray)container.Require("placements")).Items.Cast<JsonObject>())
            .Select(placement => ((JsonString)placement.Require("orientation")).Value));
    }

    private static string Pouch(string boundary) => Request(
        """
        [{"id": "book", "quantity": 4, "weight": "300 g", "allowed_rotations": ["LWH"],
          "dimensions": {"length": "200", "width": "100", "height": "20"}}]
        """,
        """[{"id": "pouch", "quantity": 1, "deformable_boundary": """ + boundary
        + """, "inner_dimensions": {"length": "300", "width": "150", "height": "100"}}]""");

    private static void Summarise(string label, string request)
    {
        var result = JsonApi.PackFromJson(JsonReader.Parse(request));
        var containers = ((JsonArray)result.Require("containers")).Items.Cast<JsonObject>().ToList();
        var placed = containers.Sum(c => ((JsonArray)c.Require("placements")).Items.Length);
        var refused = ((JsonArray)result.Require("unpacked_items")).Items.Length;
        Console.WriteLine($"  {label,-22} {((JsonString)result.Require("status")).Value,-10} {containers.Count} container(s), {placed} placed, {refused} refused");
    }

    private static void Load(string label, int kilograms)
    {
        var cushion = """
            {"id": "cushion", "quantity": 1, "dimensions": {"length": "100", "width": "100", "height": "100"},
             "weight": {"value": "2", "unit": "kg"}, "must_be_on_floor": true, "shape_type": "compressible",
             "compression_ratio": 0.25, "max_compression_pressure_kpa": 100}
            """;
        var brick = "{\"id\": \"brick\", \"quantity\": 1, \"dimensions\": " + Cube
                    + ", \"weight\": {\"value\": \"" + kilograms + "\", \"unit\": \"kg\"}}";
        var result = JsonApi.PackFromJson(JsonReader.Parse(Request($"[{cushion}, {brick}]", Crate("100", "100", "200"))));
        var unused = ((JsonInteger)((JsonArray)result.Require("score")).Items[3]).Value;
        Console.WriteLine($"  {label,-22} {((JsonArray)result.Require("containers")).Items.Length} container(s), unused volume {unused} ppm");
    }

    private const string Cube = "{\"length\": \"100\", \"width\": \"100\", \"height\": \"100\"}";

    private static string Wedge(string id, string? vertices, int quantity = 1, string? rotations = null) =>
        "{\"id\": \"" + id + "\", \"quantity\": " + quantity + ", \"dimensions\": " + Cube
        + ", \"weight\": {\"value\": \"1\", \"unit\": \"kg\"}"
        + (vertices is null ? "" : ", \"shape_type\": \"convex_hull\", \"hull_vertices\": " + vertices)
        + (rotations is null ? "" : ", \"allowed_rotations\": " + rotations) + "}";

    private static string Crate(string length, string width, string height) =>
        "[{\"id\": \"crate\", \"inner_dimensions\": {\"length\": \"" + length + "\", \"width\": \"" + width
        + "\", \"height\": \"" + height + "\"}}]";

    /// <summary>
    /// An example must not change answer merely because the host was busy. These solves need a
    /// fraction of the budget; the generous wall-clock value is only a safety fuse, so a loaded
    /// machine cannot cut the multi-start portfolio short and let a different start win.
    /// </summary>
    private const string SafetyFuse = "\"configuration\": {\"time_limit_ms\": 60000}";

    private static string Request(string items, string containers) =>
        "{\"units\": {\"length\": \"mm\"}, " + SafetyFuse + ", \"items\": " + items + ", \"containers\": " + containers + "}";
}
