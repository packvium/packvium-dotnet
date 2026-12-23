using System.Linq;
using Packvium.Serialization;
using Xunit;

namespace Packvium.Tests.Algorithms;

/// <summary>: under <c>lowest_cost</c> the greedy plan keeps the cheaper of two round rules.</summary>
public sealed class ProjectedCostPlanTests
{
    private static JsonObject Pack(string profile, string extra = "", int budget = 1000000) => JsonApi.PackFromJson(JsonReader.Parse("""
        {"items": [{"id": "cube", "quantity": 8, "dimensions": {"length": "100", "width": "100", "height": "100"}}],
         "containers": [{"id": "dear", "cost_minor": 1000, "inner_dimensions": {"length": "200", "width": "200", "height": "200"}},
                        {"id": "cheap", "cost_minor": 100, "inner_dimensions": {"length": "200", "width": "200", "height": "100"}}],
         "configuration": {EXTRA "objective": "lowest_cost", "solver_profile": "PROFILE", "time_limit_ms": 60000,
                           "effort_budget": {"max_candidates_evaluated": BUDGET}}}
        """.Replace("PROFILE", profile).Replace("EXTRA", extra)
            .Replace("BUDGET", budget.ToString(System.Globalization.CultureInfo.InvariantCulture))));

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

    /// <summary>Every budget either finds the cheaper plan or says a larger one could change the answer.</summary>
    [Fact]
    public void ACheaperPlanABudgetLeavesUnfinishedIsNeverDroppedInSilence()
    {
        var seen = new System.Collections.Generic.HashSet<bool>();
        for (var budget = 8; budget < 200; budget++)
        {
            var result = Pack("fast", "\"solvers\": [\"extreme_points\"],", budget);
            var best = ((JsonArray)result.Require("containers")).Items.Cast<JsonObject>()
                .Select(box => ((JsonString)box.Require("container_type")).Value)
                .SequenceEqual(["cheap", "cheap"]);
            var truncated = ((JsonBool)((JsonObject)result.Require("termination")).Require("any_start_truncated")).Value;
            Assert.True(best || truncated, $"budget {budget}");
            seen.Add(best);
        }
        Assert.Equal(2, seen.Count);
    }
}
