using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Packvium.Commerce;
using Packvium.Intelligence;
using Packvium.Serialization;
using Packvium.Units;

namespace Packvium.Cli;

/// <summary>
/// <c>packvium intelligence</c>: a test-only subcommand that answers intelligence-layer cases in a
/// batch, as <c>conformance/intelligence/README.md</c> specifies. stdin is a JSON list of
/// <c>{"operation", "arguments"}</c> cases; stdout is one canonical JSON line per case, in order:
/// <c>{"answer": value}</c>, or a refusal <c>{"error": code, "message": text}</c>. A refusal is an
/// answer, so the probe exits 0 unless it cannot run at all.
/// </summary>
internal static class IntelligenceCommand
{
    private static readonly string[] Tags = ["int", "float", "str", "map"];

    public static int Run()
    {
        using var stdout = Console.OpenStandardOutput();
        foreach (var entry in ((JsonArray)JsonReader.Parse(Program.ReadStdin())).Items)
        {
            // LF-separated: the canonical form escapes every LF inside a string.
            stdout.Write(Program.Utf8.GetBytes(CanonicalJsonWriter.Write(Outcome((JsonObject)entry)) + "\n"));
        }
        return 0;
    }

    /// <summary>One case's answer, or the refusal its error class names. Any other error ends the run, as the reference does.</summary>
    internal static JsonObject Outcome(JsonObject testCase)
    {
        var operation = Text(testCase.Require("operation"));
        var arguments = (JsonObject)Decode(testCase.Require("arguments"));
#pragma warning disable CA1031 // A refusal is an answer; ErrorCode admits only the classes the layer refuses with.
        try
        {
            return Obj(("answer", Operate(operation, arguments)));
        }
        catch (Exception error) when (ErrorCode(error) is not null)
        {
            return Refusal(error);
        }
#pragma warning restore CA1031
    }

    /// <summary>The refusal code of each error class, most specific first; null for an error that ends the run.</summary>
    private static string? ErrorCode(Exception error) => error switch
    {
        NonFiniteMetricException => "non_finite_metric",
        InconsistentAxesException => "inconsistent_axes",
        ParetoReportException => "pareto_report",
        DuplicateEventMismatchException => "duplicate_event_mismatch",
        OutcomeEventNotFoundException => "outcome_event_not_found",
        UnsupportedOutcomeFieldException => "unsupported_outcome_field",
        OutcomeException => "outcome",
        MismatchedOrderCorpusException => "mismatched_order_corpus",
        ScenarioException => "scenario",
        RecommendationException => "recommendation",
        CommerceInputException => "commerce_input",
        ArgumentException => "invalid_argument",
        _ => null,
    };

    private static JsonValue Operate(string operation, JsonObject arguments) => operation switch
    {
        "dominates" => Dominates(arguments),
        "generate_report" => GenerateReport(arguments),
        "ledger" => Ledger(arguments),
        "scenarios" => ScenarioOperation(arguments),
        "approve_catalog" => ApproveCatalog(arguments),
        "approve_policy" => ApprovePolicy(arguments),
        _ => throw new InvalidOperationException($"unknown operation {operation}"),
    };

    // ----------------------------------------------------------------- the typed encoding

    /// <summary>The native value a typed argument stands for: a tag becomes its value, a record is decoded in turn.</summary>
    private static JsonValue Decode(JsonValue value) => value switch
    {
        JsonArray list => Sequence(list.Items.Select(Decode)),
        JsonObject map when IsTag(map) => DecodeTag(map.Members.Single()),
        JsonObject record => new JsonObject(record.Members.Select(member => new KeyValuePair<string, JsonValue>(member.Key, Decode(member.Value)))),
        _ => value,
    };

    private static bool IsTag(JsonObject map) => map.Keys.Length == 1 && Array.IndexOf(Tags, map.Keys[0]) >= 0;

    private static JsonValue DecodeTag(KeyValuePair<string, JsonValue> tag) => tag.Key switch
    {
        "int" => new JsonInteger(BigInteger.Parse(Text(tag.Value), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)),
        "float" => new JsonFloat(Floating(Text(tag.Value))),
        "str" => tag.Value,
        "map" => DecodeMap(tag.Value),
        _ => throw new InvalidOperationException($"unknown value tag {tag.Key}"),
    };

    private static double Floating(string text) => text switch
    {
        "nan" => double.NaN,
        "inf" => double.PositiveInfinity,
        "-inf" => double.NegativeInfinity,
        _ => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture),
    };

    /// <summary>A mapping built in the given pair order; a repeated key keeps its first place and its last value, as a dict does.</summary>
    private static JsonObject DecodeMap(JsonValue pairs) => new(((JsonArray)pairs).Items.Select(pair =>
    {
        var entry = (JsonArray)pair;
        return new KeyValuePair<string, JsonValue>(Text(entry.Items[0]), Decode(entry.Items[1]));
    }));

    /// <summary>An answer value in the typed encoding: integers and floats tagged, a mapping in code-point key order.</summary>
    private static JsonValue Encode(JsonValue value) => value switch
    {
        JsonInteger integer => Integer(integer.Value),
        JsonFloat number => Float(number.Value),
        JsonArray list => Sequence(list.Items.Select(Encode)),
        JsonObject map => Map(map.Members.Select(member => new KeyValuePair<string, JsonValue>(member.Key, Encode(member.Value)))),
        _ => value,
    };

    private static JsonObject Integer(BigInteger value) => Obj(("int", new JsonString(value.ToString(CultureInfo.InvariantCulture))));

    private static JsonObject Float(double value) => Obj(("float", new JsonString(PythonFloat.Repr(value))));

    private static JsonObject Map(IEnumerable<KeyValuePair<string, JsonValue>> members) => Obj(("map", Sequence(
        members.OrderBy(member => member.Key, CodePointComparer.Instance)
            .Select(member => new JsonArray([new JsonString(member.Key), member.Value])))));

    // ---------------------------------------------------------------------- argument readers

    private static string Text(JsonValue value) => ((JsonString)value).Value;

    private static string? OptionalText(JsonValue? value) => value is null ? null : Text(value);

    private static List<string> TextList(JsonValue value) => ((JsonArray)value).Items.Select(Text).ToList();

    private static bool Boolean(JsonValue value) => ((JsonBool)value).Value;

    private static long AsLong(JsonValue value)
    {
        if (value is JsonInteger integer && integer.Value >= long.MinValue && integer.Value <= long.MaxValue)
        {
            return (long)integer.Value;
        }
        throw new ArgumentException("expected an integer within 64 bits");
    }

    private static int AsInt(JsonValue value)
    {
        if (value is JsonInteger integer && integer.Value >= int.MinValue && integer.Value <= int.MaxValue)
        {
            return (int)integer.Value;
        }
        throw new ArgumentException("expected an integer within 32 bits");
    }

    private static int? OptionalInt(JsonValue? value)
    {
        if (value is null)
        {
            return null;
        }
        return AsInt(value);
    }

    private static double ToDouble(JsonValue value) => value switch
    {
        JsonFloat number => number.Value,
        JsonInteger integer => (double)integer.Value,
        _ => throw new ArgumentException("a metric must be a number"),
    };

    /// <summary>A metric map; an absent or null one is empty.</summary>
    private static Dictionary<string, double> Metrics(JsonValue? value)
    {
        var metrics = new Dictionary<string, double>(StringComparer.Ordinal);
        if (value is JsonObject map)
        {
            foreach (var (axis, number) in map.Members)
            {
                metrics[axis] = ToDouble(number);
            }
        }
        return metrics;
    }

    private static Dictionary<string, bool> Booleans(JsonValue value) =>
        ((JsonObject)value).Members.ToDictionary(member => member.Key, member => Boolean(member.Value), StringComparer.Ordinal);

    // ------------------------------------------------------------------- answer building

    private static JsonObject Obj(params (string Name, JsonValue Value)[] members) =>
        new(members.Select(member => new KeyValuePair<string, JsonValue>(member.Name, member.Value)));

    private static JsonArray Sequence(IEnumerable<JsonValue> items) => new([.. items]);

    private static JsonArray Strings(IEnumerable<string> items) => Sequence(items.Select(item => new JsonString(item)));

    private static JsonValue NullableText(string? text) => text is null ? JsonNull.Instance : new JsonString(text);

    private static JsonValue OptionalInteger(int? value) => value is null ? JsonNull.Instance : Integer(value.Value);

    private static JsonObject Refusal(Exception error) =>
        Obj(("error", new JsonString(ErrorCode(error)!)), ("message", new JsonString(error.Message)));

    // ----------------------------------------------------------------- pareto reports

    private static JsonBool Dominates(JsonObject arguments) => new JsonBool(Pareto.Dominates(
        Metrics(arguments.Require("a")), Metrics(arguments.Require("b")), Booleans(arguments.Require("higher_is_better"))));

    private static JsonArray GenerateReport(JsonObject arguments)
    {
        var candidates = ((JsonArray)arguments.Require("candidates")).Items.Select(entry => Candidate((JsonObject)entry)).ToList();
        return Reports(Pareto.GenerateReport(candidates, Booleans(arguments.Require("higher_is_better"))));
    }

    private static CandidateResult Candidate(JsonObject fields) => new(
        Text(fields.Require("profile")), Text(fields.Require("engine")), Metrics(fields.Require("metrics")));

    private static JsonArray Reports(IEnumerable<ProfileReport> reports) => Sequence(reports.Select(ReportAnswer));

    private static JsonObject ReportAnswer(ProfileReport report) => Obj(
        ("profile", new JsonString(report.Profile)),
        ("pareto_optimal", Strings(report.ParetoOptimal)),
        ("dominated", Strings(report.Dominated)),
        ("winner", NullableText(report.Winner)));

    // ------------------------------------------------------------------------- ledger

    private static JsonArray Ledger(JsonObject arguments)
    {
        var ledger = new OutcomeLedger();
        return Sequence(((JsonArray)arguments.Require("steps")).Items.Select(step => LedgerStep(ledger, step)));
    }

    /// <summary>One step's answer; a refused step leaves the ledger as it was, and the run goes on.</summary>
    private static JsonObject LedgerStep(OutcomeLedger ledger, JsonValue step)
    {
        var (action, argument) = ((JsonObject)step).Members.Single();
#pragma warning disable CA1031 // A refused step is its own answer; ErrorCode admits only the refusals the layer makes.
        try
        {
            return LedgerAnswer(action, argument, ledger);
        }
        catch (Exception error) when (ErrorCode(error) is not null)
        {
            return Refusal(error);
        }
#pragma warning restore CA1031
    }

    private static JsonObject LedgerAnswer(string action, JsonValue argument, OutcomeLedger ledger)
    {
        if (action == "record")
        {
            return Obj(("event", EventAnswer(ledger.Record(Event((JsonObject)argument)))));
        }
        var events = action switch
        {
            "events_for_decision" => ledger.EventsForDecision(Text(argument)),
            "current_view" => ledger.CurrentView(Text(argument)),
            "view_as_of" => ViewAsOf(ledger, (JsonArray)argument),
            _ => throw new InvalidOperationException($"unknown ledger step {action}"),
        };
        return Obj(("events", Sequence(events.Select(outcome => (JsonValue)new JsonString(outcome.EventId)))));
    }

    private static ImmutableArray<OutcomeEvent> ViewAsOf(OutcomeLedger ledger, JsonArray pair) =>
        ledger.ViewAsOf(Text(pair.Items[0]), AsLong(pair.Items[1]));

    private static OutcomeEvent Event(JsonObject fields) => new(
        Text(fields.Require("event_id")),
        Text(fields.Require("decision_id")),
        EventType(Text(fields.Require("event_type"))),
        Payload(fields.Require("payload")),
        AsLong(fields.Require("recorded_at")),
        OptionalText(fields.GetPresent("supersedes")));

    private static OutcomeEventType EventType(string name)
    {
        foreach (var type in Enum.GetValues<OutcomeEventType>())
        {
            if (type.Value() == name)
            {
                return type;
            }
        }
        throw new ArgumentException($"unknown event type {name}");
    }

    private static Dictionary<string, JsonValue> Payload(JsonValue value) =>
        ((JsonObject)value).Members.ToDictionary(member => member.Key, member => member.Value, StringComparer.Ordinal);

    private static JsonObject EventAnswer(OutcomeEvent outcomeEvent) => Obj(
        ("event_id", new JsonString(outcomeEvent.EventId)),
        ("decision_id", new JsonString(outcomeEvent.DecisionId)),
        ("event_type", new JsonString(outcomeEvent.EventType.Value())),
        ("payload", Encode(new JsonObject(outcomeEvent.Payload))),
        ("recorded_at", Integer(outcomeEvent.RecordedAt)),
        ("supersedes", NullableText(outcomeEvent.Supersedes)));

    // --------------------------------------------------------------------- scenarios

    private static JsonObject ScenarioOperation(JsonObject arguments)
    {
        var baseline = Scenario((JsonObject)arguments.Require("baseline"));
        var treatment = Scenario((JsonObject)arguments.Require("treatment"));
        var members = new List<(string Name, JsonValue Value)>
        {
            ("baseline", ScenarioAnswer(baseline)),
            ("treatment", ScenarioAnswer(treatment)),
        };
        if (arguments.Contains("higher_is_better"))
        {
            members.Add(("comparison", Reports(Scenarios.CompareScenarios(baseline, treatment,
                Booleans(arguments.Require("higher_is_better"))))));
        }
        if (arguments.Contains("recommend"))
        {
            members.Add(("recommendation", RecommendationAnswer(
                Recommend((JsonObject)arguments.Require("recommend"), baseline, treatment))));
        }
        return Obj(members.ToArray());
    }

    private static ScenarioResult Scenario(JsonObject fields) => Scenarios.RunScenario(
        Text(fields.Require("scenario_id")), Pin(fields.Require("pin")), TextList(fields.Require("order_ids")),
        TableEvaluator((JsonArray)fields.Require("table")));

    private static ScenarioVersionPin Pin(JsonValue raw)
    {
        var fields = (JsonObject)raw;
        return new ScenarioVersionPin(
            OptionalInt(fields.GetPresent("catalog_version")),
            OptionalInt(fields.GetPresent("tariff_version")),
            OptionalInt(fields.GetPresent("policy_version")),
            PolicyVersions(fields.GetPresent("policy_versions")),
            OptionalText(fields.GetPresent("solver_version")));
    }

    private static List<(string RuleId, int Version)> PolicyVersions(JsonValue? value)
    {
        var pins = new List<(string RuleId, int Version)>();
        if (value is null)
        {
            return pins;
        }
        foreach (var pair in ((JsonArray)value).Items)
        {
            var entry = (JsonArray)pair;
            pins.Add((Text(entry.Items[0]), AsInt(entry.Items[1])));
        }
        return pins;
    }

    /// <summary>The evaluator a fixture describes: each row answers one (order, version pin).</summary>
    private static OrderEvaluator TableEvaluator(JsonArray rows) => (orderId, versionPin) =>
    {
        foreach (var entry in rows.Items)
        {
            var row = (JsonObject)entry;
            if (Text(row.Require("order_id")) == orderId && Pin(row.Require("pin")).Equals(versionPin))
            {
                return OrderRun(row);
            }
        }
        throw new KeyNotFoundException($"the table has no row for order {orderId} under this pin");
    };

    private static OrderRunResult OrderRun(JsonObject row) => new(
        Text(row.Require("order_id")),
        Boolean(row.Require("succeeded")),
        Metrics(row.GetPresent("metrics")),
        OptionalText(row.GetPresent("failure_reason")));

    private static JsonObject ScenarioAnswer(ScenarioResult result) => Obj(
        ("scenario_id", new JsonString(result.ScenarioId)),
        ("version_pin", PinAnswer(result.VersionPin)),
        ("order_ids", Strings(result.OrderIds)),
        ("runs", Sequence(result.Runs.Select(RunAnswer))),
        ("succeeded_count", Integer(result.SucceededCount)),
        ("failed_count", Integer(result.FailedCount)),
        ("confidence", Float(result.Confidence)));

    private static JsonObject PinAnswer(ScenarioVersionPin pin) => Obj(
        ("catalog_version", OptionalInteger(pin.CatalogVersion)),
        ("tariff_version", OptionalInteger(pin.TariffVersion)),
        ("policy_version", OptionalInteger(pin.PolicyVersion)),
        ("policy_versions", Sequence(pin.PolicyVersions.Select(version =>
            new JsonArray([new JsonString(version.RuleId), Integer(version.Version)])))),
        ("solver_version", NullableText(pin.SolverVersion)));

    private static JsonObject RunAnswer(OrderRunResult run) => Obj(
        ("order_id", new JsonString(run.OrderId)),
        ("succeeded", new JsonBool(run.Succeeded)),
        ("metrics", Map(run.Metrics.Select(metric => new KeyValuePair<string, JsonValue>(metric.Key, Float(metric.Value))))),
        ("failure_reason", NullableText(run.FailureReason)));

    // ----------------------------------------------------------------- recommendations

    private static Recommendation? Recommend(JsonObject fields, ScenarioResult baseline, ScenarioResult treatment) =>
        Recommendations.Propose(
            Text(fields.Require("recommendation_id")),
            Text(fields.Require("proposal")),
            baseline,
            treatment,
            TextList(fields.Require("constraints")),
            Text(fields.Require("rollback_plan")),
            AsInt(fields.Require("minimum_cohort_size")),
            ToDouble(fields.Require("minimum_confidence")));

    private static JsonValue RecommendationAnswer(Recommendation? recommendation)
    {
        if (recommendation is null)
        {
            return JsonNull.Instance;
        }
        return Obj(
            ("recommendation_id", new JsonString(recommendation.RecommendationId)),
            ("proposal", new JsonString(recommendation.Proposal)),
            ("supporting_order_ids", Strings(recommendation.SupportingOrderIds)),
            ("expected_deltas", Sequence(recommendation.ExpectedDeltas.Select(DeltaAnswer))),
            ("confidence", Float(recommendation.Confidence)),
            ("constraints", Strings(recommendation.Constraints)),
            ("rollback_plan", new JsonString(recommendation.RollbackPlan)));
    }

    private static JsonObject DeltaAnswer(ExpectedDelta delta) => Obj(
        ("metric", new JsonString(delta.Metric)),
        ("baseline_mean", Float(delta.BaselineMean)),
        ("treatment_mean", Float(delta.TreatmentMean)));

    // ------------------------------------------------------------------------ approvals

    /// <summary>The recommendation an approval case approves: proposed from its own two scenarios.</summary>
    private static Recommendation ApprovedRecommendation(JsonObject arguments)
    {
        var baseline = Scenario((JsonObject)arguments.Require("baseline"));
        var treatment = Scenario((JsonObject)arguments.Require("treatment"));
        return Recommend((JsonObject)arguments.Require("recommend"), baseline, treatment)
            ?? throw new KeyNotFoundException("an approval case must propose a recommendation");
    }

    private static long ApprovalTime(JsonObject arguments)
    {
        var approvedAt = AsLong(arguments.Require("approved_at"));
        if (approvedAt < 0)
        {
            throw new ArgumentException("approved_at cannot be negative");
        }
        return approvedAt;
    }

    /// <summary>The whole document is read, then the appended version as the one-version document holds it.</summary>
    private static JsonObject ApproveCatalog(JsonObject arguments)
    {
        var recommendation = ApprovedRecommendation(arguments);
        var approvedAt = ApprovalTime(arguments);
        var document = CommerceDocument.Load(arguments.Require("document"));
        var catalogId = Text(arguments.Require("catalog_id"));
        var appended = CommerceDocument.Load(Obj(("catalogs", Sequence([Obj(
            ("catalog_id", new JsonString(catalogId)),
            ("versions", Sequence([Obj(
                ("effective_at", arguments.Require("effective_at")),
                ("published_at", new JsonInteger(approvedAt)),
                ("snapshot", arguments.Require("snapshot")))])))]))));
        var registry = document.Catalogs.TryGetValue(catalogId, out var existing) ? existing : new CatalogRegistry(catalogId);
        var snapshot = appended.Catalogs[catalogId].Versions[0].Snapshot;
        return ApprovalAnswer(Recommendations.ApproveCatalog(recommendation, registry, snapshot, approvedAt,
            AsLong(arguments.Require("effective_at"))));
    }

    /// <summary>One policy rule version, read from the one-version document, approved into the document's policies.</summary>
    private static JsonObject ApprovePolicy(JsonObject arguments)
    {
        var recommendation = ApprovedRecommendation(arguments);
        var approvedAt = ApprovalTime(arguments);
        var document = CommerceDocument.Load(arguments.Require("document"));
        var ruleId = Text(arguments.Require("rule_id"));
        var appended = CommerceDocument.Load(Obj(("policy_rules", Sequence([Obj(
            ("rule_id", new JsonString(ruleId)),
            ("versions", Sequence([Obj(
                ("scope", arguments.Require("scope")),
                ("action", arguments.Require("action")),
                ("predicates", arguments.Require("predicates")),
                ("priority", arguments.Require("priority")),
                ("effective_at", arguments.Require("effective_at")))])))]))));
        var rule = appended.Policies.Versions(ruleId)[0];
        return ApprovalAnswer(Recommendations.ApprovePolicy(recommendation, document.Policies, ruleId, rule.Scope,
            rule.Action, rule.Predicates, (long)rule.Priority, approvedAt, AsLong(arguments.Require("effective_at"))));
    }

    private static JsonObject ApprovalAnswer(ApprovalRecord record) => Obj(
        ("recommendation_id", new JsonString(record.RecommendationId)),
        ("approved_at", Integer(record.ApprovedAt)),
        ("published_version", Integer(record.PublishedVersion)));
}
