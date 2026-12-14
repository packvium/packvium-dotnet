using System;
using System.Linq;
using System.Numerics;
using Packvium.Serialization;
using Packvium.Validation;
using Node = System.Text.Json.Nodes.JsonObject;
using NodeArray = System.Text.Json.Nodes.JsonArray;
using JsonNode = System.Text.Json.Nodes.JsonNode;

namespace Packvium.Examples;

/// <summary>
/// Stacking groups: which goods may rest directly on which.
///
/// Run it:
///
///     dotnet run --project examples -- stacking_groups
///
/// A warehouse rule often reads "glass carries only glass or cartons, never drums". The older
/// fields cannot say it: <c>stackable: false</c> forbids everything on top, and
/// <c>incompatible_tags</c> keeps two items out of the same container, which is far stronger
/// than "not on top of".
///
/// Two item fields say it exactly. <c>stacking_group</c> names an item's class;
/// <c>accepts_stacking_groups</c> lists the classes an item may carry directly on its top face.
/// An empty list means anything may rest on it. A non-empty list is closed: an item with no
/// class is in no list, so it is refused too.
///
/// The scene is one loading bay with room for one crate on the floor and one on top. The same
/// goods are packed without the rule and with it.
/// </summary>
public static class StackingGroups
{
    public static void Run()
    {
        // The glass crate must stand on the floor. Without that the solver would simply put the
        // drum underneath it: the rule judges only what rests on glass, and glass on a drum is
        // allowed. Pinning the glass down makes "drum on glass" the only way to fit both.
        var glassFree = Crate("glass", "A", onFloor: true);
        var glassRuled = Crate("glass", "A", accepts: ["A", "B"], onFloor: true);
        var drum = Crate("drum", "C");

        Console.WriteLine("one bay, glass on the floor, a drum to load");
        var free = Show("  without the rule", Request([glassFree, drum]));
        Show("  with the rule   ", Request([glassRuled, drum]));

        // The drum is left behind, but its reason is not stacking_group_incompatible. The floor
        // is always a legal place as far as this rule goes, so the rule alone never proves an
        // item unplaceable: what left the drum out is that the one bay's floor was taken. The
        // rule's own code appears where a plan is checked. Validate the first answer against the
        // request that carries the rule, and the drum resting on the glass is named.
        Console.WriteLine("\nthe first plan, checked against the rule");
        foreach (var issue in ResultValidation.Validate(Request([glassRuled, drum]), free))
        {
            Console.WriteLine($"  {issue.Code}: {issue.Detail}");
        }

        // With bays to spare the rule costs a bay instead of an item.
        Console.WriteLine("\nthe same rule, three other scenes");
        Show("  unlimited bays, with the rule", Request([glassRuled, drum], bays: null));

        // A non-empty list is closed. A pallet nobody classified has no group, so it is in no
        // list and the glass refuses it as it refused the drum: a forgotten classification fails
        // closed, never open. The two crates cannot share the bay, and either one fills it alone,
        // so one of them is left behind.
        Show("  glass and an unclassified pallet", Request([glassRuled, Crate("pallet", null)]));

        // The rule is direct, not transitive. A carton (group B) may rest on the glass, and the
        // carton has no list of its own, so the drum may rest on the carton. The glass's list
        // says nothing about what sits two levels up: the weight of the whole column is the job
        // of max_top_load, max_stacked_items and max_stack_density.
        Show("  a taller bay with a carton between", Request([glassRuled, Crate("carton", "B"), drum], height: "1500"));
    }

    /// <summary>One 1200 x 800 x 500 mm crate: exactly the bay's floor, so a second one must stack.</summary>
    private static Node Crate(string id, string? group, string[]? accepts = null, bool onFloor = false)
    {
        var item = new Node
        {
            ["id"] = id,
            ["quantity"] = 1,
            ["weight"] = "200 kg",
            ["dimensions"] = new Node { ["length"] = "1200", ["width"] = "800", ["height"] = "500" },
        };
        if (group is not null)
        {
            item["stacking_group"] = group;
        }
        if (accepts is not null)
        {
            item["accepts_stacking_groups"] = new NodeArray([.. accepts.Select(accepted => (JsonNode)accepted)]);
        }
        if (onFloor)
        {
            item["must_be_on_floor"] = true;
        }
        return item;
    }

    private static JsonValue Request(Node[] items, int? bays = 1, string height = "1000")
    {
        var bay = new Node
        {
            ["id"] = "bay",
            ["max_payload"] = "2000 kg",
            ["inner_dimensions"] = new Node { ["length"] = "1200", ["width"] = "800", ["height"] = height },
        };
        if (bays is not null)
        {
            bay["quantity"] = bays;
        }
        // Counted work decides where the search stops, so a busy host cannot change the answer;
        // the wall clock is only a safety fuse against a genuine hang.
        var request = new Node
        {
            ["units"] = new Node { ["length"] = "mm" },
            ["configuration"] = new Node { ["time_limit_ms"] = 60000, ["effort_budget"] = new Node { ["max_restarts"] = 8 } },
            ["items"] = new NodeArray([.. items.Select(item => item.DeepClone())]),
            ["containers"] = new NodeArray(bay),
        };
        return JsonReader.Parse(request.ToJsonString());
    }

    /// <summary>Print each bay's stack from the floor up, then what was left behind and why.</summary>
    private static JsonObject Show(string label, JsonValue request)
    {
        var result = JsonApi.PackFromJson(request);
        var bays = Objects(result, "containers");
        Console.WriteLine($"{label}: {bays.Length} bay(s)");
        foreach (var (bay, number) in bays.Select((bay, index) => (bay, index + 1)))
        {
            var stack = Objects(bay, "placements").OrderBy(Height).Select(placement => Text(placement, "item_type"));
            Console.WriteLine($"    bay {number}, floor up: {string.Join(", ", stack)}");
        }
        foreach (var unpacked in Objects(result, "unpacked_items"))
        {
            Console.WriteLine($"    left behind: {Text(unpacked, "item_id")} ({Text(unpacked, "reason")})");
        }
        return result;
    }

    private static BigInteger Height(JsonObject placement) =>
        ((JsonInteger)((JsonObject)((JsonObject)placement.Require("position")).Require("z")).Require("ticks")).Value;

    private static JsonObject[] Objects(JsonObject value, string key) =>
        [.. ((JsonArray)value.Require(key)).Items.Cast<JsonObject>()];

    private static string Text(JsonObject value, string key) => ((JsonString)value.Require(key)).Value;
}
