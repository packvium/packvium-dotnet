using System.Linq;
using Packvium.Commerce;
using Packvium.Domain;
using Packvium.Packing;
using Packvium.Serialization;
using Packvium.Units;
using Xunit;

namespace Packvium.Tests.Packing;

/// <summary>
/// What 1.11 changes for a caller: bottom gussets and standing pouches, the billed bound, the money
/// ceiling, the hull cap and the one measure grammar.
/// </summary>
public sealed class Release111BehaviourTests
{
    private static readonly Item Box = new("box", Dimensions.Mm("150", "80", "60"), Weight.Parse("400 g"));

    private static PackingResult PackOne(Container bag) =>
        new Packer(new PackingConfig(SolverProfile.Fast, 60_000)).Pack([Box], [bag]);

    private static long Mm(Length length) => length.Ticks / Length.TicksPerMm;

    [Fact]
    public void ABottomGussetLengthensTheLoopAlongTheBag()
    {
        var plain = PackOne(new Container("plain", Dimensions.Mm("200", "150", "100"), deformableBoundary: FlatBag.Kind));
        var gusseted = PackOne(new Container("gusseted", Dimensions.Mm("200", "150", "100"),
            deformableBoundary: FlatBag.GussetedBag, bottomGussetDepth: Length.Mm("60")));

        Assert.Equal("no_compatible_container_dimensions", Assert.Single(plain.Unpacked).Reason);
        Assert.Single(Assert.Single(gusseted.Containers).Placements);
    }

    [Fact]
    public void AStandingPouchPacksInItsUprightFrame()
    {
        var pouch = new Container("standing", Dimensions.Mm("200", "150", "100"), deformableBoundary: FlatBag.GussetedBag,
            bottomGussetDepth: Length.Mm("60"), bagOrientation: FlatBag.Standing);
        var achieved = Assert.Single(PackOne(pouch).Containers).AchievedDimensions!;

        Assert.Equal((60L, 80L, 150L), (Mm(achieved.Length), Mm(achieved.Width), Mm(achieved.Height)));
        Assert.Equal(new Girth(1, 2, 460 * Length.TicksPerMm, 0, 1, 150 * Length.TicksPerMm), pouch.SolvingFrame().Girth);
    }

    [Theory]
    [InlineData("standing", null, "bottom_gusset_depth is required when orientation is standing")]
    [InlineData("upside_down", "60", "orientation must be one of ['flat', 'standing']")]
    public void AStandingPouchNeedsABottomGusset(string orientation, string? bottom, string message) =>
        Assert.Contains(message, Assert.Throws<ObjectRefusal>(() => new Container("pouch", Dimensions.Mm("200", "150", "100"),
            deformableBoundary: FlatBag.GussetedBag, sideGussetDepth: Length.Mm("20"),
            bottomGussetDepth: bottom is null ? null : Length.Mm(bottom), bagOrientation: orientation)).Message);

    [Fact]
    public void AGussetFieldOnARigidContainerIsRefused() =>
        Assert.Contains("bottom_gusset_depth requires deformable_boundary gusseted_bag", Assert.Throws<ObjectRefusal>(() =>
            new Container("box", Dimensions.Mm("200", "150", "100"), bottomGussetDepth: Length.Mm("10"))).Message);

    [Fact]
    public void TheShippingCostBoundMeetsTheDimensionalWeight()
    {
        var result = JsonApi.PackFromJson(JsonReader.Parse("""
            {"units": {"length": "cm"},
             "configuration": {"objective": "shipping_cost", "dimensional_weight_divisor": 5000, "time_limit_ms": 60000,
                               "effort_budget": {"max_search_nodes": 100000},
                               "dimensional_weight_length_unit": "cm", "dimensional_weight_weight_unit": "kg"},
             "items": [{"id": "book", "quantity": 4, "weight": "500 g", "dimensions": {"length": "20", "width": "15", "height": "4"}}],
             "containers": [{"id": "carton", "tare_weight": "150 g", "inner_dimensions": {"length": "30", "width": "20", "height": "20"}}]}
            """));
        var bound = ((JsonArray)((JsonObject)result.Require("optimality")).Require("lower_bound")).Items;

        Assert.Equal(19_200_000_000, ((JsonInteger)bound[1]).Value);
    }

    [Fact]
    public void ARateTablePastTheMoneyCeilingIsRefused()
    {
        var refusal = Assert.Throws<InvalidRequestException>(() => JsonApi.PackFromJson(JsonReader.Parse("""
            {"configuration": {"objective": "lowest_landed_cost", "dimensional_weight_divisor": 5000},
             "items": [{"id": "box", "dimensions": {"length": "50", "width": "50", "height": "50"}}],
             "containers": [{"id": "carton", "inner_dimensions": {"length": "100", "width": "100", "height": "100"},
                             "rate_table": {"weight_brackets_g": [1000], "prices_minor": [9007199254740000],
                                            "fuel_surcharge_permille": 100}}]}
            """)));

        Assert.Equal(("above_maximum", "/containers/0/rate_table"), (refusal.Reason, refusal.Field));
    }

    [Fact]
    public void TheSameRateTableIsRefusedOnObjects() =>
        Assert.Equal("above_maximum", Assert.Throws<InvalidRequestException>(() =>
            new Packer(new PackingConfig(objective: "lowest_landed_cost", dimensionalWeightDivisor: 5000)).Pack(
                [new Item("box", Dimensions.Mm("50", "50", "50"))],
                [new Container("carton", Dimensions.Mm("100", "100", "100"),
                    rateTable: new RateTable([1000], [9_007_199_254_740_000], 0, 100))])).Reason);

    [Fact]
    public void AQuoteAboveTheCeilingIsRefusedRatherThanAnswered()
    {
        var document = JsonReader.Parse("""
            {"tariffs": [{"carrier_id": "c", "service_id": "s",
                          "versions": [{"effective_at": 0, "dimensional_weight_divisor": 1,
                                        "cost_per_dimensional_kg_minor": {"z": 9007199254740991},
                                        "minimum_charge_minor": 0, "fuel_surcharge_permille": 0, "accessorials": []}]}],
             "policy_rules": [], "catalogs": []}
            """);
        var refusal = Assert.Throws<CommerceInputException>(() => CommerceApi.Quote(document, JsonReader.Parse("""
            {"carrier_id": "c", "service_id": "s", "tariff_version": 1, "zone": "z",
             "actual_weight_g": 2000, "volume_mm3": 1}
            """)));

        Assert.Equal("quote amount 18014398509481982 is above 9007199254740991 and cannot be represented exactly",
            refusal.Message);
    }

    [Fact]
    public void AHullListsAtMostThirtyTwoVertices()
    {
        var vertices = Enumerable.Range(0, 33).Select(index => new Vertex(index, index % 2, index % 3)).ToArray();

        Assert.Equal("above_maximum", Assert.Throws<ObjectRefusal>(() => new Item("wedge", Dimensions.Mm("40", "40", "40"),
            shapeType: ShapeType.ConvexHull, hullVertices: vertices)).Reason);
    }

    [Theory]
    [InlineData("1e3 mm")]
    [InlineData("1_000 mm")]
    [InlineData(".5 in")]
    [InlineData("5. in")]
    [InlineData("١٢ mm")]
    public void OnlyTheSharedMeasureGrammarIsRead(string text) =>
        Assert.Equal("wrong_type", Assert.Throws<UnitRefusal>(() => Length.Parse(text)).Reason);
}
