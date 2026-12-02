using System;
using System.Diagnostics;
using Packvium.Domain;

namespace Packvium.Algorithms;

/// <summary>Raised inside a search when its time or counted-work budget runs out.</summary>
public sealed class TimeLimitReachedException() : Exception("packing time limit reached");

/// <summary>Per-start search counters, reported as <c>algorithm.metrics</c>.</summary>
public sealed class SearchStats
{
    public long CandidatesEvaluated { get; set; }

    public long PlacementsAttempted { get; set; }

    public long CandidatePointsConsidered { get; set; }

    public long CollisionChecks { get; set; }

    public long SupportChecks { get; set; }

    public long SpacePartitions { get; set; }

    public long SearchNodesExpanded { get; set; }

    /// <summary>Times the exact hull test overruled an axis-aligned collision; internal, never serialised.</summary>
    public long HullRefinements { get; set; }

    public bool Exceeds(EffortBudget budget) =>
        (budget.MaxCandidatesEvaluated is { } candidates && CandidatesEvaluated >= candidates)
        || (budget.MaxPlacementAttempts is { } attempts && PlacementsAttempted >= attempts)
        || (budget.MaxSearchNodes is { } nodes && SearchNodesExpanded >= nodes);
}

/// <summary>
/// A monotonic budget that can hand bounded sub-budgets to individual starts. An attached
/// effort budget is read against a live <see cref="SearchStats"/>, so <see cref="Expired"/>
/// trips on whichever bound -- time or counted work -- is hit first. Only the counted bound is
/// reproducible; the clock is a latency safety cutoff.
/// <para>
/// A spent budget answers true to a poll, and that poll is a search refusing further work: the
/// deadline records it (<see cref="EffortStopped"/>), so the effort flag says the budget stopped
/// the search, not that a counter equals its limit afterwards. A search that used exactly its
/// budget and finished was not stopped. Code asking afterwards whether a search was cut reads
/// <see cref="Stopped"/>, which records nothing.
/// </para>
/// </summary>
public sealed class Deadline
{
    /// <summary>A start never gets less than this, so a long start list cannot starve a solver.</summary>
    public const long MinimumSliceNs = 1_000_000;

    private readonly Func<long> clock;
    private readonly EffortBudget? effortBudget;
    private readonly SearchStats? stats;

    public Deadline(long limitMs, long? limitNs = null, Func<long>? clock = null, EffortBudget? effortBudget = null,
        SearchStats? stats = null)
    {
        this.clock = clock ?? MonotonicNs;
        Started = this.clock();
        LimitNs = limitNs ?? checked(limitMs * 1_000_000);
        this.effortBudget = effortBudget;
        this.stats = stats;
    }

    public long Started { get; }

    public long LimitNs { get; }

    public long ElapsedMs => (clock() - Started) / 1_000_000;

    public long RemainingNs => LimitNs - (clock() - Started);

    /// <summary>Per-solve state: set once a poll found the effort budget spent and the search stopped there.</summary>
    public bool EffortStopped { get; private set; }

    /// <summary>Whether the budget is spent; a query that records nothing.</summary>
    public bool EffortExceeded => effortBudget is not null && stats is not null && stats.Exceeds(effortBudget);

    /// <summary>Whether the search was cut, by the effort budget at a poll or by the clock; records nothing.</summary>
    public bool Stopped => EffortStopped || RemainingNs <= 0;

    /// <summary>A poll: whether the search must stop here, recording a stop by the effort budget.</summary>
    public bool Expired => EffortStops() || RemainingNs <= 0;

    /// <summary>
    /// Whether the effort budget stops the search at this poll, recording that it did. Only a
    /// caller about to do more work asks: asking is refusing it.
    /// </summary>
    public bool EffortStops()
    {
        if (!EffortExceeded)
        {
            return false;
        }
        EffortStopped = true;
        return true;
    }

    public Deadline Slice(long parts) => Share(1, parts);

    /// <summary>
    /// <paramref name="weight"/> / <paramref name="total"/> of what is left, never below the minimum
    /// slice; all of it when this is the last share. The product is formed in 128 bits. O(1).
    /// </summary>
    public Deadline Share(long weight, long total)
    {
        var remaining = RemainingNs;
        var limit = total <= weight
            ? remaining
            : Math.Max((long)Units.IntMath.FloorDiv((Int128)remaining * weight, total), Math.Min(remaining, MinimumSliceNs));
        return new Deadline(0, limit, clock, effortBudget, stats);
    }

    /// <summary>
    /// The <c>SearchNodesExpanded</c> at which the attached budget stops a search counting nodes on
    /// <paramref name="counted"/>, or null when counting there can never trip it: no budget, no node
    /// bound, or a budget that reads another <see cref="SearchStats"/>.
    /// </summary>
    public long? SearchNodeCeiling(SearchStats counted) =>
        effortBudget?.MaxSearchNodes is { } nodes && ReferenceEquals(stats, counted) ? nodes : null;

    /// <summary>
    /// The <c>PlacementsAttempted</c> and <c>CandidatesEvaluated</c> values of <paramref name="counted"/> at
    /// which the budget stops a search, null for a counter no limit reads. A scan compares a counter
    /// with its ceiling before each step, so the counter never passes its limit. O(1).
    /// </summary>
    public (long? Attempts, long? Candidates) PlacementCeilings(SearchStats counted) =>
        effortBudget is not null && ReferenceEquals(stats, counted)
            ? (effortBudget.MaxPlacementAttempts, effortBudget.MaxCandidatesEvaluated)
            : (null, null);

    /// <summary>
    /// Whether the budget leaves room for <paramref name="candidates"/>, <paramref name="placements"/>
    /// and <paramref name="nodes"/> more counted steps on <paramref name="counted"/>, so a solver that
    /// counts a run of steps at once never passes a limit; a query that records nothing. O(1).
    /// </summary>
    public bool EffortRoom(SearchStats counted, long candidates, long placements, long nodes) =>
        effortBudget is null || !ReferenceEquals(stats, counted)
        || ((effortBudget.MaxCandidatesEvaluated is not { } candidateLimit
             || counted.CandidatesEvaluated + candidates <= candidateLimit)
            && (effortBudget.MaxPlacementAttempts is not { } attemptLimit
                || counted.PlacementsAttempted + placements <= attemptLimit)
            && (effortBudget.MaxSearchNodes is not { } nodeLimit || counted.SearchNodesExpanded + nodes <= nodeLimit));

    /// <summary>Bind an effort budget to one start's own stats, keeping the same time bound.</summary>
    public Deadline WithEffort(EffortBudget? budget, SearchStats startStats) =>
        new(0, RemainingNs, clock, budget, startStats);

    public void Check()
    {
        if (Expired)
        {
            throw new TimeLimitReachedException();
        }
    }

    private static long MonotonicNs() =>
        (long)(Stopwatch.GetTimestamp() * (1_000_000_000.0 / Stopwatch.Frequency));
}
