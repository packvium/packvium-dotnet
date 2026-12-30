using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Packvium.Serialization;
using Packvium.Validation;
using Xunit;

namespace Packvium.Tests.Algorithms;

/// <summary>
/// An order the effort budget cut while choosing among boxes is finished. The finishing
/// step gets the budget once more, never touches an answer that is whole, and never lifts a
/// reported counter past its limit.
/// </summary>
public sealed class FinishedOrderTests
{
    private const int Budget = 200;

    private const string Items = """
        {"id":"book","quantity":3,"dimensions":{"length":"180","width":"130","height":"40"}},
        {"id":"mug","quantity":3,"dimensions":{"length":"110","width":"100","height":"90"}},
        {"id":"lamp","quantity":2,"dimensions":{"length":"190","width":"110","height":"100"}}
        """;

    /// <summary>Forty box types, <paramref name="stock"/> of each.</summary>
    private static string ManyBoxes(int stock) => string.Join(",", Enumerable.Range(0, 40).Select(index =>
        string.Create(CultureInfo.InvariantCulture,
            $$$"""{"id":"box-{{{index:D2}}}","quantity":{{{stock}}},"inner_dimensions":{"length":"{{{200 + 6 * index}}}","width":"{{{160 + 4 * index}}}","height":"{{{120 + 3 * index}}}"}}""")));

    private static JsonValue Request(string profile = "fast", int budget = Budget, string configuration = "",
        string items = Items, string? containers = null) =>
        JsonReader.Parse(string.Create(CultureInfo.InvariantCulture, $$$"""
            {"units":{"length":"mm"},
             "configuration":{"solver_profile":"{{{profile}}}","time_limit_ms":60000,
                              "effort_budget":{"max_search_nodes":{{{budget}}}}{{{configuration}}}},
             "items":[{{{items}}}],
             "containers":[{{{containers ?? ManyBoxes(4)}}}]}
            """));

    private static IEnumerable<JsonObject> List(JsonObject result, string key) =>
        ((JsonArray)result.Require(key)).Items.Cast<JsonObject>();

    private static string Text(JsonObject entry, string key) => ((JsonString)entry.Require(key)).Value;

    private static int Placed(JsonObject result) =>
        List(result, "containers").Sum(box => ((JsonArray)box.Require("placements")).Items.Length);

    [Theory]
    [InlineData("fast")]
    [InlineData("balanced")]
    [InlineData("quality")]
    public void ABudgetSpentChoosingABoxLeavesNoUnitBehind(string profile)
    {
        var request = Request(profile);
        var result = JsonApi.PackFromJson(request);

        Assert.Empty(List(result, "unpacked_items"));
        Assert.Equal(8, Placed(result));
        Assert.Empty(ResultValidation.Validate(request, result));
    }

    [Theory]
    [InlineData("fast")]
    [InlineData("quality")]
    public void TheAnswerStillSaysTheBudgetStoppedItAndNoCounterPassesItsLimit(string profile)
    {
        var algorithm = (JsonObject)JsonApi.PackFromJson(Request(profile)).Require("algorithm");
        var metrics = (JsonObject)algorithm.Require("metrics");

        Assert.True(((JsonBool)algorithm.Require("effort_limit_reached")).Value);
        Assert.True(((JsonInteger)metrics.Require("search_nodes_expanded")).Value <= Budget);
    }

    [Fact]
    public void TwoRunsFinishTheOrderTheSameWay()
    {
        string Containers() => PythonJson.Dumps(JsonApi.PackFromJson(Request("quality")).Require("containers"), false);

        Assert.Equal(Containers(), Containers());
    }

    [Fact]
    public void ABoxCountLimitStopsTheFinishingStep()
    {
        var result = JsonApi.PackFromJson(Request(configuration: ",\"max_containers\":1"));

        Assert.Single(List(result, "containers"));
        Assert.Equal(["effort_limit"], List(result, "unpacked_items").Select(unit => Text(unit, "reason")).Distinct());
    }

    [Fact]
    public void NoBoxIsOpenedPastItsStock()
    {
        var result = JsonApi.PackFromJson(Request(containers: ManyBoxes(1)));
        var opened = List(result, "containers").Select(box => Text(box, "container_type")).ToList();

        Assert.Empty(List(result, "unpacked_items"));
        Assert.Equal(opened.Count, opened.Distinct().Count());
    }

    [Fact]
    public void ABudgetThatStopsMidBoxDoesNotOpenASecondOne()
    {
        var result = JsonApi.PackFromJson(Request(budget: 5,
            containers: """{"id":"crate","inner_dimensions":{"length":"900","width":"900","height":"900"}}"""));

        // The crate still has room. The step refills it first, and its own five nodes end there.
        Assert.Single(List(result, "containers"));
        Assert.NotEmpty(List(result, "unpacked_items"));
    }

    [Fact]
    public void AnItemThatFitsNoBoxStaysExplainedAndTheRestShip()
    {
        const string mast = """,{"id":"mast","quantity":1,"dimensions":{"length":"5000","width":"10","height":"10"}}""";
        var result = JsonApi.PackFromJson(Request(items: Items + mast));

        Assert.Equal([("mast#1", "no_compatible_container_dimensions")],
            List(result, "unpacked_items").Select(unit => (Text(unit, "item_id"), Text(unit, "reason"))));
    }
}
