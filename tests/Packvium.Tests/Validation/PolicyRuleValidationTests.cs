using System.Linq;
using Packvium.Serialization;
using Packvium.Validation;
using Xunit;

namespace Packvium.Tests.Validation;

/// <summary>
/// The policy rules a result breaks, re-checked from the request. The unpolicied request packs both
/// items into one box, so the only thing a rule can object to is the tags the request declares.
/// </summary>
public sealed class PolicyRuleValidationTests
{
    private static readonly JsonObject Request = (JsonObject)JsonReader.Parse("""
        {"items": [{"id": "drum", "quantity": 1, "tags": ["hazmat"], "dimensions": {"length": "10", "width": "10", "height": "10"}},
                   {"id": "rice", "quantity": 1, "tags": ["food"], "dimensions": {"length": "10", "width": "10", "height": "10"}}],
         "containers": [{"id": "box", "inner_dimensions": {"length": "20", "width": "10", "height": "10"}}]}
        """);

    [Fact]
    public void SeparatedTagsSharingAContainerAreBroken()
    {
        var request = WithPolicy("""[{"id": "apart", "version": 1, "effective_at": 0, "priority": 0, "separate_tags": {"tag": "hazmat", "from_tag": "food"}}]""");
        Assert.Equal(["policy_rule_broken: box#1: apart@1: hazmat shares a container with food"], Issues(request));
    }

    [Fact]
    public void ATagLimitOverTheMaximumIsBroken()
    {
        var request = WithPolicy("""[{"id": "cap", "version": 1, "effective_at": 0, "priority": 0, "limit_tag_per_container": {"tag": "hazmat", "max": 0}}]""");
        Assert.Equal(["policy_rule_broken: box#1: cap@1: 1 item(s) tagged hazmat > max 0"], Issues(request));
    }

    [Fact]
    public void ARuleWhoseAppliesToIsNotAnObjectIsSkipped()
    {
        var request = WithPolicy("""[{"id": "apart", "version": 1, "effective_at": 0, "priority": 0, "applies_to": ["facility"], "separate_tags": {"tag": "hazmat", "from_tag": "food"}}]""");
        Assert.Empty(Issues(request));
    }

    private static JsonObject WithPolicy(string rules)
    {
        var policy = JsonReader.Parse($$"""{"as_of": 0, "shipment": {"facility": "north"}, "rules": {{rules}}}""");
        return Request.With("policy", policy);
    }

    /// <summary>The result packs the request without its policy, so the policy is what the result is checked against.</summary>
    private static string[] Issues(JsonObject request) =>
        [.. ResultValidation.Validate(request, JsonApi.PackFromJson(Request)).Select(issue => issue.ToString())];
}
