using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Packvium.Serialization;
using Packvium.Validation;

namespace Packvium.Tests.Conformance;

/// <summary>What one live result's alternatives owe beyond their invariants, with how many were read.</summary>
public sealed record AlternativesVerdict(ImmutableArray<string> Problems, int Validated, int Compared);

/// <summary>
/// The tag runner's two alternatives checks. An alternative is a packing a caller may ship
/// instead, so it owes the validator what the winner does; and since this port is held to
/// Python's search, its runners-up are Python's in the projection the winner is compared in.
/// The reference's full results, alternatives included, are the corpus's <c>raw/</c> directory.
/// </summary>
public static class AlternativesParity
{
    public static AlternativesVerdict Check(JsonObject request, JsonObject result, string? referencePath)
    {
        var ours = Alternatives(result);
        var problems = new List<string>();
        foreach (var (alternative, index) in ours.Select((alternative, index) => (alternative, index)))
        {
            problems.AddRange(ResultValidation.Validate(request, alternative)
                .Select(issue => $"alternative[{index}] is invalid -- {issue}"));
        }
        if (referencePath is null || !File.Exists(referencePath))
        {
            return new AlternativesVerdict([.. problems], ours.Count, 0);
        }
        var reference = Alternatives((JsonObject)JsonReader.Parse(File.ReadAllBytes(referencePath)));
        problems.AddRange(ParityProblems(reference, ours));
        return new AlternativesVerdict([.. problems], ours.Count, reference.Count);
    }

    /// <summary>The first differing runner-up only, as the tag reports it.</summary>
    private static IEnumerable<string> ParityProblems(List<JsonObject> reference, List<JsonObject> ours)
    {
        if (reference.Count != ours.Count)
        {
            return [$"returned {ours.Count} alternatives, python {reference.Count}"];
        }
        return reference.Zip(ours)
            .Select((pair, index) => (Python: Projected(pair.First), Ours: Projected(pair.Second), Index: index))
            .Where(pair => pair.Python != pair.Ours)
            .Take(1)
            .Select(pair => $"alternative[{pair.Index}] differs from python's\n  python={pair.Python}\n  dotnet={pair.Ours}");
    }

    private static string Projected(JsonObject alternative) => SemanticResult.Canonicalize(SemanticResult.Project(alternative));

    private static List<JsonObject> Alternatives(JsonObject result) =>
        result.Get("alternatives") is JsonArray list ? [.. list.Items.Cast<JsonObject>()] : [];
}
