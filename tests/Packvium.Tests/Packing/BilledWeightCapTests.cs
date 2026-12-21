using System;
using System.Collections.Generic;
using System.Linq;
using Packvium.Domain;
using Packvium.Packing;
using Packvium.Serialization;
using Xunit;

namespace Packvium.Tests.Packing;

/// <summary>
/// <c>max_containers</c> caps the boxes the billed-weight ceiling charges. Three 1,000 mm boxes
/// bill past 2^63 - 1 weight ticks together (divisor 1, in mm and lb); only as many boxes as the limit can
/// open, so the charge is that many of the dearest boxes. Each case is one request as JSON and as objects,
/// and both paths must agree.
/// </summary>
public sealed class BilledWeightCapTests
{
    private const string Detail =
        "must bill at most 9223372036854775807 weight ticks in all across the containers the items can open";

    /// <summary>A box type's side in millimetres and its stock; a null stock is unlimited.</summary>
    private sealed record Box(int Side, int? Stock);

    [Theory]
    [InlineData("shipping_cost", 1)]
    [InlineData("shipping_cost", 2)]
    [InlineData("lowest_landed_cost", 1)]
    [InlineData("lowest_landed_cost", 2)]
    public void ALimitBelowTheBoxesTheStockCouldOpenIsAdmittedOnBothPaths(string objective, long limit)
    {
        var boxes = new[] { new Box(1000, 3) };
        RequestRules.Check(Json(boxes, objective, limit));
        CheckObjects(boxes, objective, limit);
        var answer = JsonApi.PackFromJson(Json(boxes, objective, limit));
        Assert.Single(((JsonArray)answer.Require("containers")).Items);
    }

    [Theory]
    [InlineData("shipping_cost", 3)]
    [InlineData("shipping_cost", 5)]
    [InlineData("shipping_cost", null)]
    [InlineData("lowest_landed_cost", 3)]
    [InlineData("lowest_landed_cost", 5)]
    [InlineData("lowest_landed_cost", null)]
    public void ALimitThatLetsThreeBoxesOpenIsStillRefusedOnBothPaths(string objective, int? limit) =>
        AssertRefused([new Box(1000, 3)], objective, limit);

    [Fact]
    public void UnlimitedStockIsChargedOnlyUpToTheLimit()
    {
        Box[] boxes = [new Box(1000, null)];
        RequestRules.Check(Json(boxes, "shipping_cost", 1));
        CheckObjects(boxes, "shipping_cost", 1);
        AssertRefused(boxes, "shipping_cost", 3);
        AssertRefused(boxes, "shipping_cost", null);
    }

    [Fact]
    public void TheDearestTypesAreChargedFirstWhateverTheCatalogueOrder()
    {
        foreach (var order in new[] { new[] { new Box(1300, 1), new Box(1000, 3) }, new[] { new Box(1000, 3), new Box(1300, 1) } })
        {
            RequestRules.Check(Json(order, "shipping_cost", 1));
            CheckObjects(order, "shipping_cost", 1);
            AssertRefused(order, "shipping_cost", 2);
        }
        AssertRefused([new Box(1000, 3), new Box(2000, 1)], "shipping_cost", 1);
        AssertRefused([new Box(2000, 3)], "shipping_cost", 1);
    }

    [Fact]
    public void TheOuterSizeAndTheItemWeightStillCountUnderALimit()
    {
        var outer = Request([new Box(1000, 3)], "shipping_cost", 1, ", \"outer_dimensions\": {\"length\": \"1400\", \"width\": \"1400\", \"height\": \"1400\"}", "\"1000\"");
        var refusal = Assert.Throws<InvalidRequestException>(() => RequestRules.Check(JsonReader.Parse(outer)));
        Assert.Equal(("above_maximum", "/containers", Detail), (refusal.Reason, refusal.Field, refusal.Detail));
        var heavy = Request([new Box(1300, 1)], "shipping_cost", 1, "", "{\"value\": \"500000000000000000\", \"unit\": \"ticks\"}");
        refusal = Assert.Throws<InvalidRequestException>(() => RequestRules.Check(JsonReader.Parse(heavy)));
        Assert.Equal(("above_maximum", "/containers", Detail), (refusal.Reason, refusal.Field, refusal.Detail));
    }

    [Fact]
    public void TheTotalStopsExactlyAtTheCeiling()
    {
        var ceiling = new System.Numerics.BigInteger(long.MaxValue);
        static AdmissionCeiling.BilledContainer Type(long ticks) =>
            new(null, new Triple(0, 0, 0), null, 0, 0, ticks);
        AdmissionCeiling.TotalBilledWeight(3, 0, 1, "mm", "lb", [Type(long.MaxValue)], 1);
        Assert.Throws<InvalidRequestException>(() =>
            AdmissionCeiling.TotalBilledWeight(3, 1, 1, "mm", "lb", [Type(long.MaxValue)], 1));
        Assert.Throws<InvalidRequestException>(() =>
            AdmissionCeiling.TotalBilledWeight(3, 0, 1, "mm", "lb", [Type(long.MaxValue / 2 + 1)], 2));
        AdmissionCeiling.TotalBilledWeight(3, 0, 1, "mm", "lb", [Type(long.MaxValue / 2)], 2);
        Assert.True(ceiling > 0);
    }

    private static void AssertRefused(Box[] boxes, string objective, long? limit)
    {
        var json = Assert.Throws<InvalidRequestException>(() => RequestRules.Check(Json(boxes, objective, limit)));
        Assert.Equal(("above_maximum", "/containers", Detail), (json.Reason, json.Field, json.Detail));
        var objects = Assert.Throws<InvalidRequestException>(() => CheckObjects(boxes, objective, limit));
        Assert.Equal(("above_maximum", "/containers", Detail), (objects.Reason, objects.Field, objects.Detail));
    }

    private static void CheckObjects(Box[] boxes, string objective, long? limit)
    {
        var containers = boxes.Select((box, index) =>
            new Container($"box-{index}", Dimensions.Mm($"{box.Side}", $"{box.Side}", $"{box.Side}"), quantity: box.Stock)).ToList();
        var config = new PackingConfig(SolverProfile.Fast, maxContainers: limit, objective: objective,
            dimensionalWeightDivisor: 1, dimensionalWeightLengthUnit: "mm", dimensionalWeightWeightUnit: "lb");
        var cubes = new Item("cube", Dimensions.Mm("100", "100", "100"), quantity: 3);
        RequestObjects.Check([cubes], containers, config, []);
        Assert.Equal(limit, config.MaxContainers);
    }

    private static JsonValue Json(Box[] boxes, string objective, long? limit) =>
        JsonReader.Parse(Request(boxes, objective, limit, "", "\"1000\""));

    private static string Request(Box[] boxes, string objective, long? limit, string boxExtra, string weight)
    {
        var landed = objective == "lowest_landed_cost"
            ? ", \"rate_table\": {\"weight_brackets_g\": [1000, 500000000000], \"prices_minor\": [500, 900]}"
            : "";
        var containers = string.Join(", ", boxes.Select((box, index) =>
            $"{{\"id\": \"box-{index}\", {(box.Stock is { } stock ? $"\"quantity\": {stock}, " : "")}" +
            $"\"inner_dimensions\": {{\"length\": \"{box.Side}\", \"width\": \"{box.Side}\", \"height\": \"{box.Side}\"}}{landed}{boxExtra}}}"));
        var cap = limit is { } value ? value.ToString() : "null";
        return $$$"""
            {"units": {"length": "mm"},
             "configuration": {"solver_profile": "fast", "objective": "{{{objective}}}", "dimensional_weight_divisor": 1,
                               "dimensional_weight_length_unit": "mm", "dimensional_weight_weight_unit": "lb",
                               "max_containers": {{{cap}}} },
             "items": [{"id": "cube", "quantity": 3, "weight": {{{weight}}},
                        "dimensions": {"length": "100", "width": "100", "height": "100"}}],
             "containers": [{{{containers}}}]}
            """;
    }
}
