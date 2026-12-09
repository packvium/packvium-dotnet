using System.Linq;
using Packvium.Commerce;
using Packvium.Domain;
using Packvium.Packing;
using Packvium.Serialization;
using Packvium.Units;
using Xunit;

namespace Packvium.Tests.Packing;

/// <summary>
/// What 1.12 changes for a caller: the money ceiling over sums, the commerce integer cap, ASCII-only
/// trimming of measures, one order for unplaced items, and a container quantity past 32 bits.
/// </summary>
public sealed class Release112BehaviourTests
{
    private const string CostTooHigh =
        "invalid_request: /containers: must cost at most 9007199254740991 minor units in all across the containers the items can open";

    private static JsonValue TwoCubes(string container) => JsonReader.Parse($$$"""
        {"items": [{"id": "cube", "quantity": 2, "dimensions": {"length": "50", "width": "50", "height": "50"}}],
         "containers": [{{{container}}}]}
        """);

    [Fact]
    public void TheContainersTheItemsCanOpenMayNotCostMoreThanTheCeilingInAll()
    {
        var refusal = Assert.Throws<InvalidRequestException>(() => JsonApi.PackFromJson(TwoCubes("""
            {"id": "box", "cost_minor": 5000000000000000, "inner_dimensions": {"length": "100", "width": "100", "height": "100"}}
            """)));

        Assert.Equal(("above_maximum", "/containers", CostTooHigh), (refusal.Reason, refusal.Field, refusal.Message));
    }

    [Fact]
    public void AQuantityOfOneOpensOnlyOneOfTheDearestType() =>
        Assert.Equal("feasible", JsonApi.PackFromJson(TwoCubes("""
            {"id": "box", "quantity": 1, "cost_minor": 5000000000000000,
             "inner_dimensions": {"length": "100", "width": "100", "height": "100"}}
            """)).Require("status") is JsonString status ? status.Value : null);

    [Fact]
    public void TheSameSumIsRefusedOnObjects() =>
        Assert.Equal(CostTooHigh, Assert.Throws<InvalidRequestException>(() => new Packer().Pack(
            [new Item("cube", Dimensions.Mm("50", "50", "50"), quantity: 2)],
            [new Container("box", Dimensions.Mm("100", "100", "100"), costMinor: 5_000_000_000_000_000)])).Message);

    [Fact]
    public void TheTopBracketsMayNotBillMoreThanTheCeilingInAll()
    {
        var refusal = Assert.Throws<InvalidRequestException>(() => JsonApi.PackFromJson(TwoCubes("""
            {"id": "box", "inner_dimensions": {"length": "100", "width": "100", "height": "100"},
             "rate_table": {"weight_brackets_g": [1000], "prices_minor": [5000000000000000]}}
            """)));

        Assert.Equal(("/containers", "must bill at most 9007199254740991 minor units in all across the containers the items can open"),
            (refusal.Field, refusal.Message.Split(": ", 3)[2]));
    }

    [Fact]
    public void AContainerQuantityPastThirtyTwoBitsIsReadAtItsStatedValue()
    {
        var result = JsonApi.PackFromJson(JsonReader.Parse("""
            {"items": [{"id": "cube", "dimensions": {"length": "50", "width": "50", "height": "50"}}],
             "containers": [{"id": "box", "quantity": 9007199254740991,
                             "inner_dimensions": {"length": "100", "width": "100", "height": "100"}}]}
            """));

        Assert.Equal("feasible", ((JsonString)result.Require("status")).Value);
    }

    [Theory]
    [InlineData(9_007_199_254_740_992)]
    [InlineData(-9_007_199_254_740_992)]
    public void ACommerceIntegerPastTheCeilingIsRefused(long weight)
    {
        var document = JsonReader.Parse("""
            {"tariffs": [{"carrier_id": "c", "service_id": "s",
                          "versions": [{"effective_at": 0, "dimensional_weight_divisor": 1,
                                        "cost_per_dimensional_kg_minor": {"z": 1},
                                        "minimum_charge_minor": 0, "fuel_surcharge_permille": 0, "accessorials": []}]}],
             "policy_rules": [], "catalogs": []}
            """);
        var request = JsonReader.Parse($$"""
            {"carrier_id": "c", "service_id": "s", "tariff_version": 1, "zone": "z",
             "actual_weight_g": {{weight}}, "volume_mm3": 1}
            """);

        Assert.EndsWith("expected an exact integer", Assert.Throws<CommerceInputException>(() => CommerceApi.Quote(document, request)).Message);
    }

    [Theory]
    [InlineData("\u00a0100 mm")]
    [InlineData("100 mm\u00a0")]
    [InlineData("\u2003100 mm")]
    [InlineData("100\u00a0mm")]
    public void OnlyAsciiSpacesAreTrimmed(string text) =>
        Assert.Equal("wrong_type", Assert.Throws<UnitRefusal>(() => Length.Parse(text)).Reason);

    [Fact]
    public void ANoBreakSpaceInsideAMeasureReadsAsASpace() =>
        Assert.Equal(Length.Parse("2 1/2 in").Ticks, Length.Parse("\t2\u00a01/2 in\n").Ticks);

    [Fact]
    public void UnplacedItemsAreListedInRequestOrderThenByInstance()
    {
        // The search leaves the spares out in descending instance order; the answer lists them as the request does.
        var result = JsonApi.PackFromJson(JsonReader.Parse("""
            {"configuration": {"time_limit_ms": 60000, "effort_budget": {"max_search_nodes": 1000000}},
             "items": [{"id": "linked-a", "group": "set", "dimensions": {"length": "90", "width": "90", "height": "90"}},
                       {"id": "linked-b", "group": "set", "dimensions": {"length": "90", "width": "90", "height": "90"}},
                       {"id": "spare", "quantity": 2, "dimensions": {"length": "200", "width": "90", "height": "90"}}],
             "containers": [{"id": "box", "quantity": 2, "inner_dimensions": {"length": "100", "width": "100", "height": "100"}}]}
            """));
        var unpacked = ((JsonArray)result.Require("unpacked_items")).Items
            .Select(entry => ((JsonString)((JsonObject)entry).Require("item_id")).Value);

        Assert.Equal(["linked-a#1", "linked-b#1", "spare#1", "spare#2"], unpacked);
    }
}
