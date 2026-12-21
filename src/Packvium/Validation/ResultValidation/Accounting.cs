using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Packvium.Serialization;

namespace Packvium.Validation.ResultChecks;

/// <summary>The summary counts and the item accounting: every requested unit is packed or unpacked, exactly once.</summary>
internal static class Accounting
{
    /// <summary>The summary and <c>complete</c> agree with the containers and unpacked items. O(containers).</summary>
    public static void CheckStructure(JsonValue result, List<ResultIssue> issues)
    {
        var summary = Json.At(result, "summary");
        var containers = Json.At(result, "containers");
        var packed = Json.Items(containers, "result.containers").Sum(container => Json.Length(Json.At(container, "placements"), "placements"));
        var unpacked = Json.Length(Json.At(result, "unpacked_items"), "result.unpacked_items");
        var counts = new (string Field, int Actual)[]
        {
            ("container_count", Json.Length(containers, "result.containers")),
            ("packed_item_count", packed),
            ("unpacked_item_count", unpacked),
        };
        foreach (var (field, actual) in counts)
        {
            var reported = Json.At(summary, field);
            if (!Json.EqualsInt(reported, actual))
            {
                issues.Add(Issues.Of("summary_mismatch", $"{field} {PyFormat.Str(reported)} != {actual}"));
            }
        }
        var complete = Json.At(result, "complete");
        if (!Json.EqualsInt(complete, unpacked == 0 ? 1 : 0))
        {
            issues.Add(Issues.Of("complete_mismatch", $"complete={PyFormat.Str(complete)} with {unpacked} unpacked"));
        }
    }

    /// <summary>
    /// The result echoes the request's currency, and states none the request did not declare. A
    /// null is the field left out, on either side. O(1).
    /// </summary>
    public static void CheckCurrency(JsonValue request, JsonValue result, List<ResultIssue> issues)
    {
        var requested = Json.Get(request, "currency");
        var reported = Json.Get(result, "currency");
        if (!Json.PyEquals(reported, requested))
        {
            issues.Add(Issues.Of("currency_mismatch", $"reported {PyFormat.Repr(reported)}, requested {PyFormat.Repr(requested)}"));
        }
    }

    /// <summary>
    /// No item id twice, every unpacked item with a proven reason, and every item type accounted for
    /// exactly its requested quantity. O(placements + unpacked · containers · 6).
    /// </summary>
    public static void CheckAccounting(JsonValue result, RequestContext context, List<ResultIssue> issues)
    {
        var seen = new Ordered<bool>();
        var perType = new Ordered<int>();
        foreach (var container in Json.Items(Json.At(result, "containers"), "result.containers"))
        {
            foreach (var placement in Json.Items(Json.At(container, "placements"), "placements"))
            {
                var itemId = Json.At(placement, "item_id");
                if (seen.Has(itemId))
                {
                    issues.Add(Issues.Of("duplicate_item", $"{PyFormat.Str(itemId)}"));
                }
                seen.Set(itemId, true);
                Count(perType, Json.At(placement, "item_type"));
            }
        }
        var algorithm = Json.At(result, "algorithm");
        var limits = new SearchLimits(Json.Truthy(Json.At(algorithm, "time_limit_reached")), Json.Truthy(Json.At(algorithm, "effort_limit_reached")));
        foreach (var unpacked in Json.Items(Json.At(result, "unpacked_items"), "result.unpacked_items"))
        {
            var itemId = Json.At(unpacked, "item_id");
            if (seen.Has(itemId))
            {
                issues.Add(Issues.Of("duplicate_item", $"{PyFormat.Str(itemId)} is both packed and unpacked"));
            }
            seen.Set(itemId, true);
            var itemType = Json.At(unpacked, "item_type");
            Count(perType, itemType);
            if (!Json.Truthy(Json.Get(unpacked, "reason")))
            {
                issues.Add(Issues.Of("missing_reason", $"{PyFormat.Str(itemId)}"));
            }
            ReasonProof.Check(unpacked, context.Items.GetOrDefault(itemType), context, limits, issues);
        }
        foreach (var (itemType, count) in perType.Entries)
        {
            if (context.Items.GetOrDefault(itemType) is not { } spec)
            {
                issues.Add(Issues.Of("unknown_item", $"{PyFormat.Str(itemType)}"));
            }
            else if (!Json.EqualsInt(spec.Quantity, count))
            {
                issues.Add(Issues.Of("quantity_mismatch", $"{PyFormat.Str(itemType)}: {count} accounted for, {PyFormat.Str(spec.Quantity)} requested"));
            }
        }
        foreach (var (itemType, spec) in context.Items.Entries)
        {
            if (!perType.Has(itemType))
            {
                issues.Add(Issues.Of("quantity_mismatch", $"{PyFormat.Str(itemType)}: 0 accounted for, {PyFormat.Str(spec.Quantity)} requested"));
            }
        }
    }

    private static void Count(Ordered<int> perType, JsonValue itemType) =>
        perType.Set(itemType, (perType.TryGet(itemType, out var count) ? count : 0) + 1);
}

/// <summary>Whether the result says the search stopped at its time limit, or at its counted-work limit.</summary>
internal readonly record struct SearchLimits(bool TimedOut, bool EffortLimited);
