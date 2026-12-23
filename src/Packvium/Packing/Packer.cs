using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Packvium.Algorithms;
using Packvium.Constraints;
using Packvium.Domain;
using Packvium.Objectives;
using Packvium.Validation;

namespace Packvium.Packing;

/// <summary>Optional Strategies assembled for one packer; nothing here is global mutable state.</summary>
public sealed record ExtensionRegistry(
    ImmutableArray<IPlacementConstraint> PlacementConstraints = default,
    ImmutableArray<IItemOrderStrategy> ItemOrderStrategies = default,
    ImmutableArray<ISingleContainerSolver> Solvers = default,
    IContainerSelector? ContainerSelector = null)
{
    public ImmutableArray<IPlacementConstraint> PlacementConstraints { get; init; } =
        PlacementConstraints.IsDefault ? [] : PlacementConstraints;

    public ImmutableArray<IItemOrderStrategy> ItemOrderStrategies { get; init; } =
        ItemOrderStrategies.IsDefault ? [] : ItemOrderStrategies;

    public ImmutableArray<ISingleContainerSolver> Solvers { get; init; } = Solvers.IsDefault ? [] : Solvers;
}

/// <summary>
/// Runs the portfolio, scores and independently validates every answer, and returns the best
/// valid one with its runners-up. Reusable: all per-call state lives inside <see cref="Pack(IEnumerable{Item}, IEnumerable{Container}, IEnumerable{FixedPlacement})"/>.
/// </summary>
public sealed class Packer(PackingConfig? config = null, ExtensionRegistry? extensions = null,
    ISolutionScorer? solutionScorer = null, Func<long>? clock = null)
{
    private readonly PackingConfig config = config ?? new PackingConfig();
    private readonly ExtensionRegistry extensions = extensions ?? new ExtensionRegistry();

    public PackingResult Pack(IEnumerable<Item> items, IEnumerable<Container> containers) => Pack(items, containers, []);

    /// <summary>
    /// Packs around <paramref name="fixedPlacements"/>: items already in a known place, which take
    /// the first instances of their type and open their containers first. A fixed set that cannot
    /// hold on its own is refused with <see cref="FixedPlacementException"/> before any search.
    /// </summary>
    public PackingResult Pack(IEnumerable<Item> items, IEnumerable<Container> containers,
        IEnumerable<FixedPlacement> fixedPlacements) => Pack(items, containers, fixedPlacements, null);

    /// <summary>
    /// Packs as <see cref="Pack(IEnumerable{Item}, IEnumerable{Container}, IEnumerable{FixedPlacement})"/>
    /// for a request that declares <paramref name="currency"/>, an ISO 4217 code echoed on the result
    /// and every alternative and never priced, converted or ranked by.
    /// </summary>
    public PackingResult Pack(IEnumerable<Item> items, IEnumerable<Container> containers,
        IEnumerable<FixedPlacement> fixedPlacements, string? currency)
    {
        ImmutableArray<Item> requestItems = [.. items];
        ImmutableArray<Container> requestContainers = [.. containers];
        ImmutableArray<FixedPlacement> requestFixed = [.. fixedPlacements];
        // The JSON path's rules, with its reason and field: a request built from objects is
        // refused exactly where the same request as JSON would be.
        RequestObjects.Check(requestItems, requestContainers, config, requestFixed, currency);
        // A pallet with an overhang limit is packed as its widened frame from here on, so no
        // solver, bound or validator needs to know the limit exists.
        var request = new PackingRequest(requestItems, [.. requestContainers.Select(container => container.SolvingFrame())],
            requestFixed, currency);
        RefuseUnpriceableObjective(request, config);
        var fixedLoad = FixedPlacementAdmission.Admit(request, config.MinimumSupportRatio, config.Clearance,
            config.MaxContainers);
        // Once per pack, from the request alone and before the first solver runs, so whether a
        // result states a bound never depends on which solver won or how much time was left.
        var objectiveBound = ObjectiveBound(request);
        var deadline = new Deadline(config.TimeLimitMs, clock: clock);
        var orchestrator = new SolverOrchestrator(extensions.PlacementConstraints, extensions.ItemOrderStrategies,
            extensions.Solvers, extensions.ContainerSelector);
        var portfolio = orchestrator.Solve(fixedLoad.Free, request.Containers, config, deadline, fixedLoad.Containers,
            objectiveBound);
        var scorer = solutionScorer ?? ObjectiveScorers.Resolve(config.Objective, config);
        var requestOrder = RequestOrder(request.Items);
        var ranked = portfolio.Solutions
            .Select(raw => Ranked(raw, portfolio, request, scorer, deadline, objectiveBound, requestOrder))
            .ToList();
        if (ranked.Count == 0)
        {
            return new PackingResult(PackingStatus.Infeasible, [], [],
                new AlgorithmReport(config.Profile.Value(), "none", deadline.ElapsedMs, config.Seed), [0],
                objective: config.Objective, currency: currency);
        }
        ranked = [.. ranked.OrderBy(result => SortKey.Of(result.Status == PackingStatus.InvalidResult,
            SortKey.Of([.. result.Score.Select(key => (object)key)]), result.Algorithm.Solver))];
        var valid = ranked.Where(result => result.Status != PackingStatus.InvalidResult).ToList();
        var selected = valid.Count > 0 ? valid : ranked;
        var best = selected[0];
        RefuseUnpriceable(best.Containers, config);
        var alternatives = selected.Skip(1)
            .Where(runner => ObjectiveScorers.UnpriceableContainer(runner.Containers, config) is null)
            .Take((int)Math.Max(0, Math.Min(config.TopK - 1, int.MaxValue)));
        return new PackingResult(best.Status, best.Containers, best.Unpacked, best.Algorithm, best.Score, best.Warnings,
            alternatives, best.Feasibility, best.Termination, best.Optimality, best.Objective, currency: currency);
    }

    /// <summary>
    /// The request's lower bound in the objective's score order, or null. Over every instance, fixed
    /// placements included. A custom solution scorer ranks by keys the bound knows nothing about,
    /// so it gets none.
    /// </summary>
    private ImmutableArray<long>? ObjectiveBound(PackingRequest request) =>
        solutionScorer is not null ? null : ObjectiveBounds.ForRequest(request.Items, request.Containers, config.Objective, config);

    /// <summary>
    /// The status and <c>optimality</c> fact one ranked result states. Attainment is the only route to
    /// optimal: a complete result whose score meets the bound on every position is proven, and
    /// nothing else is, since an exhausted candidate set covers only the points it generated. A null
    /// fact keeps the one derived from the status alone, for every result the bound does not speak for.
    /// </summary>
    private static (PackingStatus Status, ResultFact? Optimality) StatedOptimality(PackingStatus status,
        IReadOnlyList<long> score, ImmutableArray<long>? objectiveBound, bool complete)
    {
        if (objectiveBound is not { } bound || status == PackingStatus.InvalidResult
            || ObjectiveBounds.Statement(score, bound) is not { } fields)
        {
            return (status, null);
        }
        if (complete && fields.All(field => field.Key != "gap_key"))
        {
            status = PackingStatus.Optimal;
        }
        var code = ResultFacts.Derive(status, complete, false).Optimality.Code;
        return (status, new ResultFact(code, fields));
    }

    /// <summary>Both weight objectives need the divisor, and landed cost a tariff on every container, before any search.</summary>
    internal static void RefuseUnpriceableObjective(PackingRequest request, PackingConfig config)
    {
        if (config.Objective is "shipping_cost" or "lowest_landed_cost" && config.DimensionalWeightDivisor is null)
        {
            throw new UnknownObjectiveException(
                $"the {config.Objective} objective requires configuration.dimensional_weight_divisor");
        }
        if (config.Objective == "lowest_landed_cost"
            && request.Containers.FirstOrDefault(container => container.RateTable is null) is { } unrated)
        {
            throw new UnknownObjectiveException(
                $"the lowest_landed_cost objective requires a rate_table on every container; '{unrated.Id}' has none");
        }
    }

    /// <summary>A finished packing its own tariff cannot price has no published price, and is refused.</summary>
    internal static void RefuseUnpriceable(IReadOnlyList<PackedContainer> containers, PackingConfig config)
    {
        if (ObjectiveScorers.UnpriceableContainer(containers, config) is { } unpriceable)
        {
            throw new UnratedWeightException(
                $"container '{unpriceable.ContainerId}' bills at {unpriceable.Grams} g, above its rate table's "
                + $"last bracket ({unpriceable.Bound} g); the shipment has no published price");
        }
    }

    /// <summary>
    /// The unsupported-placements warning, or null when it does not apply. The default <c>minimum_support_ratio</c>
    /// of 0 is kept so no packing answer changes; a caller who never set it is told instead. The
    /// count reads the support ratio every placement already reports, O(placements) with no
    /// geometry: an obstacle gives no support, so an item on one counts, while a fixed placement is
    /// a supporter like any other. A lattice is always floor-up and has no placements.
    /// </summary>
    internal static string? UnsupportedPlacementsWarning(IEnumerable<PackedContainer> containers,
        double minimumSupportRatio)
    {
        if (minimumSupportRatio != 0)
        {
            return null;
        }
        var count = containers.Sum(container =>
            container.Placements.Count(placement => placement.SupportRatio == 0 && placement.Position.Z > 0));
        return count == 0
            ? null
            : $"unsupported_placements: {count} placement(s) rest on nothing above the container floor; "
              + "set configuration.minimum_support_ratio above 0 to require support";
    }

    /// <summary>Each item type's position in the request, by id. O(items).</summary>
    private static Dictionary<string, int> RequestOrder(IReadOnlyList<Item> items)
    {
        var order = new Dictionary<string, int>(items.Count, StringComparer.Ordinal);
        for (var index = 0; index < items.Count; index++)
        {
            order[items[index].Id] = index;
        }
        return order;
    }

    /// <summary>
    /// <paramref name="unpacked"/> in the order the request listed the items, each item's instances by
    /// number. Every engine reports this order, whichever search left the items out and in whichever
    /// order it gave up on them; which instances are left out is the search's own. A stable sort,
    /// O(u log u) for u unpacked instances.
    /// </summary>
    private static ImmutableArray<UnpackedItem> InRequestOrder(ImmutableArray<UnpackedItem> unpacked,
        Dictionary<string, int> requestOrder) =>
        [.. unpacked.OrderBy(entry => requestOrder[entry.Instance.Item.Id]).ThenBy(entry => entry.Instance.Sequence)];

    private PackingResult Ranked(RawSolution raw, PortfolioRun portfolio, PackingRequest request, ISolutionScorer scorer,
        Deadline deadline, ImmutableArray<long>? objectiveBound, Dictionary<string, int> requestOrder)
    {
        var score = scorer.ScoreContainers(raw.Containers, raw.Unpacked);
        var status = raw.Unpacked.IsEmpty
            ? PackingStatus.Feasible
            : raw.TimeLimitReached ? PackingStatus.TimeLimit : PackingStatus.BestFound;
        ImmutableArray<string> warnings = [];
        if (config.ValidateResult)
        {
            // A lattice container is expanded for the check only; the returned result stays compact.
            var expanded = raw.Containers.Select(packed => packed.LatticeSummary is null
                ? packed
                : new PackedContainer(packed.Container, packed.Sequence, packed.ExpandPlacements())).ToList();
            var report = IndependentSolutionValidator.Validate(request, expanded, config.MinimumSupportRatio,
                config.Clearance, raw.Unpacked);
            if (!report.Valid)
            {
                status = PackingStatus.InvalidResult;
                warnings = [.. report.Issues.Select(issue => $"{issue.Code}: {issue.Detail}")];
            }
        }
        if (UnsupportedPlacementsWarning(raw.Containers, config.MinimumSupportRatio) is { } unsupported)
        {
            warnings = warnings.Add(unsupported);
        }
        var winnerMarked = false;
        var starts = portfolio.Starts.Select(record =>
        {
            var selectedRecord = !winnerMarked && record.Id == raw.SolverName;
            winnerMarked = winnerMarked || selectedRecord;
            return record with { Selected = selectedRecord };
        }).ToList();
        var termination = ResultFacts.AggregateTermination(starts, status == PackingStatus.InvalidResult);
        if (raw.EffortLimitReached && !raw.TimeLimitReached)
        {
            termination = new ResultFact("effort_limit", termination.Attributes);
        }
        var timedOut = (bool)termination.Attribute("global_deadline_reached") || raw.TimeLimitReached;
        (status, var optimality) = StatedOptimality(status, score.Keys, objectiveBound, raw.Unpacked.IsEmpty);
        var stats = raw.Stats;
        var metrics = new SolverMetrics(stats.CandidatePointsConsidered, stats.PlacementsAttempted,
            stats.CandidatesEvaluated, stats.CollisionChecks, stats.SupportChecks, stats.SpacePartitions,
            stats.SearchNodesExpanded);
        return new PackingResult(status, raw.Containers, InRequestOrder(raw.Unpacked, requestOrder),
            new AlgorithmReport(config.Profile.Value(), raw.SolverName, deadline.ElapsedMs, config.Seed, timedOut,
                raw.EffortLimitReached, stats.CandidatesEvaluated, stats.PlacementsAttempted, metrics),
            score.Keys, warnings, termination: termination, optimality: optimality, objective: config.Objective,
            currency: request.Currency);
    }
}
