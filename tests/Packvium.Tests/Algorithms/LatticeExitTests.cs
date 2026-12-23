using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Packvium.Algorithms;
using Packvium.Domain;
using Packvium.Packing;
using Packvium.Serialization;
using Xunit;

namespace Packvium.Tests.Algorithms;

/// <summary>Where a complete lattice ends the portfolio, as the reference's <c>test_solvers.py</c>.</summary>
public sealed class LatticeExitTests
{
    // Six lie flat in this box as one lattice, and seven with two turned into the strip it leaves.
    private static JsonObject Pack(long quantity, string configuration, string containerQuantity = "") =>
        JsonApi.PackFromJson(JsonReader.Parse($$$"""
            {"configuration": {"time_limit_ms": 60000, {{{configuration}}}},
             "items": [{"id": "carton", "quantity": {{{quantity}}},
                        "dimensions": {"length": "100", "width": "200", "height": "200"}}],
             "containers": [{"id": "box", "inner_dimensions": {"length": "500", "width": "300", "height": "200"}{{{containerQuantity}}}}]}
            """));

    private static string[] Started(JsonObject result) =>
        [.. ((JsonArray)((JsonObject)result.Require("termination")).Require("starts")).Items.Cast<JsonObject>()
            .Where(start => ((JsonBool)start.Require("started")).Value)
            .Select(start => ((JsonString)start.Require("id")).Value.Split(':')[0])];

    [Theory]
    [InlineData("fast", true)]
    [InlineData("fast", false)]
    [InlineData("balanced", true)]
    [InlineData("balanced", false)]
    [InlineData("quality", true)]
    [InlineData("quality", false)]
    public void ALatticeAboveTheBoundLeavesOnlyTheBlockStartToRun(string profile, bool coordinates)
    {
        var result = Pack(14, $"\"solver_profile\": \"{profile}\", \"require_placement_coordinates\": "
                              + (coordinates ? "true" : "false"));
        Assert.Equal(["grid", "homogeneous_blocks"], Started(result));
        Assert.Equal(2, ((JsonArray)result.Require("containers")).Items.Length);
    }

    [Theory]
    [InlineData(1, 3)]
    [InlineData(2, 2)]
    [InlineData(8, 2)]
    public void ARestartBudgetOfTwoStillBuysTheBlockStartAfterALattice(int restarts, int boxes)
    {
        var result = Pack(14, $$"""
            "solver_profile": "balanced", "effort_budget": {"max_restarts": {{restarts}}}
            """);
        Assert.Equal(restarts == 1 ? ["grid"] : ["grid", "homogeneous_blocks"], Started(result));
        Assert.Equal(boxes, ((JsonArray)result.Require("containers")).Items.Length);
    }

    [Fact]
    public void AnIncompleteLatticeIsCompletedByTheBlockStartUnderFast()
    {
        var result = Pack(7, "\"solver_profile\": \"fast\"", ", \"quantity\": 1");
        Assert.Empty(((JsonArray)result.Require("unpacked_items")).Items);
    }

    [Fact]
    public void ACompleteLatticeThatAttainsTheBoundEndsTheSearch()
    {
        var result = JsonApi.PackFromJson(JsonReader.Parse("""
            {"configuration": {"solver_profile": "balanced", "time_limit_ms": 60000},
             "items": [{"id": "cube", "quantity": 2000, "dimensions": {"length": "20", "width": "20", "height": "20"}}],
             "containers": [{"id": "box", "inner_dimensions": {"length": "400", "width": "400", "height": "400"}, "quantity": 20}]}
            """));
        Assert.Equal(["grid"], Started(result));
    }

    [Theory]
    [InlineData(1414, true, false)]
    [InlineData(1415, true, true)]
    [InlineData(1414, false, false)]
    [InlineData(1415, false, true)]
    public void ALatticeAnswerStandsWhereABlockStartWouldScanTooMuch(int containers, bool coordinates, bool settles)
    {
        var config = new PackingConfig(SolverProfile.Balanced, 60_000, requirePlacementCoordinates: coordinates);
        var items = new Item("cube", Dimensions.Mm("10", "10", "10")).Instances();
        var run = new SolverOrchestrator().Solve(items, [new Container("box", Dimensions.Mm("10", "10", "10"))], config,
            new Deadline(60_000));
        // One item a container, so items x containers is the square of the container count.
        var packed = run.Solutions[0].Containers[0];
        var solution = new RawSolution("grid:volume", [.. Enumerable.Repeat(packed, containers)], [], new SearchStats());
        Assert.Equal(settles, SolverOrchestrator.LatticeSettles(solution, config, null));
    }
}
