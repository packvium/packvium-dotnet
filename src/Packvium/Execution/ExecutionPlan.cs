using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Packvium.Serialization;

namespace Packvium.Execution;

/// <summary>
/// An execution plan derived from an already validated packing result
/// (<c>packvium-execution-plan/v1</c>). A result answers what goes where; an operator
/// needs what to do first and why this carton. This turns the first into the second and is
/// built so that it cannot do anything else: it reads the result's JSON form only, imports no
/// solver and no validator, holds no registry and reads no clock, so the same result yields the
/// same plan forever.
///
/// Anything the solver or validator decided appears under <c>facts</c>; anything a human reads
/// appears under <c>presentation</c> and names the fields it was derived from in <c>cites</c>.
/// A placement is referenced by fields the cross-language projection keeps, never by
/// <c>item_id</c>, which is an instance counter four engines need not agree on.
///
/// <see cref="CanonicalJson"/> is held byte-identical to the reference's
/// <c>canonical_plan_json</c>. Every pass is linear in the result's size, plus the sort of each
/// injected loading order.
/// </summary>
public static class ExecutionPlan
{
    /// <summary>
    /// The plan's own format tag. Not the packing schema's version, and it does not move with
    /// it: a result can gain fields without changing what a plan says.
    /// </summary>
    public const string Format = "packvium-execution-plan/v1";

    /// <summary>
    /// What a <c>score</c> index means is a property of the request's objective, which this
    /// adapter does not know. Naming an index it cannot explain would be inventing meaning.
    /// </summary>
    public const string UnnamedAxis = "unnamed objective axis";

    private static readonly string[] Axes = ["x", "y", "z"];

    /// <summary>
    /// Derive the execution plan for one validated result, in its JSON form.
    /// </summary>
    /// <param name="request">Accepted for the reference's signature; nothing in a plan is read from it yet.</param>
    /// <param name="result">The result document, as <c>ResultWriter</c> writes it or as it was stored.</param>
    /// <param name="loadingOrders">
    /// A container's index to the engine-computed order its placements are loaded in. Injected,
    /// because the order is a statement about physics the plan builder must not make for itself.
    /// </param>
    public static JsonObject Build(JsonObject request, JsonObject result,
        IReadOnlyDictionary<int, IReadOnlyList<int>>? loadingOrders = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(result);
        if (result.GetPresent("status") is null)
        {
            throw new ExecutionPlanException("a result without a status is not a validated result");
        }
        var containers = Sequence(result.Get("containers"));
        var winnerScore = Scores(result.Get("score"));
        var planContainers = containers
            .Select((container, index) => (JsonValue)PlanContainer(index, Mapping(container),
                loadingOrders?.GetValueOrDefault(index)))
            .ToImmutableArray();
        var unplaced = Sequence(result.Get("unpacked_items"))
            .Select(item => (JsonValue)Unplaced(Mapping(item)))
            .ToImmutableArray();
        var alternatives = Sequence(result.Get("alternatives"))
            .Select((alternative, index) => (JsonValue)Alternative(index, winnerScore, Mapping(alternative)))
            .ToImmutableArray();
        return Object(
            ("format", new JsonString(Format)),
            ("objective", Field(result, "objective")),
            ("facts", Object(
                ("status", Field(result, "status")),
                ("score", ScoreArray(winnerScore)),
                ("feasibility", Field(result, "feasibility")),
                ("optimality", Field(result, "optimality")),
                ("container_count", new JsonInteger(containers.Length)))),
            ("containers", new JsonArray(planContainers)),
            // Often empty, and not for one reason: the fast profile runs one solver, the start
            // loop stops once the grid lattice packs everything, only one start completed, or
            // `alternatives: 1` -- the cap counts the winner. An empty list is never an error.
            ("alternatives", new JsonArray(alternatives)),
            ("unplaced", new JsonArray(unplaced)));
    }

    /// <summary>
    /// The one byte-comparable spelling of a plan: RFC 8785, shared with the operational
    /// artifact (<see cref="CanonicalJsonWriter"/>). Until 1.3.0 this was <c>json.dumps(plan,
    /// sort_keys=True, ensure_ascii=False)</c>, the same bytes for every plan an engine emits but
    /// not for a key outside the Basic Multilingual Plane or a float, where engines disagreed.
    /// Throws <see cref="CanonicalJsonException"/> for a value with no canonical spelling.
    /// </summary>
    public static string CanonicalJson(JsonObject plan) => CanonicalJsonWriter.Write(plan);

    /// <summary>
    /// A reference two languages agree on, for one placement in one container. The container is
    /// named by its position in the result, not its <c>id</c>, and the position by its exact
    /// <c>ticks</c>, never by the rendered <c>value</c>.
    /// </summary>
    public static JsonObject PlacementReference(int containerIndex, JsonValue placement)
    {
        // The reference's order of checks, so the same malformed placement names the same field.
        var fields = ReferenceObject(placement, "placement");
        var position = ReferenceObject(Required(fields, "position", "position"), "position");
        var itemType = Required(fields, "item_type", "item_type");
        var orientation = Required(fields, "orientation", "orientation");
        var ticks = Axes.Select(axis => (axis, (JsonValue)new JsonInteger(Ticks(position, axis))));
        return Object(
            ("container_index", new JsonInteger(containerIndex)),
            ("item_type", itemType),
            ("orientation", orientation),
            ("position_ticks", Object([.. ticks])));
    }

    private static JsonObject PlanContainer(int index, JsonObject container, IReadOnlyList<int>? loadingOrder)
    {
        var placements = Sequence(container.Get("placements"));
        var (order, steps) = Steps(index, placements, loadingOrder);
        return Object(
            ("container_index", new JsonInteger(index)),
            ("facts", Object(
                ("container_type", Field(container, "container_type")),
                ("placement_count", new JsonInteger(placements.Length)),
                ("volume_utilization", Field(container, "volume_utilization")))),
            ("order", new JsonString(order)),
            ("steps", new JsonArray(steps)));
    }

    /// <summary>
    /// The operator sequence for one container, or an honest absence of one. Falling back to the
    /// order placements happen to appear in would present an artifact of how the solver walked
    /// its candidates as a safe order to lift boxes in, so without an injected order no step is
    /// numbered.
    /// </summary>
    private static (string Order, ImmutableArray<JsonValue> Steps) Steps(int containerIndex,
        ImmutableArray<JsonValue> placements, IReadOnlyList<int>? loadingOrder)
    {
        if (loadingOrder is null)
        {
            return ("unavailable", [.. placements.Select(placement =>
                (JsonValue)Object(("placement", StepReference(containerIndex, placement))))]);
        }
        if (!loadingOrder.Order().SequenceEqual(Enumerable.Range(0, placements.Length)))
        {
            throw new ExecutionPlanException(
                $"loading order for container {containerIndex} is not a permutation of its {placements.Length} placements");
        }
        return ("loading", [.. loadingOrder.Select((placementIndex, step) => (JsonValue)Object(
            ("sequence", new JsonInteger(step + 1)),
            ("placement", StepReference(containerIndex, placements[placementIndex]))))]);
    }

    /// <summary>
    /// <see cref="PlacementReference"/> plus the result placement's <c>placement_id</c>, copied rather
    /// than derived, when the result carries one. A canonical projection (a golden) has no ids, so
    /// its plan keeps the bytes it always had. Locks read the id from here.
    /// </summary>
    private static JsonObject StepReference(int containerIndex, JsonValue placement)
    {
        var reference = PlacementReference(containerIndex, placement);
        if (((JsonObject)placement).Get("placement_id") is not { } identifier) // PlacementReference refused any other value
        {
            return reference;
        }
        if (identifier is not JsonString { Value.Length: > 0 })
        {
            throw new ExecutionPlanException(
                $"placement_id {PythonRepr.Repr(identifier)} is not a non-empty string");
        }
        return reference.With("placement_id", identifier);
    }

    private static JsonObject Alternative(int index, ImmutableArray<BigInteger> winnerScore, JsonObject alternative)
    {
        var score = Scores(alternative.Get("score"));
        var difference = FirstDifference(winnerScore, score);
        var text = difference is { } first
            ? $"This option differs first at objective axis {Decimal(first.Index)} ({UnnamedAxis}): "
              + $"chosen {Decimal(first.Winner)}, this {Decimal(first.Alternative)}."
            : "This option scored identically to the chosen one on every objective axis; "
              + "the score does not record why one was taken.";
        JsonValue differenceFacts = difference is { } found
            ? Object(
                ("index", new JsonInteger(found.Index)),
                ("winner", new JsonInteger(found.Winner)),
                ("alternative", new JsonInteger(found.Alternative)),
                ("difference", new JsonInteger(found.Alternative - found.Winner)))
            : JsonNull.Instance;
        return Object(
            ("facts", Object(
                ("alternative_index", new JsonInteger(index)),
                ("score", ScoreArray(score)),
                ("status", Field(alternative, "status")),
                ("first_difference", differenceFacts))),
            // Deliberately not "it lost because it is taller". The solver recorded a score, not
            // a cause; a sentence naming a cause would be a claim nothing in the result supports.
            ("presentation", Presentation(text, "score", "alternatives[].score")));
    }

    /// <summary>
    /// The first index at which two score vectors differ, and by how much. Never a blended
    /// number: the portfolio compared these lexicographically, so the first differing index is
    /// the decision.
    /// </summary>
    private static (int Index, BigInteger Winner, BigInteger Alternative)? FirstDifference(
        ImmutableArray<BigInteger> winner, ImmutableArray<BigInteger> loser)
    {
        for (var index = 0; index < Math.Min(winner.Length, loser.Length); index++)
        {
            if (winner[index] != loser[index])
            {
                return (index, winner[index], loser[index]);
            }
        }
        if (winner.Length != loser.Length)
        {
            throw new ExecutionPlanException("score vectors of different length cannot be compared lexicographically");
        }
        return null;
    }

    private static JsonObject Unplaced(JsonObject item)
    {
        var proof = item.Get("proof");
        // The proof's level is carried through unchanged. Softening `observed` into "could not
        // fit" would turn an honest limit into a false certainty.
        var level = proof is not null && PythonCoercion.Bool(proof) ? Field(Mapping(proof), "level") : JsonNull.Instance;
        var reason = Field(item, "reason");
        return Object(
            ("facts", Object(
                ("item_type", Field(item, "item_type")),
                ("reason", reason),
                ("proof_level", level),
                ("details", new JsonArray(Sequence(item.Get("details")))))),
            ("presentation", Presentation($"Not packed: {Str(reason)} ({Str(level)}).",
                "unpacked_items[].reason", "unpacked_items[].proof.level")));
    }

    private static JsonObject Presentation(string summary, params string[] cites) => Object(
        ("summary", new JsonString(summary)),
        ("cites", new JsonArray([.. cites.Select(cite => (JsonValue)new JsonString(cite))])));

    /// <summary><c>dict.get(key)</c>, with an absent key written as <c>null</c>.</summary>
    private static JsonValue Field(JsonObject fields, string key) => fields.Get(key) ?? JsonNull.Instance;

    /// <summary><c>holder[key]</c>, refused by <paramref name="path"/> inside the placement when absent; a present null is returned. O(1).</summary>
    private static JsonValue Required(JsonObject fields, string key, string path) =>
        fields.Get(key) ?? throw MissingField(path);

    /// <summary>A field the reference reads members of: a null or any other non-object is missing, named by its path. O(1).</summary>
    private static JsonObject ReferenceObject(JsonValue value, string path) => value as JsonObject ?? throw MissingField(path);

    private static ExecutionPlanException MissingField(string path) =>
        new($"placement is missing a field the reference is built from: {PythonRepr.Repr(new JsonString(path))}");

    /// <summary>A coordinate in ticks, read exactly; a missing <c>ticks</c> is a missing field, not a bad value.</summary>
    private static BigInteger Ticks(JsonObject position, string axis)
    {
        var path = $"position.{axis}";
        var scalar = ReferenceObject(Required(position, axis, path), path);
        return ExactInteger(Required(scalar, "ticks", $"{path}.ticks"), $"{path}.ticks");
    }

    /// <summary>
    /// A result's or an alternative's score: absent or null reads as empty, a list as its exact
    /// integers, and anything else is refused rather than read -- unlike the other lists, an
    /// empty value such as <c>0</c> or <c>""</c> too, as the reference refuses it. O(length).
    /// </summary>
    private static ImmutableArray<BigInteger> Scores(JsonValue? value) => value switch
    {
        null or JsonNull => [],
        JsonArray array => [.. array.Items.Select(entry => ExactInteger(entry, "score"))],
        _ => throw new ExecutionPlanException("score must be a list of exact integers"),
    };

    private static JsonArray ScoreArray(ImmutableArray<BigInteger> score) =>
        new([.. score.Select(entry => (JsonValue)new JsonInteger(entry))]);

    /// <summary>
    /// A score entry or a coordinate in ticks, refused unless it is a JSON integer. Truncating
    /// <c>12.7</c> to 12 would reference a placement the result does not hold, so nothing is
    /// coerced: a fraction, a string, a boolean and null are all refused. A whole float (<c>12.0</c>)
    /// is that integer, because JavaScript cannot tell the two apart once the text is parsed. O(1).
    /// </summary>
    private static BigInteger ExactInteger(JsonValue value, string what) => value switch
    {
        JsonInteger integer => integer.Value,
        JsonFloat when JsonValues.WholeNumber(value) is { } whole => whole,
        _ => throw new ExecutionPlanException($"{what} must be an exact integer, got {PythonRepr.Repr(new JsonString(PythonRepr.Str(value)))}"),
    };

    /// <summary><c>list(value or ())</c> over a JSON array; anything else a result cannot hold there is refused.</summary>
    private static ImmutableArray<JsonValue> Sequence(JsonValue? value) => value switch
    {
        null => [],
        JsonArray array => array.Items,
        _ when !PythonCoercion.Bool(value) => [],
        _ => throw new ExecutionPlanException($"expected a list, got {PythonCoercion.TypeName(value)}"),
    };

    private static JsonObject Mapping(JsonValue value) =>
        value as JsonObject ?? throw new ExecutionPlanException($"expected an object, got {PythonCoercion.TypeName(value)}");

    /// <summary><c>str(value)</c> inside an f-string, for the scalars a result carries there.</summary>
    private static string Str(JsonValue value) => value is JsonArray or JsonObject
        ? throw new ExecutionPlanException($"a {PythonCoercion.TypeName(value)} cannot be rendered into a summary")
        : PythonCoercion.Str(value);

    private static string Decimal(BigInteger value) => value.ToString(CultureInfo.InvariantCulture);

    private static JsonObject Object(params (string Key, JsonValue Value)[] members) =>
        new(members.Select(member => new KeyValuePair<string, JsonValue>(member.Key, member.Value)));
}
