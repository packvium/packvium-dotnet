using System.Linq;
using Packvium.Serialization;
using Packvium.Validation;
using Xunit;

namespace Packvium.Tests.Validation;

/// <summary>
/// The validator's own recomputation of the optimality bound, and the request rules it shares with
/// the engines: booleans and the length unit (the reference's <c>test_result_validation.py</c>).
/// </summary>
public sealed class ResultValidationBoundTests
{
    private const string Body = """
        "items": [{"id": "cube", "quantity": 2, "dimensions": {"length": "10", "width": "10", "height": "10"}}],
        "containers": [{"id": "box", "inner_dimensions": {"length": "20", "width": "10", "height": "10"}}]
        """;

    private static readonly JsonValue Request = JsonReader.Parse("{" + Body + "}");

    private static JsonObject Packed() => JsonApi.PackFromJson(Request);

    private static JsonObject WithOptimality(JsonObject result, JsonObject optimality) => result.With("optimality", optimality);

    private static JsonObject Optimality(JsonObject result) => (JsonObject)result.Require("optimality");

    private static string[] Issues(JsonValue request, JsonValue result) =>
        [.. ResultValidation.Validate(request, result).Select(issue => issue.ToString())];

    [Fact]
    public void AnAttainedBoundIsAValidOptimalResult()
    {
        var result = Packed();
        Assert.Equal("optimal", ((JsonString)result.Require("status")).Value);
        Assert.Empty(Issues(Request, result));
    }

    [Fact]
    public void ABoundThatIsNotTheRecomputedOneIsAMismatch()
    {
        var result = Packed();
        var tampered = WithOptimality(result, Optimality(result).With("lower_bound", JsonReader.Parse("[0, 2, 0, 0, 1000000]")));
        Assert.Contains("optimality_bound_mismatch: reported [0, 2, 0, 0, 1000000], recomputed [0, 1, 0, 0, 1000000]",
            Issues(Request, tampered));
    }

    [Fact]
    public void AFeasibleResultThatAttainsItsBoundShouldBeOptimal()
    {
        var result = Packed().With("status", new JsonString("feasible"));
        Assert.Contains("result_fact_mismatch: status is 'feasible', but the result attains its lower_bound; expected 'optimal'",
            Issues(Request, result));
    }

    [Fact]
    public void ProvenOptimalWithoutAStatedBoundIsUnproven()
    {
        var result = Packed();
        var stripped = WithOptimality(result, new JsonObject([new("code", new JsonString("proven_optimal"))]));
        Assert.Contains("unproven_optimality_claim: optimality.code is 'proven_optimal' without an attained lower_bound",
            Issues(Request, stripped));
    }

    [Fact]
    public void AResultThatStatesNoBoundStaysValid()
    {
        var result = Packed().With("status", new JsonString("feasible"));
        var silent = WithOptimality(result, new JsonObject([new("code", new JsonString("not_proven"))]));
        Assert.Empty(Issues(Request, silent));
    }

    [Theory]
    [InlineData("\"units\": null, ")]
    [InlineData("\"units\": {\"length\": null}, ")]
    [InlineData("\"units\": {\"length\": \" MM \"}, ")]
    public void ANullOrSpelledUnitReadsAsMillimetres(string units)
    {
        var request = JsonReader.Parse("{" + units + Body + "}");
        Assert.Empty(Issues(request, Packed()));
    }

    [Theory]
    [InlineData("\"units\": [], ", "units must be an object")]
    [InlineData("\"units\": {\"length\": \"furlong\"}, ", "units.length must be one of mm, cm, m, in, ft")]
    [InlineData("\"configuration\": {\"require_placement_coordinates\": 1}, ", "configuration.require_placement_coordinates must be a boolean")]
    public void AnUnreadableRuleIsAContractRefusalNamingTheField(string field, string message)
    {
        var request = JsonReader.Parse("{" + field + Body + "}");
        var error = Assert.Throws<MalformedResultException>(() => ResultValidation.Validate(request, Packed()));
        Assert.Equal((MalformedResultException.Contract, message), (error.Kind, error.Message));
    }

    [Fact]
    public void ANonBooleanItemFlagIsRefusedNamingTheItem()
    {
        var request = JsonReader.Parse("""
            {"items": [{"id": "cube", "quantity": 2, "stackable": "no", "dimensions": {"length": "10", "width": "10", "height": "10"}}],
             "containers": [{"id": "box", "inner_dimensions": {"length": "20", "width": "10", "height": "10"}}]}
            """);
        var error = Assert.Throws<MalformedResultException>(() => ResultValidation.Validate(request, Packed()));
        Assert.Equal((MalformedResultException.Contract, "items[0].stackable must be a boolean"), (error.Kind, error.Message));
    }
}
