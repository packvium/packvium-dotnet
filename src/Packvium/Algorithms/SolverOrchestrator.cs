using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Packvium.Constraints;
using Packvium.Domain;
using Packvium.Objectives;

namespace Packvium.Algorithms;

/// <summary>A solver name in <c>configuration.solvers</c> this library does not implement.</summary>
public sealed class UnknownSolverException(string message) : ArgumentException(message);

/// <summary>
/// The Portfolio / Chain of Responsibility: runs every (solver, item order) start under one
/// deadline and returns all of their answers for the packer to rank. Sequential; without an
/// effort budget each start gets an even slice of what remains, under one each start may use all
/// of it, and a complete single-type lattice leaves at most the added block start to run.
/// </summary>
public sealed class SolverOrchestrator(
    IReadOnlyList<IPlacementConstraint>? customConstraints = null,
    IReadOnlyList<IItemOrderStrategy>? customOrders = null,
    IReadOnlyList<ISingleContainerSolver>? customSolvers = null,
    IContainerSelector? containerSelector = null)
{
    private static readonly SortedDictionary<string, Func<IReadOnlyList<IPlacementConstraint>, ISingleContainerSolver>>
        SolverFactories = new(StringComparer.Ordinal)
        {
            ["grid"] = _ => new GridSolver(),
            ["extreme_points"] = constraints => new ExtremePointSolver(constraints),
            ["homogeneous_blocks"] = constraints => new HomogeneousBlockSolver(constraints),
            ["layer"] = constraints => new LayerSolver(constraints),
            ["maximal_spaces"] = constraints => new MaximalSpaceSolver(constraints),
            ["exact_small"] = constraints => new ExactSmallSolver(constraints),
        };

    private readonly IReadOnlyList<IPlacementConstraint> customConstraints = customConstraints ?? [];
    private readonly IReadOnlyList<IItemOrderStrategy> customOrders = customOrders ?? [];
    private readonly IReadOnlyList<ISingleContainerSolver> customSolvers = customSolvers ?? [];
    private readonly IContainerSelector containerSelector = containerSelector ?? new DefaultContainerSelector();

    /// <summary>
    /// The most <c>items x containers</c> a block start after a complete lattice may scan. Every
    /// container a start opens walks the items still left, so its time grows with that product;
    /// past this the lattice's own answer stands rather than spending the deadline.
    /// </summary>
    internal const long BlockStartScanLimit = 2_000_000;

    /// <summary>Container types a round of finishing an order may try.</summary>
    private const int FinishingTypes = 8;

    private sealed record Start(ISingleContainerSolver Solver, string OrderName, ImmutableArray<ItemInstance> Order);

    /// <summary>
    /// Searches for placements of <paramref name="items"/>. <paramref name="preloaded"/> are the
    /// containers a request's fixed placements name, each holding only its fixed items, in the
    /// order they open: every start fills them first and keeps them, whatever else it does.
    /// </summary>
    public PortfolioRun Solve(ImmutableArray<ItemInstance> items, ImmutableArray<Container> containers,
        PackingConfig config, Deadline deadline, ImmutableArray<PackedContainer> preloaded = default) =>
        Solve(items, containers, config, deadline, preloaded, null);

    /// <summary>
    /// <see cref="Solve(ImmutableArray{ItemInstance}, ImmutableArray{Container}, PackingConfig, Deadline, ImmutableArray{PackedContainer})"/>
    /// given <paramref name="objectiveBound"/>, the request's lower bound in the objective's score
    /// order, or null where none is stated. A complete lattice that attains it ends the search.
    /// </summary>
    internal PortfolioRun Solve(ImmutableArray<ItemInstance> items, ImmutableArray<Container> containers,
        PackingConfig config, Deadline deadline, ImmutableArray<PackedContainer> preloaded,
        ImmutableArray<long>? objectiveBound)
    {
        preloaded = preloaded.IsDefault ? [] : preloaded;
        var starts = Starts(items, config, containers);
        Start? cutBlocks = null;
        if (config.EffortBudget?.MaxRestarts is { } restarts)
        {
            var kept = (int)Math.Min(restarts, int.MaxValue);
            cutBlocks = starts.Skip(kept).FirstOrDefault(start => IsAddedBlockStart(start.Solver));
            starts = [.. starts.Take(kept)];
        }
        var run = SolveSequential(items, containers, config, deadline, starts, config.EffortBudget, preloaded,
            objectiveBound, cutBlocks);
        return WithoutABlockStartThatOnlyTies(run, starts, config);
    }

    /// <summary>
    /// Drops the added block start's answer unless it strictly beats the profile's own. The start
    /// is there to improve an answer, not to replace an equal one: on a tie the ranking falls to
    /// the solver name, which would hand the result to a lattice that knows nothing of the
    /// orderings the profile's own starts honour. O(s) scores for s solutions.
    /// </summary>
    private static PortfolioRun WithoutABlockStartThatOnlyTies(PortfolioRun run, List<Start> starts, PackingConfig config)
    {
        if (starts.FirstOrDefault(start => IsAddedBlockStart(start.Solver)) is not { } addedStart)
        {
            return run;
        }
        var scorer = ObjectiveScorers.Resolve(config.Objective, config);
        var added = $"{addedStart.Solver.Name}:{addedStart.OrderName}";
        var own = run.Solutions.Where(solution => solution.SolverName != added)
            .Select(solution => scorer.ScoreContainers(solution.Containers, solution.Unpacked)).ToList();
        if (own.Count == 0)
        {
            return run;
        }
        var bestOwn = own.Min()!;
        ImmutableArray<RawSolution> kept = [.. run.Solutions.Where(solution => solution.SolverName != added
            || scorer.ScoreContainers(solution.Containers, solution.Unpacked) < bestOwn)];
        return new PortfolioRun(kept, run.Starts);
    }

    private List<ISingleContainerSolver> Solvers(IReadOnlyList<ItemInstance> items, PackingConfig config)
    {
        if (!config.Solvers.IsEmpty)
        {
            var unknown = config.Solvers.Where(name => !SolverFactories.ContainsKey(name)).ToList();
            if (unknown.Count > 0)
            {
                throw new UnknownSolverException(
                    $"unknown solver name(s) [{string.Join(", ", unknown.Select(name => $"'{name}'"))}]; expected one of "
                    + $"[{string.Join(", ", SolverFactories.Keys.Select(name => $"'{name}'"))}]");
            }
            return [.. customSolvers, .. config.Solvers.Select(name => SolverFactories[name](customConstraints))];
        }
        List<ISingleContainerSolver> solvers;
        var profile = config.Profile;
        if (GridSolver.Supports(items) && customConstraints.Count == 0)
        {
            solvers = profile == SolverProfile.Fast ? [new GridSolver()] : [new GridSolver(), new ExtremePointSolver()];
        }
        else if (profile == SolverProfile.Fast)
        {
            solvers = [new LayerSolver(customConstraints)];
        }
        else if (profile == SolverProfile.ExactSmall && items.Count <= config.ExactItemLimit)
        {
            solvers = [new ExactSmallSolver(customConstraints), new ExtremePointSolver(customConstraints)];
        }
        else if (profile == SolverProfile.Quality)
        {
            solvers =
            [
                new HomogeneousBlockSolver(customConstraints), new ExtremePointSolver(customConstraints),
                new MaximalSpaceSolver(customConstraints), new LayerSolver(customConstraints),
            ];
            if (items.Count <= config.ExactItemLimit)
            {
                solvers.Insert(0, new ExactSmallSolver(customConstraints));
            }
        }
        else
        {
            solvers = [new ExtremePointSolver(customConstraints), new LayerSolver(customConstraints)];
        }
        return [.. customSolvers, .. solvers];
    }

    private List<(string Name, ImmutableArray<ItemInstance> Order)> Orders(ImmutableArray<ItemInstance> items,
        PackingConfig config)
    {
        var smallFirst = new List<(string, Func<ItemInstance, object[]>)>();
        if (config.Profile == SolverProfile.Quality)
        {
            smallFirst.Add(("small_edge", i => [i.Dimensions.MaxEdge, i.Dimensions.Volume, i.Id]));
            smallFirst.Add(("small_volume", i => [i.Dimensions.Volume, i.Dimensions.MaxEdge, i.Id]));
        }
        List<(string, Func<ItemInstance, object[]>)> largeFirst =
        [
            ("volume", i => [-i.Dimensions.Volume, -i.Dimensions.MaxEdge, -i.Weight.Ticks, i.Id]),
            ("base_area", i => [-i.Dimensions.BaseArea, -i.Dimensions.Volume, i.Id]),
            ("weight", i => [-i.Weight.Ticks, -i.Dimensions.Volume, i.Id]),
            ("constrained", i => [i.Item.AllowedRotations.Length, -i.Item.MinimumSupportRatio, -i.Dimensions.Volume, i.Id]),
        ];
        // Small items first places the most pieces; large items first fills the most space. The
        // objective decides which family gets the early, fully funded starts.
        List<(string, Func<ItemInstance, object[]>)> strategies =
            config.RanksByVolume ? [.. largeFirst, .. smallFirst] : [.. smallFirst, .. largeFirst];
        var limit = config.Profile == SolverProfile.Fast ? 1 : config.MultiStartOrders;
        var output = new List<(string, ImmutableArray<ItemInstance>)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool Offer(string name, ImmutableArray<ItemInstance> order)
        {
            if (seen.Add(Signature(order)))
            {
                output.Add((name, order));
            }
            return output.Count >= limit;
        }
        foreach (var (name, key) in strategies)
        {
            if (Offer(name, [.. items.OrderBy(i => Ordering.Key(i, config, key(i)))]))
            {
                return output;
            }
        }
        foreach (var strategy in customOrders)
        {
            if (Offer(strategy.Name, [.. strategy.Order(items, config.Seed)]))
            {
                return output;
            }
        }
        var random = new DeterministicRandom(config.Seed);
        var attempts = 0;
        while (output.Count < limit && attempts < Math.Max(32, limit * 16))
        {
            attempts++;
            ImmutableArray<ItemInstance> order = [.. random.Shuffled(items)];
            if (seen.Add(Signature(order)))
            {
                output.Add(($"seeded_{output.Count}", order));
            }
        }
        return output;
    }

    private static string Signature(IEnumerable<ItemInstance> order) =>
        string.Join("\u0000", order.Select(item => item.Id));

    /// <summary>
    /// Beam width and candidates per item for the <c>best:beam</c> refinement of a winning late-type
    /// ordering. Other refinements keep the profile's width.
    /// </summary>
    private const long LateTypeRefinementWidth = 4;

    /// <summary>
    /// The block start the portfolio adds to the profile's own, or null. Only where the lattice
    /// can express the whole request, and never where the items do not all lead alike, since a
    /// lattice cannot honour the caller's say over which goes first. Every profile adds it to a
    /// request <see cref="GridSolver"/> takes: one lattice per container is not always the densest
    /// packing of a type that is not a cube, and the strip it leaves can hold turned copies.
    /// </summary>
    private HomogeneousBlockSolver? BlockStart(ImmutableArray<ItemInstance> items, PackingConfig config,
        ImmutableArray<Container> containers)
    {
        if (!config.Solvers.IsEmpty || customSolvers.Count > 0 || customConstraints.Count > 0)
        {
            return null;
        }
        var fungible = GridSolver.Supports(items);
        if (config.Profile is not (SolverProfile.Fast or SolverProfile.Balanced) && !fungible)
        {
            return null;
        }
        if (items.Select(item => SortKey.Of(Ordering.Lead(item, config))).Distinct().Count() > 1)
        {
            return null;
        }
        var modes = HomogeneousBlockSolver.Modes;
        if (config.Profile == SolverProfile.Fast || fungible)
        {
            // One enumeration, the one the objective ranks by: fast is latency-bound, and where
            // every item is the same box the most pieces are also the most volume.
            modes = config.RanksByVolume ? ["volume"] : ["count"];
        }
        var solver = new HomogeneousBlockSolver(modes: modes, nodeLimit: HomogeneousBlockSolver.StartNodeLimit);
        return containers.IsEmpty || !containers.All(container => solver.Supports(container, items, config)) ? null : solver;
    }

    private List<Start> Starts(ImmutableArray<ItemInstance> items, PackingConfig config,
        ImmutableArray<Container> containers)
    {
        var orders = Orders(items, config);
        var starts = new List<Start>();
        foreach (var solver in Solvers(items, config))
        {
            var chosen = solver.OrderInsensitive ? orders.Take(1) : orders;
            starts.AddRange(chosen.Select(order => new Start(solver, order.Name, order.Order)));
        }
        // Last, so a restart budget drops it first and the profile's own starts keep theirs.
        List<Start> added = orders.Count > 0 && BlockStart(items, config, containers) is { } blocks
            ? [new Start(blocks, orders[0].Name, orders[0].Order)]
            : [];
        if (config.ContainerPlanBeamWidth <= 1 || config.Profile != SolverProfile.Quality)
        {
            return [.. starts, .. added];
        }
        var greedy = starts.Select(start => start.Solver.Name == "homogeneous_blocks"
            ? start
            : start with { OrderName = $"{start.OrderName}:greedy" }).ToList();
        var extreme = starts.FirstOrDefault(start => start.Solver.Name == "extreme_points");
        if (extreme is null)
        {
            return [.. greedy, .. added];
        }
        var neighborhoods = items.Select(item => item.Item.Id).Distinct().Order(Units.CodePointComparer.Instance)
            .Select(itemType => extreme with { OrderName = $"neighborhood:{itemType}" });
        return [.. greedy, .. neighborhoods, extreme with { OrderName = "best:beam" }, .. added];
    }

    private PortfolioRun SolveSequential(ImmutableArray<ItemInstance> items, ImmutableArray<Container> containers,
        PackingConfig config, Deadline deadline, List<Start> starts, EffortBudget? effortBudget,
        ImmutableArray<PackedContainer> preloaded, ImmutableArray<long>? objectiveBound, Start? cutBlocks)
    {
        var results = new List<RawSolution>();
        var onlyBlocksLeft = false;
        var completed = new Dictionary<string, Start>(StringComparer.Ordinal);
        var records = starts.Select(start => new StartRecord($"{start.Solver.Name}:{start.OrderName}", false, false, false))
            .ToList();
        var weights = SliceWeights(starts);
        var weightsLeft = new long[weights.Length + 1];
        for (var position = weights.Length - 1; position >= 0; position--)
        {
            weightsLeft[position] = weightsLeft[position + 1] + weights[position];
        }
        for (var position = 0; position < starts.Count; position++)
        {
            if (deadline.Expired)
            {
                break;
            }
            var start = starts[position];
            if (onlyBlocksLeft && !IsAddedBlockStart(start.Solver))
            {
                continue;
            }
            if (start.OrderName.StartsWith("neighborhood:", StringComparison.Ordinal)
                || start.OrderName.EndsWith(":beam", StringComparison.Ordinal))
            {
                if (Refined(start, results, completed, config) is not { } refined)
                {
                    continue;
                }
                start = refined;
            }
            var stats = new SearchStats();
            var budget = StartBudget(deadline, effortBudget, stats, weightsLeft[position],
                RunsUnsliced(start.Solver) ? weightsLeft[position] : weights[position]);
            var startConfig = StartConfig(start, config);
            var outcome = AcrossContainers(start.Solver, start.Order, containers, startConfig, stats, budget, preloaded);
            var (wallReached, effortReached) = LimitsReached(outcome.Reached, budget.EffortStopped, budget.RemainingNs);
            var unpacked = EffortLimited(outcome.Unpacked, effortReached);
            var startId = $"{start.Solver.Name}:{start.OrderName}";
            results.Add(new RawSolution(startId, outcome.Packed, unpacked, stats, wallReached, effortReached,
                outcome.Exhaustive));
            completed[startId] = start;
            records[position] = new StartRecord(startId, true, !outcome.Reached, outcome.Reached);
            // A complete lattice ends the search where it attains the request's bound, and elsewhere
            // leaves the added block start alone to run: it can fill the strip a lattice leaves and
            // it is bounded, where a per-item search spends what is left of the deadline. Only for
            // containers that went through the lattice arithmetic: a delegated answer is an ordinary
            // search answer whose completion depends on the budget.
            if (outcome.DominantLattice && unpacked.IsEmpty)
            {
                if (LatticeSettles(results[^1], config, objectiveBound))
                {
                    break;
                }
                onlyBlocksLeft = true;
                // A restart budget cut the block start; the starts before it no longer run, so it
                // takes the last slot. A budget of one has no slot left.
                if (cutBlocks is not null && starts.Count > 1)
                {
                    starts[^1] = cutBlocks;
                    records[^1] = new StartRecord($"{cutBlocks.Solver.Name}:{cutBlocks.OrderName}", false, false, false);
                }
            }
        }
        return FinishPortfolio(items, containers, config, deadline, results, records, preloaded);
    }

    /// <summary>
    /// Whether a start is the block start the portfolio adds, which carries its own node bound,
    /// rather than one the profile or the caller named. O(1).
    /// </summary>
    private static bool IsAddedBlockStart(ISingleContainerSolver solver) =>
        solver is HomogeneousBlockSolver { NodeLimit: not null };

    /// <summary>
    /// Whether the search ends at a complete lattice answer. It does where the score attains the
    /// request's lower bound on every position that decides what is shipped and what it costs; the
    /// geometric tie-breaks after them, unused volume and stack height, are not asked, since no
    /// search runs for those alone. Without a bound nothing is proven. It also ends where the block
    /// start would scan past <see cref="BlockStartScanLimit"/>, which settles the time and not the
    /// question. O(n + c), the cost of scoring the answer.
    /// </summary>
    internal static bool LatticeSettles(RawSolution solution, PackingConfig config,
        ImmutableArray<long>? objectiveBound)
    {
        var placed = solution.Containers.Sum(container => container.PlacementCount);
        if (placed * solution.Containers.Length > BlockStartScanLimit)
        {
            return true;
        }
        if (objectiveBound is not { } bound)
        {
            return false;
        }
        var score = ObjectiveScorers.Resolve(config.Objective, config)
            .ScoreContainers(solution.Containers, solution.Unpacked);
        return Enumerable.Range(0, bound.Length).All(position =>
            ObjectiveBounds.IsGeometricTieBreak(config.Objective, position) || score.Keys[position] <= bound[position]);
    }

    /// <summary>Whether a start runs on all the time left rather than its share of it. The block solver's lattice is cheap in counted work and is often the whole answer, so it runs on all the time left rather than its share of it, and the starts after it share what it leaves. Under an effort budget every start already gets all that is left. O(1).</summary>
    internal static bool RunsUnsliced(ISingleContainerSolver solver) => solver.Name == "homogeneous_blocks";

    /// <summary>
    /// The configuration one portfolio start searches with: the greedy orderings and their
    /// late-type neighbourhoods keep one candidate; a <c>:beam</c> refinement of a winning
    /// neighbourhood still carries <c>:late_</c> in its name, yet searches wide, at most
    /// <see cref="LateTypeRefinementWidth"/>.
    /// </summary>
    /// <summary>
    /// The deadline one start runs under. Without an effort budget each start gets an even share
    /// of what is left, so a slow start cannot starve the rest. Under one the clock is only the
    /// request's fuse: every start gets all that is left, and the clock stops the search only as a
    /// whole, so the portfolio-wide deadline and <c>time_limit_reached</c> say it did. A slice would
    /// let a start the clock cut lose quietly, making a budgeted answer depend on the machine's speed.
    /// </summary>
    private static Deadline StartBudget(Deadline deadline, EffortBudget? effortBudget, SearchStats stats,
        long weightsLeft, long weight) =>
        effortBudget is null ? deadline.Share(weight, weightsLeft) : deadline.WithEffort(effortBudget, stats);

    /// <summary>
    /// Each start's weight in the time slicing. The late-type neighbourhoods are greedy re-runs of one
    /// order, so together they weigh one start: with T of them, each weighs 1 and every other start T.
    /// Without neighbourhoods every start weighs 1, the even share it always had; otherwise twenty item
    /// types would halve every other start's time, the first start's lattice included. O(starts).
    /// </summary>
    private static long[] SliceWeights(List<Start> starts)
    {
        static bool IsNeighbourhood(Start start) => start.OrderName.StartsWith("neighborhood:", StringComparison.Ordinal);
        long neighbourhoods = starts.Count(IsNeighbourhood);
        return neighbourhoods == 0
            ? [.. starts.Select(_ => 1L)]
            : [.. starts.Select(start => IsNeighbourhood(start) ? 1L : neighbourhoods)];
    }

    /// <summary>
    /// Which limit cut a start, the wall clock or the effort budget: at most one, and only for a
    /// start that was cut. The effort budget is named only when a poll found it spent and the
    /// search stopped there, not when a finished start used exactly its budget.
    /// </summary>
    private static (bool Wall, bool Effort) LimitsReached(bool reached, bool effortStopped, long remainingNs)
    {
        var effort = reached && effortStopped;
        return (reached && !effort && remainingNs <= 0, effort);
    }

    private static ImmutableArray<UnpackedItem> EffortLimited(ImmutableArray<UnpackedItem> unpacked, bool effortReached) =>
        effortReached
            ? [.. unpacked.Select(item => item.Reason == "time_limit"
                ? new UnpackedItem(item.Instance, "effort_limit", item.Details)
                : item)]
            : unpacked;

    private static PackingConfig StartConfig(Start start, PackingConfig config)
    {
        if (config.Profile == SolverProfile.Quality && IsAddedBlockStart(start.Solver))
        {
            // One plan, as balanced runs it by default: this start is there to be cheap.
            return config.WithSearchWidths(config.MaxCandidatesPerItem, 1, 1);
        }
        var orderName = start.OrderName;
        var beam = orderName.EndsWith(":beam", StringComparison.Ordinal);
        var late = orderName.Contains(":late_", StringComparison.Ordinal);
        if (!beam && (orderName.EndsWith(":greedy", StringComparison.Ordinal) || late))
        {
            return config.WithSearchWidths(1, 1, 1);
        }
        if (beam && late)
        {
            return config.WithSearchWidths(Math.Min(config.MaxCandidatesPerItem, LateTypeRefinementWidth),
                Math.Min(config.ContainerPlanBeamWidth, LateTypeRefinementWidth), config.ContainerPlanNodeLimit);
        }
        return config;
    }

    /// <summary>
    /// A refinement start re-runs the best eligible extreme-point answer so far: a neighborhood
    /// start moves one item type to the end; the beam start re-runs it at full width.
    /// </summary>
    private static Start? Refined(Start start, List<RawSolution> results, Dictionary<string, Start> completed,
        PackingConfig config)
    {
        var neighborhood = start.OrderName.StartsWith("neighborhood:", StringComparison.Ordinal);
        var scorer = ObjectiveScorers.Resolve(config.Objective, config);
        var best = results
            .Where(result => completed[result.SolverName].Solver is ExtremePointSolver
                             && (!neighborhood || result.SolverName.EndsWith(":greedy", StringComparison.Ordinal)))
            .Select(result => (Result: result, Key: SortKey.Of(Key(scorer.ScoreContainers(result.Containers, result.Unpacked)),
                result.SolverName)))
            .OrderBy(entry => entry.Key)
            .Select(entry => entry.Result)
            .FirstOrDefault();
        if (best is null)
        {
            return null;
        }
        var source = completed[best.SolverName];
        if (!neighborhood)
        {
            return source with { OrderName = $"{source.OrderName}:beam" };
        }
        var itemType = start.OrderName["neighborhood:".Length..];
        ImmutableArray<ItemInstance> order =
            [.. source.Order.Where(item => item.Item.Id != itemType), .. source.Order.Where(item => item.Item.Id == itemType)];
        return new Start(source.Solver, $"{source.OrderName}:late_{itemType}", order);
    }

    private static SortKey Key(ScoreVector score) => SortKey.Of([.. score.Keys.Select(key => (object)key)]);

    private PortfolioRun FinishPortfolio(ImmutableArray<ItemInstance> items, ImmutableArray<Container> containers,
        PackingConfig config, Deadline deadline, List<RawSolution> results, List<StartRecord> records,
        ImmutableArray<PackedContainer> preloaded)
    {
        var globalDeadline = deadline.Expired;
        var finished = records.Select(record => record with { GlobalDeadlineReached = globalDeadline }).ToList();
        if (results.Count == 0)
        {
            const string fallbackId = "portfolio:fallback";
            results.Add(new RawSolution(fallbackId, preloaded,
                [.. items.Select(item => UnpackedFor(item, containers, config, true))], new SearchStats(), true));
            finished.Add(new StartRecord(fallbackId, true, true, false, GlobalDeadlineReached: globalDeadline));
        }
        else if (config.EffortBudget is { } effortBudget)
        {
            var best = BestAnswer(results, config);
            results[best] = FinishedOrder(results[best], containers, config, deadline, preloaded.Length, effortBudget);
        }
        return new PortfolioRun([.. results], [.. finished]);
    }

    /// <summary>The answer the ranking would put first: by the objective, then start id; the earliest on a tie. O(r) scores.</summary>
    private static int BestAnswer(List<RawSolution> results, PackingConfig config) =>
        Enumerable.Range(0, results.Count)
            .OrderBy(index => ScorePlan(results[index], config))
            .ThenBy(index => results[index].SolverName, Units.CodePointComparer.Instance)
            .First();

    private static ScoreVector ScorePlan(RawSolution solution, PackingConfig config) =>
        ScorePlan(solution.Containers, [.. solution.Unpacked.Select(unpacked => unpacked.Instance)], config);

    /// <summary>
    /// <paramref name="raw"/> with its leftover units placed, when the effort budget cut it
    ///. A budget spent choosing among container types leaves units behind that a few
    /// more placements would ship. This step does not choose: it tops up the container opened last,
    /// unless that is one of the <paramref name="fixedCount"/>, then opens further ones, trying at
    /// most <see cref="FinishingTypes"/> types a round. It runs on the portfolio's best answer
    /// only, so a start that packed everything is never replaced, and spends at most the start's
    /// budget once more. That work is outside the reported counters, which stay within the
    /// caller's limits, and the answer still says the budget stopped the search. A container
    /// its rate table cannot price is never kept: it would turn a shippable answer into a refusal.
    /// </summary>
    private RawSolution FinishedOrder(RawSolution raw, ImmutableArray<Container> containers, PackingConfig config,
        Deadline deadline, int fixedCount, EffortBudget effortBudget)
    {
        if (raw.Unpacked.IsEmpty || !raw.EffortLimitReached)
        {
            return raw;
        }
        var stats = new SearchStats();
        var solver = new ExtremePointSolver(customConstraints);
        ImmutableArray<ItemInstance> leftover = [.. raw.Unpacked.Select(unpacked => unpacked.Instance)];
        var finishing = new Finishing(solver, StartConfig(new Start(solver, "volume:greedy", leftover), config),
            stats, deadline.WithEffort(effortBudget, stats));
        var packed = raw.Containers.ToList();
        var remaining = VolumeOrdered(leftover, finishing.Config);
        if (packed.Count > fixedCount)
        {
            remaining = TopUp(finishing, packed, remaining, containers);
        }
        remaining = OpenFurther(finishing, packed, remaining, containers);
        if (ScorePlan(packed, remaining, finishing.Config) >= ScorePlan(raw, finishing.Config))
        {
            return raw;
        }
        var stated = raw.Unpacked.ToDictionary(unpacked => unpacked.Instance.Id, StringComparer.Ordinal);
        return raw with
        {
            Containers = [.. packed],
            Unpacked =
            [
                .. remaining.Select(unit => stated.GetValueOrDefault(unit.Id) ?? new UnpackedItem(unit, "effort_limit")),
            ],
            Exhaustive = false,
        };
    }

    /// <summary>What the finishing step searches with: a greedy plan on a budget of its own.</summary>
    private sealed record Finishing(ISingleContainerSolver Solver, PackingConfig Config, SearchStats Stats,
        Deadline Budget);

    /// <summary>One container's finishing trial, or null where the budget is spent, nothing was placed or it has no price.</summary>
    private SingleContainerSolution? Filled(Finishing finishing, Container container, int sequence,
        ImmutableArray<ItemInstance> units)
    {
        if (finishing.Budget.Expired)
        {
            return null;
        }
        try
        {
            var (one, _) = Trial(finishing.Solver, container, sequence, units, finishing.Config, finishing.Stats,
                finishing.Budget);
            var kept = one.State.PlacementCount > 0
                && ObjectiveScorers.UnpriceableContainer([PackedState(one.State).Item1], finishing.Config) is null;
            return kept ? one : null;
        }
        catch (TimeLimitReachedException)
        {
            return null;
        }
    }

    /// <summary>Repacks the last container with the leftover units too, keeping it only if it then holds more.</summary>
    private ImmutableArray<ItemInstance> TopUp(Finishing finishing, List<PackedContainer> packed,
        ImmutableArray<ItemInstance> remaining, ImmutableArray<Container> containers)
    {
        var last = packed[^1];
        var declared = containers.First(container => container.Id == last.Container.Id);
        var held = last.ExpandPlacements().Select(placement => placement.Instance).ToList();
        var units = VolumeOrdered([.. held, .. remaining], finishing.Config);
        if (Filled(finishing, declared, last.Sequence, units) is not { } one || one.State.PlacementCount <= held.Count)
        {
            return remaining;
        }
        var (committed, ids) = PackedState(one.State);
        packed[^1] = committed;
        return [.. units.Where(unit => !ids.Contains(unit.Id))];
    }

    /// <summary>Opens further containers, each round the trial the greedy plan would keep, until none places a unit.</summary>
    private ImmutableArray<ItemInstance> OpenFurther(Finishing finishing, List<PackedContainer> packed,
        ImmutableArray<ItemInstance> remaining, ImmutableArray<Container> containers)
    {
        var config = finishing.Config;
        var maximum = config.MaxContainers ?? (long)packed.Count + remaining.Length;
        while (!remaining.IsEmpty && packed.Count < maximum)
        {
            (SortKey Score, SingleContainerSolution Solution)? best = null;
            foreach (var container in FinishingCandidates(remaining, containers, OpenedByType(packed), config))
            {
                var sequence = 1 + packed.Where(box => box.Container.Id == container.Id)
                    .Select(box => box.Sequence).DefaultIfEmpty(0).Max();
                if (Filled(finishing, container, sequence, remaining) is not { } one)
                {
                    continue;
                }
                var score = RoundScore(one, remaining.Length, config);
                if (best is null || score < best.Value.Score)
                {
                    best = (score, one);
                }
                if (one.State.PlacementCount == remaining.Length)
                {
                    break;
                }
            }
            if (best is not { } winner)
            {
                break;
            }
            var (committed, ids) = PackedState(winner.Solution.State);
            packed.Add(committed);
            remaining = [.. remaining.Where(unit => !ids.Contains(unit.Id))];
        }
        return remaining;
    }

    /// <summary>Largest first, behind the lead keys every ordering starts with.</summary>
    private static ImmutableArray<ItemInstance> VolumeOrdered(IEnumerable<ItemInstance> units, PackingConfig config) =>
        [.. units.OrderBy(unit => Ordering.Key(unit, config, -unit.Dimensions.Volume, -unit.Dimensions.MaxEdge,
            -unit.Weight.Ticks, unit.Id))];

    /// <summary>
    /// The container types worth a trial for these units: the cheapest that could hold them all by
    /// size, volume and weight, then the roomiest that could. Where none could, the roomiest that
    /// hold any unit. For u units, T types and d distinct items,
    /// expected O(u + T log(T+1) + T*d) with bounded eligibility checks.
    /// </summary>
    private static List<Container> FinishingCandidates(IReadOnlyList<ItemInstance> units,
        IReadOnlyList<Container> containers, Dictionary<string, int> opened, PackingConfig config)
    {
        var distinct = units.DistinctBy(unit => unit.Item.Id, StringComparer.Ordinal).ToList();
        var volume = units.Aggregate(Int128.Zero, (sum, unit) => sum + Nesting.ItemOccupiedVolume(unit));
        // 128 bits: a total past 64 is past every payload a container may state.
        var weight = units.Aggregate(Int128.Zero, (sum, unit) => sum + unit.Weight.Ticks);

        // Whether this unit may go into this container type and fits it empty in an allowed rotation.
        bool Holds(Container container, ItemInstance unit) =>
            (unit.Item.EligibleContainerTags.Count == 0 || unit.Item.EligibleContainerTags.Overlaps(container.Tags))
            && unit.Dimensions.UniqueRotations(unit.Item.AllowedRotations)
                .Any(pair => FitsAlone(container, pair.Dimensions.Expand(config.Clearance)));

        bool CouldHoldAll(Container container) =>
            container.InnerDimensions.Volume >= volume
            && (container.MaxPayload is not { } payload || payload.Ticks >= weight)
            && distinct.All(unit => Holds(container, unit));

        var inStock = containers.Where(container => container.Quantity is not { } quantity
            || opened.GetValueOrDefault(container.Id) < quantity).ToList();
        var roomiest = inStock.OrderBy(c => SortKey.Of(-c.InnerDimensions.Volume, c.CostMinor, c.Id)).ToList();
        var chosen = CostOrder(inStock).Where(CouldHoldAll).Take(FinishingTypes - 1).ToList();
        if (chosen.Count == 0)
        {
            return [.. roomiest.Where(container => distinct.Any(unit => Holds(container, unit))).Take(FinishingTypes)];
        }
        var mostRoom = roomiest.First(CouldHoldAll);
        if (!chosen.Contains(mostRoom))
        {
            chosen.Add(mostRoom);
        }
        return chosen;
    }

    private UnpackedItem UnpackedFor(ItemInstance instance, IReadOnlyList<Container> containers, PackingConfig config,
        bool reached)
    {
        var (reason, details) = UnpackedReason(instance, containers, config, reached);
        return new UnpackedItem(instance, reason, details);
    }

    /// <summary>
    /// The strongest reason that can be proven for an unplaced item: geometry and payload
    /// first, then a registered constraint's own proof, then the search-dependent reasons.
    /// </summary>
    private (string Reason, ImmutableArray<string> Details) UnpackedReason(ItemInstance instance,
        IReadOnlyList<Container> containers, PackingConfig config, bool reached)
    {
        // A rotation is the obstacle only if the envelope every solver places fits in another one.
        bool FitsWith(IEnumerable<Rotation> rotations) => containers.Any(container =>
            instance.Dimensions.UniqueRotations(rotations).Any(pair => FitsAlone(container, pair.Dimensions.Expand(config.Clearance))));
        var proof = customConstraints.OfType<IProvenRejection>()
            .Select(constraint => constraint.ProvesUnplaceable(instance, containers))
            .FirstOrDefault(found => found is not null);
        if (!FitsWith(Rotations.All))
        {
            return ("no_compatible_container_dimensions", []);
        }
        if (!FitsWith(instance.Item.AllowedRotations))
        {
            return ("rotation_restricted", []);
        }
        if (!containers.Any(container => container.MaxPayload is not { } payload || instance.Weight.Ticks <= payload.Ticks))
        {
            return ("payload_exceeded", []);
        }
        if (instance.Item.EligibleContainerTags.Count > 0
            && !containers.Any(container => instance.Item.EligibleContainerTags.Overlaps(container.Tags)))
        {
            return ("no_eligible_container", []);
        }
        if (proof is { } proven)
        {
            return (proven.Reason, [proven.Detail]);
        }
        if (reached)
        {
            return ("time_limit", []);
        }
        return string.IsNullOrEmpty(instance.Item.Group) ? ("no_feasible_placement", []) : ("group_cannot_fit_together", []);
    }

    /// <summary>
    /// Whether one box of these dimensions fits this container empty: the frame, and for a bag the
    /// girth rule too, so a bag too thin for an item proves it unplaceable.
    /// </summary>
    private static bool FitsAlone(Container container, Dimensions dimensions) =>
        container.Girth is { } girth
            ? FlatBag.FitsAlone(container.InnerDimensions, dimensions, girth)
            : dimensions.FitsInside(container.InnerDimensions);

    /// <summary>How many containers of each template a layout opened. O(P), once per layout.</summary>
    private static Dictionary<string, int> OpenedByType(IEnumerable<PackedContainer> packed)
    {
        var opened = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var packedContainer in packed)
        {
            opened[packedContainer.Container.Id] = opened.GetValueOrDefault(packedContainer.Container.Id) + 1;
        }
        return opened;
    }

    /// <summary>
    /// The container limit that left <paramref name="instance"/> out, for the
    /// <c>no_feasible_placement</c> fallback, or null when no limit explains it. Only
    /// containers that admit the item on every structural count are asked: when an axle refuses
    /// the item alone in every one of them, the axle is the reason; otherwise, when every one that
    /// would take it alone is out of stock, or <c>max_containers</c> is reached, the inventory is.
    /// O(C * R) for C templates and R rotations, reading only the request and the final layout.
    /// </summary>
    private static string? LimitReason(ItemInstance instance, IReadOnlyList<Container> containers,
        Dictionary<string, int> opened, PackingConfig config)
    {
        var item = instance.Item;
        var envelopes = instance.Dimensions.UniqueRotations(item.AllowedRotations)
            .Select(pair => pair.Dimensions.Expand(config.Clearance)).ToList();
        bool Compatible(Container container) =>
            envelopes.Any(envelope => FitsAlone(container, envelope))
            && (container.MaxPayload is not { } payload || instance.Weight.Ticks <= payload.Ticks)
            && (item.EligibleContainerTags.Count == 0 || item.EligibleContainerTags.Overlaps(container.Tags));
        bool AdmitsAlone(Container container) =>
            container.Axles is not { } axles
            || envelopes.Any(envelope => FitsAlone(container, envelope) && AxleLoad.AdmitsAlone(axles,
                container.TareWeight.Ticks, container.InnerDimensions.Length.Ticks, instance.Weight.Ticks,
                envelope.Length.Ticks));
        var candidates = containers.Where(Compatible).ToList();
        if (candidates.Count == 0)
        {
            return null;
        }
        var admitting = candidates.Where(AdmitsAlone).ToList();
        if (admitting.Count == 0)
        {
            return "axle_overloaded";
        }
        if (config.MaxContainers is { } maximum && opened.Values.Sum() >= maximum)
        {
            return "container_inventory_exhausted";
        }
        return admitting.All(container => container.Quantity is { } quantity && opened.GetValueOrDefault(container.Id) >= quantity)
            ? "container_inventory_exhausted"
            : null;
    }

    /// <summary>
    /// Whether the item would fit in an already-packed container's final layout with the support
    /// rule alone set aside -- an observed fact about that layout. No wall clock: the reason an item
    /// is reported unpacked must be a function of the request and the layout, never of machine load,
    /// so the searches run under a clock that never moves, each bounded by the layout's own
    /// candidate points (one candidate wanted). The verdict is a function of the item's declared
    /// attributes and the layout, so <paramref name="diagnostic"/> keeps one per item type, or one
    /// per instance where a caller's own constraint may read the instance itself.
    /// </summary>
    private bool SupportIsTheBlocker(ItemInstance instance, SupportDiagnostic diagnostic, PackingConfig config)
    {
        var key = customConstraints.Count > 0 ? instance.Id : instance.Item.Id;
        if (!diagnostic.Verdicts.TryGetValue(key, out var verdict))
        {
            verdict = ObserveSupportBlocker(instance, diagnostic, config);
            diagnostic.Verdicts[key] = verdict;
        }
        return verdict;
    }

    private bool ObserveSupportBlocker(ItemInstance instance, SupportDiagnostic diagnostic, PackingConfig config)
    {
        var constraints = BeamPack.DefaultConstraints(config, customConstraints);
        var support = constraints.OfType<SupportConstraint>().ToList();
        if (support.Count == 0 || support.All(constraint => !constraint.AppliesTo(instance)))
        {
            return false;
        }
        var withoutSupport = constraints.Where(constraint => constraint is not SupportConstraint).ToList();
        var budget = new Deadline(0, limitNs: 1, clock: () => 0);
        for (var index = 0; index < diagnostic.Packed.Count; index++)
        {
            var state = diagnostic.State(index);
            if (CandidateFinder.Find(state, instance, config, withoutSupport, new SearchStats(), budget, 1).Count == 0)
            {
                continue;
            }
            if (CandidateFinder.Find(state, instance, config, constraints, new SearchStats(), budget, 1).Count == 0)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>The verdicts and replayed container states of one final layout, scoped to the diagnosis of that layout.</summary>
    private sealed class SupportDiagnostic(IReadOnlyList<PackedContainer> packed)
    {
        private readonly Dictionary<int, ContainerState> states = [];

        public IReadOnlyList<PackedContainer> Packed { get; } = packed;

        public Dictionary<string, bool> Verdicts { get; } = new(StringComparer.Ordinal);

        /// <summary>The layout's <paramref name="index"/>th container replayed, built once per layout rather than once per unpacked item.</summary>
        public ContainerState State(int index)
        {
            if (!states.TryGetValue(index, out var state))
            {
                var packedContainer = Packed[index];
                state = new ContainerState(packedContainer.Container, packedContainer.Sequence);
                foreach (var placement in packedContainer.Placements)
                {
                    state.Add(placement);
                }
                states[index] = state;
            }
            return state;
        }
    }

    private sealed record Outcome(ImmutableArray<PackedContainer> Packed, ImmutableArray<UnpackedItem> Unpacked,
        bool Exhaustive, bool Reached, bool DominantLattice);

    private Outcome AcrossContainers(ISingleContainerSolver solver, ImmutableArray<ItemInstance> items,
        ImmutableArray<Container> containers, PackingConfig config, SearchStats stats, Deadline deadline,
        ImmutableArray<PackedContainer> preloaded)
    {
        var opened = OpenPreloaded(solver, preloaded, items, containers, config, stats, deadline);
        return config.ContainerPlanBeamWidth > 1 && containerSelector is DefaultContainerSelector
            ? AcrossContainersBeam(solver, items, containers, config, stats, deadline, opened)
            : AcrossContainersGreedy(solver, items, containers, config, stats, deadline, opened);
    }

    /// <summary>
    /// Fills every container holding fixed items, first, and keeps it whatever it gets; returns
    /// the plan every start continues from. A container search cannot fill -- the deadline has
    /// passed, or the solver ran out of time -- is kept with its fixed items alone: dropping it
    /// would drop items the request says are already loaded. One single-container solve per
    /// fixed container.
    /// </summary>
    private static (Plan Plan, bool Reached) OpenPreloaded(ISingleContainerSolver solver,
        ImmutableArray<PackedContainer> preloaded, ImmutableArray<ItemInstance> items,
        ImmutableArray<Container> containers, PackingConfig config, SearchStats stats, Deadline deadline)
    {
        var plan = new Plan([], items,
            containers.ToImmutableDictionary(c => c.Id, c => c.Quantity, StringComparer.Ordinal),
            containers.ToImmutableDictionary(c => c.Id, _ => 0, StringComparer.Ordinal));
        var reached = false;
        foreach (var fixedContainer in preloaded)
        {
            var seeded = fixedContainer.Container.WithPreloaded(fixedContainer.Placements);
            SingleContainerSolution? one = null;
            if (!reached && !deadline.Expired)
            {
                try
                {
                    one = solver.PackOne(seeded, fixedContainer.Sequence, plan.Remaining, config, stats, deadline);
                }
                catch (TimeLimitReachedException)
                {
                    one = null;
                }
            }
            if (one is null || one.TimeLimitReached)
            {
                reached = true;
            }
            var state = one?.State ?? new ContainerState(seeded, fixedContainer.Sequence);
            var (packedContainer, ids) = PackedState(state);
            plan = new Plan(
                plan.Packed.Add(packedContainer),
                [.. plan.Remaining.Where(item => !ids.Contains(item.Id))],
                plan.Inventory[seeded.Id] is { } count ? plan.Inventory.SetItem(seeded.Id, count - 1) : plan.Inventory,
                plan.Sequences.SetItem(seeded.Id, fixedContainer.Sequence),
                plan.Exhaustive && one is not null && one.Exhaustive,
                plan.DominantLattice && one is not null && one.DominantLattice);
        }
        return (plan, reached);
    }

    /// <summary>
    /// A result carries the request's container, not the seeded instance: anything that rebuilds
    /// a state from a packed container re-adds every placement itself, and a seeded container
    /// would add the fixed ones twice.
    /// </summary>
    private static (PackedContainer Packed, HashSet<string> Ids) PackedState(ContainerState state)
    {
        var container = state.Container.Preloaded.IsEmpty ? state.Container : state.Container.WithPreloaded([]);
        if (state.LatticeSummary is { } summary)
        {
            return (new PackedContainer(container, state.Sequence, [], summary, state.LatticeItems),
                state.LatticeItems.Select(item => item.Id).ToHashSet(StringComparer.Ordinal));
        }
        return (new PackedContainer(container, state.Sequence, Loads.WithTopLoads(state.Placements)),
            state.Placements.Select(placement => placement.Instance.Id).ToHashSet(StringComparer.Ordinal));
    }

    private static long MaximumContainers(IReadOnlyList<ItemInstance> items, IReadOnlyList<Container> containers,
        PackingConfig config) =>
        config.MaxContainers ?? containers.Sum(container => (long)(container.Quantity ?? items.Count));

    private static List<Container> CostOrder(IReadOnlyList<Container> containers) =>
        [.. containers.OrderBy(c => SortKey.Of(c.CostMinor, c.InnerDimensions.Volume, c.Id))];

    /// <summary>
    /// The greedy container plan; under <c>lowest_cost</c>, the cheaper of two. Opening the
    /// container that seats the most pieces is right when one box holds the order, and opening the one
    /// whose projected cost is least is right when several cheap boxes hold it: on 73 conformance
    /// requests each lost to the other somewhere. Both plans are built and the objective's own score
    /// keeps the better, the first on a tie, so no answer costs more than before. Twice the
    /// container-planning work, for this objective only: O(rounds * c * S) as before with a constant
    /// of two, plus O(p) to score each plan.
    /// </summary>
    private Outcome AcrossContainersGreedy(ISingleContainerSolver solver, ImmutableArray<ItemInstance> items,
        ImmutableArray<Container> containers, PackingConfig config, SearchStats stats, Deadline deadline,
        (Plan Plan, bool Reached) opened)
    {
        var plan = GreedyPlan(solver, items, containers, config, stats, deadline, opened, projectedCost: false);
        if (config.Objective != "lowest_cost" || containerSelector is not DefaultContainerSelector)
        {
            return plan;
        }
        if (plan.Reached || !ProjectedCostCanBeat(plan.Packed, containers))
        {
            return plan;
        }
        var projected = GreedyPlan(solver, items, containers, config, stats, deadline, opened, projectedCost: true);
        // A plan a limit stopped is not comparable, and a larger budget could make it the cheaper one.
        if (projected.Reached)
        {
            return plan with { Exhaustive = false, Reached = true };
        }
        var first = ScorePlan(plan.Packed, [.. plan.Unpacked.Select(unpacked => unpacked.Instance)], config);
        var second = ScorePlan(projected.Packed, [.. projected.Unpacked.Select(unpacked => unpacked.Instance)], config);
        return second < first ? projected : plan;
    }

    /// <summary>
    /// Whether the projected-cost greedy plan could cost less than <paramref name="packed"/>.
    /// Not when every type costs the same: the projected cost then orders trials as the pieces they
    /// seat do, so the plan would be the same. Not when <paramref name="packed"/> already costs no more
    /// than the cheapest type, since any plan opens at least one container. O(c + p).
    /// </summary>
    private static bool ProjectedCostCanBeat(IReadOnlyList<PackedContainer> packed, IReadOnlyList<Container> containers)
    {
        var cheapest = containers.Min(container => container.CostMinor);
        var dearest = containers.Max(container => container.CostMinor);
        // A made-to-measure box is priced as fabricated, so its trials differ in cost.
        if (cheapest == dearest && containers.All(container => container.MadeToMeasure is null))
        {
            return false;
        }
        return packed.Aggregate(Int128.Zero, (sum, box) => sum + box.Container.CostMinor) > cheapest;
    }

    private Outcome GreedyPlan(ISingleContainerSolver solver, ImmutableArray<ItemInstance> items,
        ImmutableArray<Container> containers, PackingConfig config, SearchStats stats, Deadline deadline,
        (Plan Plan, bool Reached) opened, bool projectedCost)
    {
        var (start, reached) = opened;
        var remaining = start.Remaining.ToList();
        var packed = start.Packed.ToList();
        var (exhaustive, dominantLattice) = (start.Exhaustive, start.DominantLattice);
        var inventory = new Dictionary<string, int?>(start.Inventory, StringComparer.Ordinal);
        var sequences = new Dictionary<string, int>(start.Sequences, StringComparer.Ordinal);
        var maximum = MaximumContainers(items, containers, config);
        var ordered = CostOrder(containers);
        while (remaining.Count > 0 && packed.Count < maximum && !reached)
        {
            if (deadline.Expired)
            {
                reached = true;
                break;
            }
            ImmutableArray<ItemInstance> roundItems = [.. remaining];
            (SortKey Score, SingleContainerSolution Solution)? best = null;
            foreach (var container in ordered)
            {
                if (inventory[container.Id] is <= 0)
                {
                    continue;
                }
                SingleContainerSolution one;
                try
                {
                    (one, _) = Trial(solver, container, sequences[container.Id] + 1, roundItems, config, stats, deadline);
                }
                catch (TimeLimitReachedException)
                {
                    reached = true;
                    break;
                }
                reached = reached || one.TimeLimitReached;
                if (one.State.PlacementCount == 0)
                {
                    if (reached)
                    {
                        break;
                    }
                    continue;
                }
                var score = RoundScore(one, roundItems.Length, config, projectedCost);
                if (best is null || score < best.Value.Score)
                {
                    best = (score, one);
                }
                if (reached)
                {
                    break;
                }
            }
            if (best is not { } winner)
            {
                break;
            }
            var chosen = winner.Solution.State.Container;
            sequences[chosen.Id]++;
            exhaustive = exhaustive && winner.Solution.Exhaustive;
            dominantLattice = dominantLattice && winner.Solution.DominantLattice;
            if (inventory[chosen.Id] is { } left)
            {
                inventory[chosen.Id] = left - 1;
            }
            var (committed, ids) = PackedState(winner.Solution.State);
            packed.Add(committed);
            remaining = [.. remaining.Where(item => !ids.Contains(item.Id))];
            if (reached)
            {
                break;
            }
        }
        var unpacked = Diagnose(remaining, containers, packed, config, reached);
        var proven = exhaustive && !reached && unpacked.IsEmpty && packed.Count == 1;
        return new Outcome([.. packed], unpacked, proven, reached, dominantLattice);
    }

    /// <summary>
    /// How one container's trial ranks in its round, read from the container the trial built, so a
    /// made-to-measure trial prices the box that ships: weight-priced objectives rank by what the
    /// carrier bills, <c>maximum_volume</c> by the volume loaded unless a caller chose the selector.
    /// </summary>
    private SortKey RoundScore(SingleContainerSolution one, int roundCount, PackingConfig config, bool projectedCost = false)
    {
        var container = one.State.Container;
        if (config.Objective is not ("shipping_cost" or "lowest_landed_cost") || config.DimensionalWeightDivisor is null)
        {
            if (projectedCost)
            {
                // The round keeps the trial whose container, opened as often as the round's
                // items would need, costs least, not the one that seated the most pieces. The product
                // is held in 128 bits: 2^53 - 1 times a million items passes 64. O(1).
                var seated = one.State.PlacementCount;
                var needed = Units.IntMath.CeilDiv(roundCount, Math.Max(seated, 1));
                return SortKey.Of((Int128)container.CostMinor * needed, -seated, container.CostMinor,
                    container.InnerDimensions.Volume - one.State.UsedVolumeTicks, container.Id);
            }
            if (config.RanksByVolume && containerSelector is DefaultContainerSelector)
            {
                var used = one.State.UsedVolumeTicks;
                return SortKey.Of(-used, container.CostMinor, container.InnerDimensions.Volume - used, container.Id);
            }
            return containerSelector.Score(container, one);
        }
        var billed = Math.Max(container.TareWeight.Ticks + one.State.PayloadTicks, one.State.BilledDimensionalTicks(config));
        var placed = one.State.PlacementCount;
        if (config.Objective == "shipping_cost")
        {
            return SortKey.Of(-placed, billed, container.Id);
        }
        var charge = container.RateTable?.ChargeMinorOrNull(Billing.Grams(billed));
        var containersNeeded = Units.IntMath.CeilDiv(roundCount, Math.Max(placed, 1));
        return SortKey.Of(charge ?? Billing.UnpriceableMinor, containersNeeded, -placed, container.Id);
    }

    private ImmutableArray<UnpackedItem> Diagnose(IReadOnlyList<ItemInstance> remaining, IReadOnlyList<Container> containers,
        IReadOnlyList<PackedContainer> packed, PackingConfig config, bool reached)
    {
        var unpacked = ImmutableArray.CreateBuilder<UnpackedItem>(remaining.Count);
        var opened = OpenedByType(packed);
        var diagnostic = new SupportDiagnostic(packed);
        foreach (var instance in remaining)
        {
            var (reason, details) = UnpackedReason(instance, containers, config, reached);
            if (reason == "no_feasible_placement" && SupportIsTheBlocker(instance, diagnostic, config))
            {
                reason = "insufficient_support";
            }
            if (reason == "no_feasible_placement")
            {
                reason = LimitReason(instance, containers, opened, config) ?? reason;
            }
            unpacked.Add(new UnpackedItem(instance, reason, details));
        }
        return unpacked.MoveToImmutable();
    }

    /// <summary>
    /// One container's trial for a round, and how many single-container solves it spent: a declared
    /// container is one solve; a made-to-measure one runs the rung chain and returns its trial
    /// already fabricated; a pallet frame packs its deck first.
    /// </summary>
    private (SingleContainerSolution Solution, int Trials) Trial(ISingleContainerSolver solver, Container container,
        int sequence, ImmutableArray<ItemInstance> items, PackingConfig config, SearchStats stats, Deadline deadline)
    {
        if (container.MadeToMeasure is not null)
        {
            return MadeToMeasureTrial(solver, container, sequence, items, config, stats, deadline);
        }
        if (container.Deck is not null && container.Preloaded.IsEmpty)
        {
            return PalletTrial(solver, container, sequence, items, config, stats, deadline);
        }
        return (solver.PackOne(container, sequence, items, config, stats, deadline), 1);
    }

    /// <summary>
    /// Packs the deck alone first and uses the overhang only when it places more. Every solver
    /// starts at its frame's origin, the corner of the overhang zone, so a frame solve overhangs
    /// even a load the deck holds, and is billed for it. The deck rung is the container as
    /// declared; its trial moves onto the frame unchanged. At most two solves; a deck rung that did
    /// not place everything proves nothing about the frame, so a trial that needed both is never
    /// exhaustive. A frame with fixed items skips the rung, since they may already overhang.
    /// </summary>
    private static (SingleContainerSolution Solution, int Trials) PalletTrial(ISingleContainerSolver solver,
        Container container, int sequence, ImmutableArray<ItemInstance> items, PackingConfig config, SearchStats stats,
        Deadline deadline)
    {
        var rungConfig = config.WithPlacementCoordinates();
        var deck = container.Deck!.Value;
        var onDeck = solver.PackOne(PalletOverhang.DeckAlone(container), sequence, items, rungConfig, stats, deadline);
        if (onDeck.State.PlacementCount == items.Length || onDeck.TimeLimitReached || deadline.Expired)
        {
            return (Moved(container, onDeck, deck.X, deck.Y), 1);
        }
        SingleContainerSolution framed;
        try
        {
            framed = solver.PackOne(container, sequence, items, rungConfig, stats, deadline);
        }
        catch (TimeLimitReachedException)
        {
            return (Moved(container, onDeck, deck.X, deck.Y) with { Exhaustive = false, TimeLimitReached = true }, 1);
        }
        if (framed.State.PlacementCount > onDeck.State.PlacementCount)
        {
            return (Seated(container, framed, config) with { Exhaustive = false }, 2);
        }
        return (Moved(container, onDeck, deck.X, deck.Y) with
        {
            Exhaustive = false, TimeLimitReached = framed.TimeLimitReached,
        }, 2);
    }

    /// <summary>
    /// A trial's whole load moved by (dx, dy) on the frame, rebuilt so the state's points and index
    /// describe the frame. Relative geometry is unchanged, so only a floor placement's support, its
    /// overlap with the deck, is measured again. O(p) adds.
    /// </summary>
    private static SingleContainerSolution Moved(Container frame, SingleContainerSolution one, long dx, long dy)
    {
        var state = new ContainerState(frame, one.State.Sequence);
        foreach (var placement in one.State.Placements)
        {
            var moved = placement with
            {
                Position = Shifted(placement.Position, dx, dy),
                EnvelopeOrigin = Shifted(placement.EnvelopeOrigin, dx, dy),
            };
            if (moved.EnvelopeOrigin.Z == 0)
            {
                moved = moved with { SupportRatio = PalletOverhang.FloorSupportRatio(frame.Deck, moved.EnvelopeBox) };
            }
            state.Add(moved);
        }
        return one with { State = state, DominantLattice = false };
    }

    /// <summary>
    /// A frame trial moved to the least overhang (<see cref="PalletOverhang.CentringOffset"/>), kept
    /// where the solver left it if the move would leave a floor placement short of support. O(p).
    /// </summary>
    private static SingleContainerSolution Seated(Container frame, SingleContainerSolution one, PackingConfig config)
    {
        var (dx, dy) = PalletOverhang.CentringOffset(frame.Deck!.Value,
            [.. one.State.Placements.Select(placement => placement.EnvelopeBox)]);
        if (dx == 0 && dy == 0)
        {
            return one;
        }
        var seated = Moved(frame, one, dx, dy);
        var support = new SupportConstraint(config.MinimumSupportRatio);
        var floorHolds = seated.State.Placements.Where(placement => placement.EnvelopeOrigin.Z == 0).All(placement =>
            support.Evaluate(new ConstraintContext(frame, [], placement.Instance, placement.EnvelopeOrigin,
                placement.Rotation, placement.Dimensions, placement.EnvelopeDimensions)).Allowed);
        return floorHolds ? seated : one;
    }

    private static Point Shifted(Point point, long dx, long dy) => new(point.X + dx, point.Y + dy, point.Z);

    /// <summary>
    /// Tries each solving envelope in ascending order and keeps the first that places every item;
    /// failing that, the trial this round's own key prefers, the smaller rung on a tie. At most four
    /// solves with two trial states alive. A compact lattice cannot describe a box cut to the
    /// achieved extent, so the rung solves always report coordinates, and a rung choice is a
    /// heuristic, so the trial is never exhaustive.
    /// </summary>
    private (SingleContainerSolution Solution, int Trials) MadeToMeasureTrial(ISingleContainerSolver solver,
        Container container, int sequence, ImmutableArray<ItemInstance> items, PackingConfig config, SearchStats stats,
        Deadline deadline)
    {
        var spec = container.MadeToMeasure!;
        var edges = MadeToMeasure.InstanceEdges(items.Select(item => item.Dimensions), config.Clearance.Ticks);
        var rungs = spec.SolvingEnvelopes(Triple.Of(container.InnerDimensions), edges);
        var rungConfig = config.WithPlacementCoordinates();
        SingleContainerSolution? best = null;
        SortKey? bestKey = null;
        SingleContainerSolution? last = null;
        var stopped = false;
        var trials = 0;
        foreach (var rung in rungs)
        {
            SingleContainerSolution one;
            try
            {
                one = solver.PackOne(container.WithEnvelope(rung), sequence, items, rungConfig, stats, deadline);
            }
            catch (TimeLimitReachedException) when (best is not null)
            {
                stopped = true;
                break;
            }
            trials++;
            stopped = one.TimeLimitReached;
            last = one;
            if (one.State.PlacementCount > 0)
            {
                var trial = Fabricated(container, one);
                if (!KeepsReserve(trial.State))
                {
                    trial = Fabricated(container, one, rung);
                }
                if (one.State.PlacementCount == items.Length)
                {
                    return (trial, trials);
                }
                var key = RoundScore(trial, items.Length, config, projectedCost: false);
                if (best is null || key < bestKey!)
                {
                    (best, bestKey) = (trial, key);
                }
            }
            if (stopped || deadline.Expired)
            {
                stopped = true;
                break;
            }
        }
        var chosen = best ?? last!;
        return (chosen with { TimeLimitReached = chosen.TimeLimitReached || stopped }, trials);
    }

    /// <summary>
    /// A rung trial as the box cut for it: the achieved extent of its placements, envelope far
    /// faces with clearance, rounded up onto the machine grid; or, given <paramref name="rung"/>, the
    /// rung itself, which is already on the grid. O(p).
    /// </summary>
    private static SingleContainerSolution Fabricated(Container declared, SingleContainerSolution one, Triple? rung = null)
    {
        var achieved = rung ?? FlatBag.ExtentOf(one.State.Placements.Select(placement => placement.EnvelopeBox));
        return one with { State = one.State.CopyWith(declared.Fabricate(achieved)), Exhaustive = false, DominantLattice = false };
    }

    /// <summary>
    /// Whether a fabricated box keeps its void-fill reserve. The reserve is a share of the box that
    /// ships, so a box cut tight to its load can break a reserve the rung kept: the trial then cuts
    /// the rung itself, on the grid by construction and solved under its reserve. O(1).
    /// </summary>
    private static bool KeepsReserve(ContainerState state) =>
        !(state.Container.VoidFillReserveRatio > 0) || state.UsedVolumeTicks <= SupportRatio.UsableVolume(state.Container);

    private sealed record Plan(
        ImmutableArray<PackedContainer> Packed,
        ImmutableArray<ItemInstance> Remaining,
        ImmutableDictionary<string, int?> Inventory,
        ImmutableDictionary<string, int> Sequences,
        bool Exhaustive = true,
        bool DominantLattice = true);

    /// <summary>
    /// A bounded deterministic beam over partial multi-container plans. Plans with the same
    /// remaining instances and inventory have identical continuations, so only the best closed
    /// prefix per signature survives. Each layer is O(w * T * P) for w plans, T templates and P
    /// one single-container solve.
    /// </summary>
    private Outcome AcrossContainersBeam(ISingleContainerSolver solver, ImmutableArray<ItemInstance> items,
        ImmutableArray<Container> containers, PackingConfig config, SearchStats stats, Deadline deadline,
        (Plan Plan, bool Reached) opened)
    {
        var ordered = CostOrder(containers);
        var maximum = MaximumContainers(items, containers, config);
        var (initial, reached) = opened;
        List<Plan> beam = reached ? [] : [initial];
        var incumbent = initial;
        var incumbentScore = ScorePlan(incumbent.Packed, incumbent.Remaining, config);
        long planNodes = 0;
        // A beam wider than its node budget used to stop after trying the first container in static
        // order, so the order chose it, not the objective: the budget is at least one trial per
        // container type for every plan the beam keeps, formed in 128 bits.
        var nodeLimit = Int128.Max(config.ContainerPlanNodeLimit, (Int128)config.ContainerPlanBeamWidth * containers.Length);
        while (beam.Count > 0 && planNodes < nodeLimit)
        {
            var expansions = new List<Plan>();
            foreach (var plan in beam)
            {
                if (plan.Remaining.IsEmpty || plan.Packed.Length >= maximum)
                {
                    // Already weighed against the incumbent when it was created (below), and the
                    // incumbent only ever improves, so it cannot win now.
                    continue;
                }
                foreach (var container in ordered)
                {
                    if (planNodes >= nodeLimit)
                    {
                        break;
                    }
                    if (deadline.Expired)
                    {
                        reached = true;
                        break;
                    }
                    if (plan.Inventory[container.Id] is <= 0)
                    {
                        continue;
                    }
                    SingleContainerSolution one;
                    int trials;
                    try
                    {
                        (one, trials) = Trial(solver, container, plan.Sequences[container.Id] + 1, plan.Remaining, config,
                            stats, deadline);
                    }
                    catch (TimeLimitReachedException)
                    {
                        planNodes++;
                        reached = true;
                        break;
                    }
                    // Each rung is one single-container solve, so the node limit keeps bounding the
                    // work of a made-to-measure chain.
                    planNodes += trials;
                    reached = reached || one.TimeLimitReached;
                    if (one.State.PlacementCount == 0)
                    {
                        continue;
                    }
                    var (packedContainer, ids) = PackedState(one.State);
                    var child = new Plan(
                        plan.Packed.Add(packedContainer),
                        [.. plan.Remaining.Where(item => !ids.Contains(item.Id))],
                        plan.Inventory[container.Id] is { } count ? plan.Inventory.SetItem(container.Id, count - 1) : plan.Inventory,
                        plan.Sequences.SetItem(container.Id, plan.Sequences[container.Id] + 1),
                        plan.Exhaustive && one.Exhaustive,
                        plan.DominantLattice && one.DominantLattice);
                    expansions.Add(child);
                    var childScore = ScorePlan(child.Packed, child.Remaining, config);
                    if (childScore < incumbentScore)
                    {
                        (incumbent, incumbentScore) = (child, childScore);
                    }
                    if (reached)
                    {
                        break;
                    }
                }
                if (reached)
                {
                    break;
                }
            }
            if (reached || expansions.Count == 0)
            {
                break;
            }
            beam = Dominant(expansions, config)
                .OrderBy(plan => PlanBoundKey(plan, containers, config))
                .Take((int)Math.Min(config.ContainerPlanBeamWidth, int.MaxValue))
                .ToList();
        }
        var unpacked = Diagnose(incumbent.Remaining, containers, incumbent.Packed, config, reached);
        // Exhaustive is a hint for extension scorers, not a proof: a result's optimal status comes
        // only from attaining the lower bound (Packer).
        var proven = incumbent.Exhaustive && !reached && unpacked.IsEmpty && incumbent.Packed.Length == 1;
        return new Outcome(incumbent.Packed, unpacked, proven, reached, incumbent.DominantLattice);
    }

    /// <summary>Keeps, per (remaining, inventory) signature, the plan with the best closed prefix, in first-seen order.</summary>
    private static List<Plan> Dominant(List<Plan> expansions, PackingConfig config)
    {
        var order = new List<string>();
        var dominant = new Dictionary<string, Plan>(StringComparer.Ordinal);
        foreach (var plan in expansions)
        {
            var signature = Signature(plan.Remaining) + "\u0001" + string.Join("\u0000",
                plan.Inventory.OrderBy(entry => entry.Key, Units.CodePointComparer.Instance)
                    .Select(entry => $"{entry.Key}\u0002{entry.Value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "~"}"));
            if (!dominant.TryGetValue(signature, out var previous))
            {
                order.Add(signature);
                dominant[signature] = plan;
            }
            else if (ScorePlan(plan.Packed, [], config) < ScorePlan(previous.Packed, [], config))
            {
                dominant[signature] = plan;
            }
        }
        return [.. order.Select(signature => dominant[signature])];
    }

    private static ScoreVector ScorePlan(IReadOnlyList<PackedContainer> packed, IReadOnlyList<ItemInstance> remaining,
        PackingConfig config) =>
        ObjectiveScorers.Resolve(config.Objective, config).ScoreContainers(packed,
            [.. remaining.Select(item => new UnpackedItem(item, "search_exhausted"))]);

    private static SortKey PlanBoundKey(Plan plan, IReadOnlyList<Container> containers, PackingConfig config)
    {
        var partial = ScorePlan(plan.Packed, [], config).Keys.ToArray();
        var countIndex = config.Objective == "default" ? 1 : 2;
        partial[countIndex] += AdditionalContainerLowerBound(plan, containers);
        return SortKey.Of([.. partial.Select(key => (object)key),
            SortKey.Of([.. plan.Remaining.Select(item => (object)item.Id)]),
            SortKey.Of([.. plan.Packed.Select(container => (object)container.Container.Id)])]);
    }

    /// <summary>
    /// An admissible bound on unopened containers: the largest available capacity granted to
    /// every future container. The volume half is disabled for nesting.
    /// </summary>
    private static long AdditionalContainerLowerBound(Plan plan, IReadOnlyList<Container> containers)
    {
        var available = containers.Where(c => plan.Inventory[c.Id] is null or > 0).ToList();
        if (plan.Remaining.IsEmpty || available.Count == 0)
        {
            return 0;
        }
        long lower = 0;
        if (!plan.Remaining.Any(item => item.Item.NestingHeight is not null))
        {
            var maximumVolume = available.Max(c => c.InnerDimensions.Volume);
            if (maximumVolume > 0)
            {
                // A hull counts its own solid, as the beam and exact floors do.
                var totalVolume = plan.Remaining.Aggregate(Int128.Zero, (sum, item) => sum + Nesting.ItemOccupiedVolume(item));
                lower = Math.Max(lower, (long)((totalVolume + maximumVolume - 1) / maximumVolume));
            }
        }
        var payloads = available.Where(c => c.MaxPayload is not null).Select(c => c.MaxPayload!.Value.Ticks).ToList();
        if (payloads.Count == available.Count && payloads.Count > 0)
        {
            var maximumPayload = payloads.Max();
            if (maximumPayload > 0)
            {
                var totalWeight = plan.Remaining.Aggregate(Int128.Zero, (sum, item) => sum + item.Weight.Ticks);
                lower = Math.Max(lower, (long)((totalWeight + maximumPayload - 1) / maximumPayload));
            }
        }
        return lower;
    }
}
