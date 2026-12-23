using Packvium.Commerce;
using Packvium.Serialization;
using Xunit;

namespace Packvium.Tests.Packing;

/// <summary>
/// What 1.13 changes for a commerce caller: a whole number written as a float is that integer,
/// and every number in a policy predicate value or a request context is held to the same exact
/// integer rule, refused at the path the reference names. Expected messages are the reference's.
/// </summary>
public sealed class Release113BehaviourTests
{
    private static JsonValue Rules(string value) => JsonReader.Parse($$"""
        {"policy_rules": [{"rule_id": "r", "versions": [{"scope": "hazmat", "action": "reject", "priority": 1,
          "effective_at": 0, "reason": "x",
          "predicates": [{"scope": "hazmat", "field": "max_c", "operator": "in", "value": {{value}}}]}]}]}
        """);

    private static JsonObject Evaluate(string value, string context, string asOf = "0") =>
        CommerceApi.EvaluatePolicy(Rules(value), JsonReader.Parse($$"""
            {"scope": "hazmat", "context": {{context}}, "as_of": {{asOf}}}
            """));

    private static string Refusal(string value, string context, string asOf = "0") =>
        Assert.Throws<CommerceInputException>(() => Evaluate(value, context, asOf)).Message;

    private static bool Allowed(JsonObject answer) =>
        ((JsonBool)((JsonObject)answer.Require("decision")).Require("allowed")).Value;

    [Fact]
    public void ANestedPredicateValueIsWalkedObjectKeysInCodePointOrder() =>
        Assert.Equal("document.policy_rules[0].versions[0].predicates[0].value[1]['a'][3]: expected an exact integer",
            Refusal("""[1, {"b": 2.5, "a": [true, "s", null, 0.5]}]""", """{"max_c": 1}"""));

    [Fact]
    public void TheFirstContextRefusalIsTheReferencesOne() =>
        Assert.Equal("request.context[\"q'\"]['k']: expected an exact integer",
            Refusal("[1, 2]", """{"z": 1.5, "é": [1, 2.5], "q'": {"k": 0.1}}"""));

    [Theory]
    [InlineData("0.5")]
    [InlineData("true")]
    public void AnInstantThatIsNotAnExactIntegerIsRefused(string asOf) =>
        Assert.Equal("request.as_of: expected an exact integer", Refusal("[1, 2]", "{}", asOf));

    [Theory]
    [InlineData("[1, 2.0]", """{"max_c": 2}""", "0")]
    [InlineData("[1, 2]", """{"max_c": 2.0}""", "0")]
    [InlineData("[1, 2]", """{"max_c": 2, "flag": true, "n": null}""", "0.0")]
    public void AWholeNumberWrittenAsAFloatIsThatInteger(string value, string context, string asOf) =>
        Assert.False(Allowed(Evaluate(value, context, asOf)));

    private static JsonObject Quote(string divisor, string weight, string volume) => CommerceApi.Quote(
        JsonReader.Parse($$"""
            {"tariffs": [{"carrier_id": "c", "service_id": "s",
                          "versions": [{"effective_at": 0, "dimensional_weight_divisor": {{divisor}},
                                        "cost_per_dimensional_kg_minor": {"z": 700},
                                        "minimum_charge_minor": 0, "fuel_surcharge_permille": 0, "accessorials": []}]}],
             "policy_rules": [], "catalogs": []}
            """),
        JsonReader.Parse($$"""
            {"carrier_id": "c", "service_id": "s", "tariff_version": 1, "zone": "z",
             "actual_weight_g": {{weight}}, "volume_mm3": {{volume}}}
            """));

    [Fact]
    public void AWholeFloatQuotesAsItsInteger() =>
        Assert.Equal(CommerceApi.CanonicalJson(Quote("5000", "2500", "12000000")),
            CommerceApi.CanonicalJson(Quote("5000.0", "2500.0", "12000000.0")));

    [Theory]
    [InlineData("9007199254740992.0")]
    [InlineData("2500.5")]
    public void AFloatPastTheCeilingOrWithAFractionIsRefused(string weight) =>
        Assert.Equal("request.actual_weight_g: expected an exact integer",
            Assert.Throws<CommerceInputException>(() => Quote("5000", weight, "12000000")).Message);

    /// <summary>An answer would let <c>not_in 5</c> allow everything; a rule nobody reaches changes nothing.</summary>
    [Theory]
    [InlineData("in", "5")]
    [InlineData("in", "true")]
    [InlineData("not_in", "5")]
    [InlineData("not_in", "true")]
    public void MembershipInAValueThatHoldsNothingIsRefusedOnceReached(string @operator, string value)
    {
        var document = JsonReader.Parse($$"""
            {"policy_rules": [{"rule_id": "r", "versions": [{"scope": "hazmat", "action": "reject", "priority": 1,
              "effective_at": 0, "reason": "x",
              "predicates": [{"scope": "hazmat", "field": "f", "operator": "{{@operator}}", "value": {{value}}}]}]}]}
            """);
        JsonObject Decide(string context) => CommerceApi.EvaluatePolicy(document, JsonReader.Parse($$"""
            {"scope": "hazmat", "context": {{context}}, "as_of": 0}
            """));

        Assert.Equal("document.policy_rules: an in/not_in predicate needs a list, object or string value",
            Assert.Throws<CommerceInputException>(() => Decide("""{"f": 1}""")).Message);
        Assert.Equal(new JsonString("ok"), Decide("{}").Require("status"));
    }
}
