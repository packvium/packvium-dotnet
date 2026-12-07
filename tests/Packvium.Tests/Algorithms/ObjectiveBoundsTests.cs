using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Packvium.Algorithms;
using Packvium.Domain;
using Packvium.Serialization;
using Xunit;
using Capacity = Packvium.Algorithms.ObjectiveBounds.Capacity;
using Run = Packvium.Algorithms.ObjectiveBounds.Run;

namespace Packvium.Tests.Algorithms;

/// <summary>
/// The request's lower bound against the shared scene <c>conformance/scene/objective-bounds.json</c>:
/// every case and edge through the formulas, and every untruncated case read from its fixture as
/// the JSON adapter reads it. Then the statement a result makes against its bound.
/// </summary>
public sealed class ObjectiveBoundsTests
{
    [Fact]
    public void EverySceneCaseAndEdgeGivesTheSharedBound()
    {
        var scene = Scene();
        var cases = Entries(scene, "cases").Concat(Entries(scene, "edges")).ToList();
        Assert.True(cases.Count > 400, "the scene quietly emptied itself");
        var wrong = new List<string>();
        foreach (var entry in cases)
        {
            var instances = ((JsonArray)entry.Require("instances")).Items.Cast<JsonObject>().ToList();
            var volumes = instances.Select(instance => new Run(Big(instance.Require("volume")), 1)).ToList();
            var weights = instances.Select(instance => new Run(Big(instance.Require("weight")), 1)).ToList();
            var values = instances.Select(instance => new Run(Big(instance.Require("value")), 1)).ToList();
            var nests = instances.Any(instance => ((JsonBool)instance.Require("shrinks")).Value);
            List<Capacity> capacities = [.. ((JsonArray)entry.Require("containers")).Items.Cast<JsonObject>().Select(CapacityOf)];
            if (!Same(ObjectiveBounds.Vector(volumes, weights, nests, capacities), entry.Require("bounds")))
            {
                wrong.Add(Name(entry));
            }
            wrong.AddRange(Objectives(entry).Where(objective => !Same(
                ObjectiveBounds.ObjectiveVector(volumes, weights, values, nests, capacities, objective.Key), objective.Value))
                .Select(objective => $"{Name(entry)} {objective.Key}"));
        }
        Assert.Empty(wrong);
    }

    [Fact]
    public void EveryBilledSceneEntryGivesTheSharedBound()
    {
        var billed = Entries(Scene(), "billed").ToList();
        Assert.True(billed.Count > 10, "the scene's billed entries quietly emptied themselves");
        var wrong = new List<string>();
        foreach (var entry in billed)
        {
            var instances = ((JsonArray)entry.Require("instances")).Items.Cast<JsonObject>().ToList();
            var containers = ((JsonArray)entry.Require("containers")).Items.Cast<JsonObject>().ToList();
            var computed = ObjectiveBounds.BilledVector(
                instances.Select(instance => new Run(Big(instance.Require("volume")), 1)),
                instances.Select(instance => new Run(Big(instance.Require("weight")), 1)),
                instances.Any(instance => ((JsonBool)instance.Require("shrinks")).Value),
                [.. containers.Select(CapacityOf)], ((JsonString)entry.Require("objective")).Value,
                [.. containers.Select(BillingOf)]);
            if (!Same(computed, entry.Require("vector")))
            {
                wrong.Add(Name(entry));
            }
        }
        Assert.Empty(wrong);
    }

    [Fact]
    public void EveryBilledFixtureIsBoundFromItsOwnConfiguration()
    {
        var wrong = new List<string>();
        var read = 0;
        foreach (var entry in Entries(Scene(), "billed").Where(entry => Name(entry).EndsWith(".json", StringComparison.Ordinal)))
        {
            var path = Path.Combine(Conformance.ConformanceTests.CorpusDirectory(), "conformance", "fixtures",
                ((JsonString)entry.Require("fixture")).Value);
            var call = RequestReader.Read(JsonReader.Parse(File.ReadAllBytes(path)));
            var computed = ObjectiveBounds.ForRequest(call.Items,
                [.. call.Containers.Select(container => container.SolvingFrame())],
                ((JsonString)entry.Require("objective")).Value, call.Configuration);
            if (!Same(computed?.ToArray(), entry.Require("vector")))
            {
                wrong.Add(Name(entry));
            }
            read++;
        }
        Assert.Empty(wrong);
        Assert.True(read > 10, $"only {read} billed fixtures read");
    }

    [Fact]
    public void EveryUntruncatedFixtureIsReadAsTheSceneReadsIt()
    {
        var scene = Scene();
        var wrong = new List<string>();
        var read = 0;
        foreach (var entry in Entries(scene, "cases").Where(entry => !((JsonBool)entry.Require("truncated")).Value))
        {
            var path = Path.Combine(Conformance.ConformanceTests.CorpusDirectory(), "conformance", "fixtures",
                ((JsonString)entry.Require("fixture")).Value);
            var call = RequestReader.Read(JsonReader.Parse(File.ReadAllBytes(path)));
            // The engine bounds what it packs: a pallet's widened solving frame, not its deck.
            call = call with { Containers = [.. call.Containers.Select(container => container.SolvingFrame())] };
            if (!Same(ObjectiveBounds.Vector(call.Items, call.Containers), entry.Require("bounds")))
            {
                wrong.Add(Name(entry));
            }
            wrong.AddRange(Objectives(entry).Where(objective => !Same(
                ObjectiveBounds.ObjectiveVector(call.Items, call.Containers, objective.Key), objective.Value))
                .Select(objective => $"{Name(entry)} {objective.Key}"));
            read++;
        }
        Assert.Empty(wrong);
        Assert.True(read > 400, $"only {read} fixtures read");
    }

    [Fact]
    public void DegenerateCapacitiesAreReadAsEveryPortReadsThem()
    {
        Assert.Equal([2, 0, 0, 0, 0], Bound([(0, 2)], [(1, 2)], new Capacity(-1, 1000, 100, 10, 5, null, 1, 3)));
        Assert.Equal([0, 1, 3, 1_000_000, 0], Bound([(0, 2)], [(1, 2)], new Capacity(-1, 1000, 100, 10, 5, null, null, 3)));
        Assert.Equal([1, 0, 0, 0, 0], Bound([(1, 1)], [(0, 1)], new Capacity(1000, 1000, 100, 10, 0, 0, null, 0)));
        Assert.Equal([1, 0, 0, 0, 0], Bound([(1, 1)], [(0, 1)]));
        Assert.Equal([0, 1, 0, 999_000, 100_000], Bound([(1, 1)], [(0, 1)], new Capacity(1000, 1000, 100, 10, 0, null, null, 0)));
    }

    [Fact]
    public void AnAttainedBoundIsStatedWholeAndCarriesNoGap()
    {
        var fields = ObjectiveBounds.Statement([0, 1, 5, 7, 9], [0, 1, 5, 7, 9])!.Value;
        Assert.Equal(["lower_bound"], fields.Select(field => field.Key));
        Assert.Equal([0L, 1, 5, 7, 9], (IEnumerable<long>)fields[0].Value);
    }

    [Fact]
    public void AMissedBoundStatesItsPrefixAndTheGapOnTheFirstMiss()
    {
        var fields = ObjectiveBounds.Statement([0, 3, 5], [0, 2, 9])!.Value.ToDictionary(field => field.Key, field => field.Value);
        Assert.Equal([0L, 2], (IEnumerable<long>)fields["lower_bound"]);
        Assert.Equal(1L, fields["gap_key"]);
        Assert.Equal(1L, fields["absolute_gap"]);
        Assert.Equal(new RelativeGap(1, 2), fields["relative_gap"]);
    }

    [Fact]
    public void AGapOverAZeroBoundHasNoRelativeGap()
    {
        var fields = ObjectiveBounds.Statement([2, 1], [0, 1])!.Value;
        Assert.Equal(["lower_bound", "gap_key", "absolute_gap"], fields.Select(field => field.Key));
    }

    [Fact]
    public void AScoreBelowItsBoundOrAGapPastTheCeilingStatesNothing()
    {
        Assert.Null(ObjectiveBounds.Statement([0, 0], [0, 1]));
        Assert.Null(ObjectiveBounds.Statement([0, ObjectiveBounds.MaxBoundValue + 1], [0, 0]));
    }

    [Fact]
    public void TheRateObjectivesGetNoBound()
    {
        Item[] items = [new("a", Dimensions.OfTicks(10, 10, 10), quantity: 2)];
        Container[] containers = [new("box", Dimensions.OfTicks(10, 10, 20), costMinor: 7)];
        Assert.Equal([0L, 1, 7, 0, 1_000_000], ObjectiveBounds.ForRequest(items, containers, "default")!.Value);
        Assert.Equal([0L, 7, 1, 0, 1_000_000], ObjectiveBounds.ForRequest(items, containers, "lowest_cost")!.Value);
        Assert.Equal([0L, 0, 1, 7, 0], ObjectiveBounds.ForRequest(items, containers, "maximum_value")!.Value);
        Assert.Equal([0L, 20, 1, 7, 0], ObjectiveBounds.ForRequest(items, containers, "open_dimension_height")!.Value);
        Assert.Equal([0L, 0, 1, 7, 0], ObjectiveBounds.ForRequest(items, containers, "maximum_volume")!.Value);
        // Without a configuration there is no dimensional-weight divisor to bill by.
        Assert.Null(ObjectiveBounds.ForRequest(items, containers, "shipping_cost"));
        Assert.Null(ObjectiveBounds.ForRequest(items, containers, "lowest_landed_cost"));
    }

    private static long[] Bound((long Volume, long Count)[] volumes, (long Weight, long Count)[] weights,
        params Capacity[] capacities) =>
        ObjectiveBounds.Vector(volumes.Select(run => new Run(run.Volume, run.Count)),
            weights.Select(run => new Run(run.Weight, run.Count)), false, [.. capacities])
        ?? throw new InvalidOperationException("no bound");

    private static Capacity CapacityOf(JsonObject container) => new(Big(container.Require("usable")),
        Big(container.Require("inner")), Big(container.Require("base_area")), (long)Big(container.Require("height")),
        Optional(container.Require("payload")), Optional(container.Require("max_items")),
        Optional(container.Require("quantity")), (long)Big(container.Require("cost_minor")));

    private static ObjectiveBounds.Billing BillingOf(JsonObject container) => new(
        (BigInteger)Big(container.Require("tare")), (BigInteger)Big(container.Require("dimensional")),
        [.. ((JsonArray)container.Require("brackets")).Items.Cast<JsonArray>().Select(bracket =>
            ((BigInteger)Big(bracket.Items[0]), bracket.Items[1] is JsonNull ? (BigInteger?)null : (BigInteger)Big(bracket.Items[1])))]);

    private static long? Optional(JsonValue value) => value is JsonNull ? null : (long)Big(value);

    private static Int128 Big(JsonValue value) => value switch
    {
        JsonInteger integer => (Int128)integer.Value,
        JsonString text => (Int128)BigInteger.Parse(text.Value, System.Globalization.CultureInfo.InvariantCulture),
        _ => throw new ArgumentException($"not an integer: {value}"),
    };

    private static bool Same(long[]? computed, JsonValue expected) => expected is JsonNull
        ? computed is null
        : computed is not null && computed.SequenceEqual(((JsonArray)expected).Items.Select(key => (long)Big(key)));

    private static IEnumerable<KeyValuePair<string, JsonValue>> Objectives(JsonObject entry) =>
        ((JsonObject)entry.Require("objectives")).Members;

    private static string Name(JsonObject entry) =>
        ((JsonString)(entry.GetPresent("name") ?? entry.Require("fixture"))).Value;

    private static IEnumerable<JsonObject> Entries(JsonObject scene, string key) =>
        ((JsonArray)scene.Require(key)).Items.Cast<JsonObject>();

    private static JsonObject Scene()
    {
        var path = Path.Combine(Conformance.ConformanceTests.CorpusDirectory(), "conformance", "scene",
            "objective-bounds.json");
        if (!File.Exists(path))
        {
            Assert.Skip(Conformance.ConformanceTests.CorpusAbsent(path));
        }
        var scene = (JsonObject)JsonReader.Parse(File.ReadAllBytes(path));
        Assert.Equal("packvium-objective-bounds/v2", ((JsonString)scene.Require("format")).Value);
        return scene;
    }
}
