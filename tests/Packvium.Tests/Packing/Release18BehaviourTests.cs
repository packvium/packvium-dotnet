using System.Collections.Generic;
using System.Linq;
using Packvium.Algorithms;
using Packvium.Domain;
using Packvium.Objectives;
using Packvium.Packing;
using Packvium.Serialization;
using Xunit;

namespace Packvium.Tests.Packing;

/// <summary>
/// The behaviour 1.8 changes, with the expectations the tag's Python gives (<c>test_optimality_bounds.py</c>,
/// <c>test_effort_boundary.py</c>, <c>test_block_lattice.py</c> and <c>test_request_errors.py</c>).
/// </summary>
public sealed class Release18BehaviourTests
{
    private const string Cubes = """
        "items": [{"id": "box", "quantity": 8, "dimensions": {"length": "50", "width": "50", "height": "50"}}],
        "containers": [{"id": "carton", "inner_dimensions": {"length": "100", "width": "100", "height": "100"}}]
        """;

    private const string Books = """
        "items": [{"id": "book", "quantity": 4, "dimensions": {"length": "210", "width": "140", "height": "30"}}],
        "containers": [{"id": "box", "inner_dimensions": {"length": "400", "width": "300", "height": "250"}}]
        """;

    private static JsonObject Pack(string body) => JsonApi.PackFromJson(JsonReader.Parse("{" + body + "}"));

    private static JsonObject Field(JsonObject value, string key) => (JsonObject)value.Require(key);

    private static string Text(JsonObject value, string key) => ((JsonString)value.Require(key)).Value;

    [Fact]
    public void AResultThatAttainsItsBoundIsOptimal()
    {
        var result = Pack(Cubes);
        Assert.Equal("optimal", Text(result, "status"));
        Assert.Equal("""{"code":"proven_optimal","lower_bound":[0,1,0,0,1000000]}""",
            CanonicalJsonWriter.Write(result.Require("optimality")));
    }

    [Fact]
    public void AnExhaustedExactSearchThatMissesTheBoundIsNotOptimal()
    {
        var result = Pack("""
            "configuration": {"solver_profile": "exact_small", "time_limit_ms": 600000},
            """ + Books);
        Assert.Equal("feasible", Text(result, "status"));
        Assert.Equal("""{"absolute_gap":722400,"code":"not_proven","gap_key":4,"lower_bound":[0,1,0,882400,117600],"relative_gap":{"denominator":117600,"numerator":722400}}""",
            CanonicalJsonWriter.Write(result.Require("optimality")));
    }

    [Fact]
    public void ARequestTheBoundDoesNotCoverStatesNone()
    {
        // Since 1.11 every built-in objective is bound; a made-to-measure container is where none is.
        var result = Pack("""
            "configuration": {"objective": "shipping_cost", "dimensional_weight_divisor": 5000, "time_limit_ms": 60000,
                              "effort_budget": {"max_candidates_evaluated": 1000000, "max_placement_attempts": 1000000,
                                                "max_search_nodes": 1000000}},
            "items": [{"id": "cube", "quantity": 8, "weight": "1", "dimensions": {"length": "100", "width": "100", "height": "100"}}],
            "containers": [{"id": "machine", "cost_minor": 40, "inner_dimensions": {"length": "1510", "width": "1510", "height": "1510"},
                            "made_to_measure": {"minimum": {"length": "60", "width": "60", "height": "60"},
                                                "increment": {"length": "25", "width": "25", "height": "25"},
                                                "cost_per_square_metre_minor": 1000}}]
            """);
        Assert.Equal("feasible", Text(result, "status"));
        Assert.Equal(["code"], Field(result, "optimality").Keys);
    }

    [Fact]
    public void ACustomScorerGetsNoBound()
    {
        var result = new Packer(solutionScorer: new CountOnly()).Pack(
            [new Item("box", Dimensions.Mm("50", "50", "50"), quantity: 8)],
            [new Container("carton", Dimensions.Mm("100", "100", "100"))]);
        Assert.Equal(PackingStatus.Feasible, result.Status);
        Assert.Empty(result.Optimality.Attributes);
    }

    [Fact]
    public void EveryAlternativeStatesItsOwnBound()
    {
        var path = System.IO.Path.Combine(Conformance.ConformanceTests.CorpusDirectory(), "conformance", "fixtures",
            "feature-alternatives-runner-up.json");
        if (!System.IO.File.Exists(path))
        {
            Assert.Skip(Conformance.ConformanceTests.CorpusAbsent(path));
        }
        var result = JsonApi.PackFromJson(JsonReader.Parse(System.IO.File.ReadAllBytes(path)));
        var alternatives = ((JsonArray)result.Require("alternatives")).Items.Cast<JsonObject>().ToList();
        Assert.NotEmpty(alternatives);
        Assert.All(alternatives, alternative => Assert.True(Field(alternative, "optimality").Contains("lower_bound")));
    }

    [Theory]
    [InlineData("max_candidates_evaluated", "feasible_candidates")]
    [InlineData("max_placement_attempts", "orientations_considered")]
    [InlineData("max_search_nodes", "search_nodes_expanded")]
    public void NoCounterEndsAboveItsLimit(string limit, string counter)
    {
        foreach (var budget in new[] { 1, 2, 3, 7, 50 })
        {
            var result = Pack($$$"""
                "configuration": {"solver_profile": "quality", "time_limit_ms": 600000, "effort_budget": {"{{{limit}}}": {{{budget}}}}},
                """ + Books);
            var metrics = Field(Field(result, "algorithm"), "metrics");
            Assert.True(((JsonInteger)metrics.Require(counter)).Value <= budget, $"{counter} passed {budget}");
        }
    }

    [Fact]
    public void ABudgetSpentWithoutAPollIsNotAStop()
    {
        var stats = new SearchStats { CandidatesEvaluated = 3 };
        var deadline = new Deadline(600_000, effortBudget: new EffortBudget(MaxCandidatesEvaluated: 3), stats: stats);
        Assert.True(deadline.EffortExceeded);
        Assert.False(deadline.Stopped);
        Assert.True(deadline.Expired);
        Assert.True(deadline.EffortStopped);
        Assert.True(deadline.Stopped);
    }

    [Fact]
    public void TheCeilingsAndRoomReadOnlyTheBudgetsOwnCounters()
    {
        var stats = new SearchStats { CandidatesEvaluated = 5, PlacementsAttempted = 2 };
        var deadline = new Deadline(600_000, effortBudget: new EffortBudget(MaxCandidatesEvaluated: 6, MaxPlacementAttempts: 9),
            stats: stats);
        Assert.Equal((9L, 6L), deadline.PlacementCeilings(stats));
        Assert.Equal((null, null), deadline.PlacementCeilings(new SearchStats()));
        Assert.True(deadline.EffortRoom(stats, 1, 7, 100));
        Assert.False(deadline.EffortRoom(stats, 2, 1, 0));
        Assert.True(deadline.EffortRoom(new SearchStats { CandidatesEvaluated = 99 }, 1, 1, 1));
    }

    [Theory]
    [InlineData("fast")]
    [InlineData("balanced")]
    public void TheNamedBlockSolverPacksUnderEveryProfile(string profile)
    {
        var result = Pack($$"""
            "configuration": {"solver_profile": "{{profile}}", "solvers": ["homogeneous_blocks"], "time_limit_ms": 600000},
            """ + Cubes);
        Assert.Equal(8, ((JsonInteger)Field(result, "summary").Require("packed_item_count")).Value);
        Assert.False(((JsonBool)Field(result, "algorithm").Require("time_limit_reached")).Value);
    }

    [Fact]
    public void TheNamedBlockSolverCarriesTheStartsNodeLimitOutsideQuality()
    {
        var solver = new HomogeneousBlockSolver();
        Assert.Equal(HomogeneousBlockSolver.StartNodeLimit, solver.NodeLimitFor(PackingConfig.Fast()));
        Assert.Equal(PackingConfig.Quality().ContainerPlanNodeLimit, solver.NodeLimitFor(PackingConfig.Quality()));
    }

    [Theory]
    [InlineData("keep_upright", "\"no\"")]
    [InlineData("stackable", "0")]
    [InlineData("must_be_on_floor", "[true]")]
    public void ABooleanItemFieldRefusesAnythingButABoolean(string field, string value)
    {
        var error = Assert.Throws<InvalidRequestException>(() => Pack($$$"""
            "items": [{"id": "box", "{{{field}}}": {{{value}}}, "dimensions": {"length": "50", "width": "50", "height": "50"}}],
            "containers": [{"id": "carton", "inner_dimensions": {"length": "100", "width": "100", "height": "100"}}]
            """));
        Assert.Equal(("wrong_type", $"/items/0/{field}"), (error.Reason, error.Field));
        Assert.Equal($"invalid_request: /items/0/{field}: must be a boolean", error.Message);
    }

    [Fact]
    public void ABooleanFieldOnTheObjectPathIsReadStrictly()
    {
        var item = (JsonObject)JsonReader.Parse("""{"id": "box", "stackable": "no", "dimensions": {"length": "1", "width": "1", "height": "1"}}""");
        var error = Assert.Throws<ObjectRefusal>(() => RequestReader.ReadItem(item, "mm"));
        Assert.Equal(("wrong_type", "stackable must be a boolean"), (error.Reason, error.Detail));
    }

    [Fact]
    public void NullUnitsMeanTheDefaults()
    {
        var result = Pack("""
            "units": {"length": null}, "output": {"length_unit": null, "weight_unit": null},
            """ + Cubes);
        Assert.Equal("optimal", Text(result, "status"));
    }

    [Theory]
    [InlineData("[]", "wrong_type", "/units", "must be an object")]
    [InlineData("{\"length\": \"furlong\"}", "invalid_unit", "/units/length", "has an unknown unit \"furlong\"")]
    public void UnitsAreAdmittedBeforeAnyMeasure(string units, string reason, string field, string message)
    {
        var error = Assert.Throws<InvalidRequestException>(() => Pack($"\"units\": {units}, " + Cubes));
        Assert.Equal((reason, field), (error.Reason, error.Field));
        Assert.Equal($"invalid_request: {field}: {message}", error.Message);
    }

    private sealed class CountOnly : ISolutionScorer
    {
        public ScoreVector ScoreContainers(IReadOnlyList<PackedContainer> containers, IReadOnlyList<UnpackedItem> unpacked) =>
            new([unpacked.Count]);
    }
}
