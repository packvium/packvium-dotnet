using System.Linq;
using Packvium.Serialization;
using Xunit;

namespace Packvium.Tests.Algorithms;

/// <summary>: under <c>lowest_cost</c> the greedy plan keeps the cheaper of two round rules.</summary>
public sealed class ProjectedCostPlanTests
{
    private static JsonObject Pack(string profile) => JsonApi.PackFromJson(JsonReader.Parse("""
        {"items": [{"id": "cube", "quantity": 8, "dimensions": {"length": "100", "width": "100", "height": "100"}}],
         "containers": [{"id": "dear", "cost_minor": 1000, "inner_dimensions": {"length": "200", "width": "200", "height": "200"}},
                        {"id": "cheap", "cost_minor": 100, "inner_dimensions": {"length": "200", "width": "200", "height": "100"}}],
         "configuration": {"objective": "lowest_cost", "solver_profile": "PROFILE", "time_limit_ms": 60000,
                           "effort_budget": {"max_candidates_evaluated": 1000000}}}
        """.Replace("PROFILE", profile)));

    /// <summary>Two cheap boxes at 200 beat the one dear box at 1000 that seats more pieces first.</summary>
    [Theory]
    [InlineData("fast")]
    [InlineData("balanced")]
    [InlineData("quality")]
    public void TwoCheapBoxesBeatOneDearOne(string profile)
    {
        var result = Pack(profile);
        var score = ((JsonArray)result.Require("score")).Items.Take(3).Select(v => (long)((JsonInteger)v).Value);
        Assert.Equal([0L, 200L, 2L], score);
        var boxes = ((JsonArray)result.Require("containers")).Items.Cast<JsonObject>()
            .Select(box => ((JsonString)box.Require("container_type")).Value);
        Assert.Equal(["cheap", "cheap"], boxes);
    }
}
