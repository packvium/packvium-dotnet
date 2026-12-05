using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Packvium.Domain;

namespace Packvium.Packing;

/// <summary>One level of a nested pack: its name, the containers it offers, and its own configuration.</summary>
public sealed record PackingLevel(string Name, ImmutableArray<Container> Containers, PackingConfig? Config = null);

/// <summary>One result per level, in the order the levels were given.</summary>
public sealed record NestedPackingResult(ImmutableArray<PackingResult> Levels);

/// <summary>
/// Packs level by level: every container a level opens becomes an item, at its outer size and
/// gross weight, for the next. A level beam width K carries the K best chains from one level to
/// the next. A chain extends by packing its handoff against the level's whole container list and,
/// when K &gt; 1 and the level offers more than one, against each container alone. Chains rank by
/// their outermost result's score, then each earlier level's outward in, then generation order;
/// two chains handing up the same multiset of (container type, billed dimensions, gross weight)
/// keep only the better. A level with no complete candidate ends every chain, and the best
/// incomplete one is the answer. K = 1 is exactly the greedy chain. At most L * K * (T + 1) level
/// packs for L levels offering at most T containers each.
/// </summary>
public static class NestedPacker
{
    /// <summary>The greedy chain: one pack per level, stopping at the first that cannot place everything.</summary>
    public static NestedPackingResult Pack(IEnumerable<Item> items, IEnumerable<PackingLevel> levels) =>
        Pack(items, levels, 1);

    /// <summary>The <paramref name="levelBeamWidth"/> best chains carried level to level; refuses a width below one.</summary>
    public static NestedPackingResult Pack(IEnumerable<Item> items, IEnumerable<PackingLevel> levels, int levelBeamWidth)
    {
        if (levelBeamWidth < 1)
        {
            throw new ArgumentException("level_beam_width must be a positive integer");
        }
        List<ImmutableArray<PackingResult>> beam = [[]];
        List<ImmutableArray<Item>> handoffs = [[.. items]];
        foreach (var level in levels)
        {
            var ranked = RankedExtensions(level, beam, handoffs, levelBeamWidth);
            var complete = ranked.Where(chain => chain[^1].Complete).ToList();
            if (complete.Count == 0)
            {
                return new NestedPackingResult(ranked[0]);
            }
            beam = DistinctHandoffs(complete, levelBeamWidth);
            handoffs = [.. beam.Select(chain => chain[^1].Containers.Select(container => container.AsItem()).ToImmutableArray())];
        }
        return new NestedPackingResult(beam[0]);
    }

    /// <summary>Every extension of every chain, ranked; the sort is stable, so generation order is the final tie-break.</summary>
    private static List<ImmutableArray<PackingResult>> RankedExtensions(PackingLevel level,
        List<ImmutableArray<PackingResult>> beam, List<ImmutableArray<Item>> handoffs, int levelBeamWidth)
    {
        var packer = new Packer(level.Config ?? PackingConfig.Balanced());
        var extensions = beam.Zip(handoffs).SelectMany(pair =>
            Candidates(packer, pair.Second, level.Containers, levelBeamWidth).Select(result => pair.First.Add(result)));
        return [.. extensions.OrderBy(chain => chain, ChainOrder.Instance)];
    }

    private static List<PackingResult> Candidates(Packer packer, ImmutableArray<Item> items,
        ImmutableArray<Container> containers, int levelBeamWidth)
    {
        List<ImmutableArray<Container>> offers = [containers];
        if (levelBeamWidth > 1 && containers.Length > 1)
        {
            offers.AddRange(containers.Select(container => ImmutableArray.Create(container)));
        }
        return offers.Select(offer => packer.Pack(items, offer)).ToList();
    }

    private static List<ImmutableArray<PackingResult>> DistinctHandoffs(List<ImmutableArray<PackingResult>> ranked,
        int levelBeamWidth)
    {
        var kept = new List<ImmutableArray<PackingResult>>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var chain in ranked)
        {
            if (!seen.Add(HandoffKey(chain[^1])))
            {
                continue;
            }
            kept.Add(chain);
            if (kept.Count == levelBeamWidth)
            {
                break;
            }
        }
        return kept;
    }

    /// <summary>
    /// A multiset: instance numbers and emission order are not part of a packing's contract, so two
    /// engines must collapse the same chains. Each entry is length-prefixed, so the text is injective.
    /// </summary>
    private static string HandoffKey(PackingResult result) => string.Join(";", result.Containers
        .Select(container => (container.Container.Id, container.BilledDimensions, container.GrossWeight.Ticks))
        .Select(entry => string.Create(CultureInfo.InvariantCulture,
            $"{entry.Id.Length}:{entry.Id},{entry.BilledDimensions.Length.Ticks},{entry.BilledDimensions.Width.Ticks},{entry.BilledDimensions.Height.Ticks},{entry.Ticks}"))
        .Order(StringComparer.Ordinal));

    /// <summary>Chains compared by their scores from the outermost level inward, each score as a tuple.</summary>
    private sealed class ChainOrder : IComparer<ImmutableArray<PackingResult>>
    {
        public static ChainOrder Instance { get; } = new();

        public int Compare(ImmutableArray<PackingResult> left, ImmutableArray<PackingResult> right)
        {
            for (int l = left.Length - 1, r = right.Length - 1; l >= 0 && r >= 0; l--, r--)
            {
                var order = CompareScores(left[l].Score, right[r].Score);
                if (order != 0)
                {
                    return order;
                }
            }
            return left.Length.CompareTo(right.Length);
        }

        private static int CompareScores(ImmutableArray<long> left, ImmutableArray<long> right)
        {
            for (var index = 0; index < Math.Min(left.Length, right.Length); index++)
            {
                var order = left[index].CompareTo(right[index]);
                if (order != 0)
                {
                    return order;
                }
            }
            return left.Length.CompareTo(right.Length);
        }
    }
}
