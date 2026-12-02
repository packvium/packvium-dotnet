using System;
using System.Linq;
using Packvium.Domain;
using Packvium.Packing;
using Packvium.Serialization;
using Packvium.Units;
using Xunit;

namespace Packvium.Tests.Packing;

/// <summary>
/// The behaviour 1.9 changes, each expectation the answer the tag's Python gives to the same request:
/// the admission ceilings on both paths and a nesting column, and where a billed weight past the
/// 64-bit range still stops this port.
/// </summary>
public sealed class Release19BehaviourTests
{
    private const string Carton = """
        "containers": [{"id": "c", "inner_dimensions": {"length": "100", "width": "100", "height": "100"}}]
        """;

    /// <summary>Two 10^9-tick cubes billed on a 10^10-tick container, whose dimensional weight passes 2^63.</summary>
    private const string VastParcel = """
        "items": [{"id": "a", "quantity": 2,
                   "dimensions": {"length": {"value": "1000000000", "unit": "ticks"}, "width": {"value": "1000000000", "unit": "ticks"},
                                  "height": {"value": "1000000000", "unit": "ticks"}},
                   "weight": {"value": "1099511627776", "unit": "ticks"}}],
        "containers": [{"id": "c", "cost_minor": 5,
                        "inner_dimensions": {"length": {"value": "10000000000", "unit": "ticks"},
                                             "width": {"value": "10000000000", "unit": "ticks"},
                                             "height": {"value": "10000000000", "unit": "ticks"}},
                        "rate_table": {"weight_brackets_g": [1000, 1000000000000000], "prices_minor": [10, 20]}}]
        """;

    private static JsonObject Pack(string body) => JsonApi.PackFromJson(JsonReader.Parse("{" + body + "}"));

    private static string Refusal(string body) => Assert.ThrowsAny<InvalidRequestException>(() => Pack(body)).Message;

    /// <summary>
    /// The reference engine carries this billed weight past 2^63 and answers; this port, as at 1.8,
    /// stops on its 64-bit weight rather than rank a wrapped number.
    /// </summary>
    [Theory]
    [InlineData("shipping_cost")]
    [InlineData("lowest_landed_cost")]
    public void ABilledWeightPastSixtyFourBitsStopsThePack(string objective)
    {
        var error = Assert.Throws<OverflowException>(() => Pack($$"""
            "configuration": {"objective": "{{objective}}", "dimensional_weight_divisor": 5000, "solver_profile": "fast"},
            """ + VastParcel));
        Assert.Equal("weight exceeds the 64-bit tick range", error.Message);
    }

    [Fact]
    public void ABoxPastTenToTheThirtyCubicTicksIsRefused() =>
        Assert.Equal("invalid_request: /items/0/dimensions: must enclose at most 10^30 cubic ticks", Refusal("""
            "items": [{"id": "a", "dimensions": {"length": {"value": "1000000000000", "unit": "ticks"},
                       "width": {"value": "1000000000000", "unit": "ticks"}, "height": {"value": "1000001", "unit": "ticks"}}}],
            """ + Carton));

    [Fact]
    public void AShipmentPastSixtyFourBitsOfWeightIsRefused() =>
        Assert.Equal("invalid_request: /items: must weigh at most 9223372036854775807 ticks in all, with the heaviest tare", Refusal("""
            "items": [{"id": "a", "quantity": 2, "dimensions": {"length": "10", "width": "10", "height": "10"},
                       "weight": {"value": "4611686018427387904", "unit": "ticks"}}],
            """ + Carton));

    [Fact]
    public void AZeroSideIsRefused() =>
        Assert.Equal("invalid_request: /items/0/dimensions/length: must be positive", Refusal("""
            "items": [{"id": "a", "dimensions": {"length": "0", "width": "10", "height": "10"}}],
            """ + Carton));

    [Fact]
    public void AnObstacleOutsideItsContainerIsRefused() =>
        Assert.Equal("invalid_request: /containers/0/obstacles/0: lies outside inner_dimensions", Refusal("""
            "items": [{"id": "a", "dimensions": {"length": "10", "width": "10", "height": "10"}}],
            "containers": [{"id": "c", "inner_dimensions": {"length": "100", "width": "100", "height": "100"},
                            "obstacles": [{"id": "pillar", "origin": {"x": "95", "y": "0", "z": "0"},
                                           "dimensions": {"length": "10", "width": "10", "height": "10"}}]}]
            """));

    [Fact]
    public void TheObjectPathRefusesAtTheSameCeilings()
    {
        var carton = new Container("c", Dimensions.OfTicks(1600, 1600, 1600));
        var vast = Assert.ThrowsAny<InvalidRequestException>(() => new Packer().Pack(
            [new Item("a", Dimensions.OfTicks(1_000_000_000_000, 1_000_000_000_000, 1_000_001))], [carton]));
        Assert.Equal("invalid_request: /items/0/dimensions: must enclose at most 10^30 cubic ticks", vast.Message);
        var heavy = Assert.ThrowsAny<InvalidRequestException>(() => new Packer().Pack(
            [new Item("a", Dimensions.OfTicks(10, 10, 10), weight: new Weight(1L << 62), quantity: 2)], [carton]));
        Assert.Equal("invalid_request: /items: must weigh at most 9223372036854775807 ticks in all, with the heaviest tare", heavy.Message);
    }

    [Fact]
    public void ADeepNestingColumnNestsInPairs()
    {
        Assert.Equal([0L, 7, 14, 21, 28], Enumerable.Range(0, 5).Select(layer => Nesting.ColumnLayerZ(layer, 10, 3)));
        Assert.Equal([0L, 3, 13, 16, 26], Enumerable.Range(0, 5).Select(layer => Nesting.ColumnLayerZ(layer, 10, 7)));
        Assert.Equal((7L, 6L, 0L), (Nesting.ColumnLayers(50, 10, 7), Nesting.ColumnLayers(50, 10, 3), Nesting.ColumnLayers(9, 10, 3)));
    }
}
