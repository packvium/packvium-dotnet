using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Packvium.Serialization;

namespace Packvium.Validation.ResultChecks;

/// <summary>
/// One container's contents against each participating policy rule (docs/POLICY-RULES.md). A rule
/// the container breaks is one <c>policy_rule_broken</c> issue, in citation order.
/// </summary>
internal static class PolicyCheck
{
    private const string ContainerTagForm = "require_container_tag";
    private const string SeparationForm = "separate_tags";

    /// <summary>The issues for one packed container. O(rules · placements).</summary>
    public static void Check(JsonValue packed, ContainerSpec spec, Ordered<ItemSpec> items, ImmutableArray<JsonValue> rules, List<ResultIssue> issues)
    {
        if (rules.IsEmpty)
        {
            return;
        }
        var tagSets = Json.Items(Json.At(packed, "placements"), "placements")
            .Select(placement => items.GetOrDefault(Json.At(placement, "item_type"))?.Tags ?? TagSet.Empty)
            .ToList();
        var containerId = PyFormat.Str(Json.At(packed, "id"));
        foreach (var rule in rules)
        {
            if (Broken(rule, tagSets, spec.Tags) is not { } why)
            {
                continue;
            }
            var ruleName = $"{PyFormat.Str(Json.At(rule, "id"))}@{PyFormat.Str(Json.At(rule, "version"))}";
            issues.Add(Issues.Of("policy_rule_broken", $"{containerId}: {ruleName}: {why}"));
        }
    }

    /// <summary>Why the container's tag sets break the rule, or null when they keep it.</summary>
    private static string? Broken(JsonValue rule, IReadOnlyList<TagSet> tagSets, TagSet containerTags) =>
        Json.Contains(rule, ContainerTagForm) ? BrokenContainerTag(Json.At(rule, ContainerTagForm), tagSets, containerTags)
        : Json.Contains(rule, SeparationForm) ? BrokenSeparation(Json.At(rule, SeparationForm), tagSets)
        : BrokenLimit(Json.At(rule, "limit_tag_per_container"), tagSets);

    private static string? BrokenContainerTag(JsonValue form, IReadOnlyList<TagSet> tagSets, TagSet containerTags)
    {
        var itemTag = Json.Text(Json.At(form, "item_tag"), "item_tag");
        var containerTag = Json.Text(Json.At(form, "container_tag"), "container_tag");
        var holding = CountTagged(tagSets, itemTag);
        return holding == 0 || containerTags.Contains(containerTag)
            ? null
            : $"{holding} item(s) tagged {itemTag} in a container not tagged {containerTag}";
    }

    /// <summary>Two different items, one carrying each tag. An item carrying both is not a pair with itself.</summary>
    private static string? BrokenSeparation(JsonValue form, IReadOnlyList<TagSet> tagSets)
    {
        var tag = Json.Text(Json.At(form, "tag"), "tag");
        var fromTag = Json.Text(Json.At(form, "from_tag"), "from_tag");
        long tagged = CountTagged(tagSets, tag);
        long fromTagged = CountTagged(tagSets, fromTag);
        long both = CountTagged(tagSets, tag, fromTag);
        return tagged * fromTagged - both > 0 ? $"{tag} shares a container with {fromTag}" : null;
    }

    private static string? BrokenLimit(JsonValue form, IReadOnlyList<TagSet> tagSets)
    {
        var tag = Json.Text(Json.At(form, "tag"), "tag");
        var limit = Json.Int(Json.At(form, "max"), "max");
        var count = CountTagged(tagSets, tag);
        return new BigInteger(count) > limit ? $"{count} item(s) tagged {tag} > max {limit}" : null;
    }

    /// <summary>The placements whose item carries every one of the tags.</summary>
    private static int CountTagged(IReadOnlyList<TagSet> tagSets, params string[] tags) =>
        tagSets.Count(carried => tags.All(tag => carried.Contains(tag)));
}
