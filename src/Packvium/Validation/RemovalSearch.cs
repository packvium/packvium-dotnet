using System.Collections.Generic;
using System.Linq;
using Packvium.Constraints;
using Packvium.Domain;

namespace Packvium.Validation;

/// <summary>
/// The lowest-index-first removal search behind <see cref="RouteSequence.SafeRemovalOrder"/> and
/// <see cref="RouteSequence.SafeRouteRemovalOrder"/>. It answers exactly what a rescan from the lowest
/// index after every removal would. A box the early-exit scan finds blocked is only marked; blocked a
/// second time it gets per-direction blocker counts that each removal lowers, so it is never tested
/// against the whole scene again. A box found removable is removed at once, so no state records it,
/// and a scene whose first box is usually removable never pays for counts at all.
///
/// <para>Worst case O(n^2 * d) for n boxes and d directions: each box is scanned once with early
/// exit, counted once in O(n * d), then costs O(d) per removal, where rescanning cost O(n^3 * d).</para>
/// </summary>
internal sealed class RemovalSearch
{
    private readonly IReadOnlyList<AxisAlignedBox> boxes;
    private readonly Dimensions container;
    private readonly IReadOnlyList<string> directions;

    /// <summary>How many present boxes still rest on each box.</summary>
    private readonly int[] restingOnTop;

    /// <summary>The boxes each box rests on, which lose a rider when it leaves.</summary>
    private readonly List<int>[] supporters;

    /// <summary>What is known of each box's way out: never tested, found blocked once, or counted.</summary>
    private readonly ExitState[] states;

    /// <summary>Each counted box's exits: the sweep toward one direction and the present boxes inside it.</summary>
    private readonly Exit[]?[] exits;

    public RemovalSearch(IReadOnlyList<AxisAlignedBox> boxes, Dimensions container, IReadOnlyList<string> directions)
    {
        this.boxes = boxes;
        this.container = container;
        this.directions = directions;
        Present = [.. Enumerable.Range(0, boxes.Count)];
        restingOnTop = new int[boxes.Count];
        supporters = new List<int>[boxes.Count];
        states = new ExitState[boxes.Count];
        exits = new Exit[]?[boxes.Count];
        for (var index = 0; index < boxes.Count; index++)
        {
            supporters[index] = [];
        }
        var contacts = new ContactGraph(boxes);
        for (var lower = 0; lower < boxes.Count; lower++)
        {
            foreach (var rider in contacts.Children(lower).Distinct())
            {
                restingOnTop[lower]++;
                supporters[rider].Add(lower);
            }
        }
    }

    private enum ExitState
    {
        Untested,
        Blocked,
        Counted,
    }

    /// <summary>The boxes not yet removed.</summary>
    public HashSet<int> Present { get; }

    /// <summary>The first of <paramref name="candidates"/>, in their order, that is present and removable now; -1 for none.</summary>
    public int NextRemovable(IEnumerable<int> candidates)
    {
        foreach (var index in candidates)
        {
            if (Present.Contains(index) && Removable(index))
            {
                return index;
            }
        }
        return -1;
    }

    /// <summary>Takes <paramref name="removed"/> out: every counted exit it stood in, and every box it rested on, is one lighter. O(n * d).</summary>
    public void Remove(int removed)
    {
        Present.Remove(removed);
        var box = boxes[removed];
        foreach (var counted in exits)
        {
            if (counted is null)
            {
                continue;
            }
            for (var direction = 0; direction < counted.Length; direction++)
            {
                if (counted[direction].Sweep.Intersects(box))
                {
                    counted[direction].Blockers--;
                }
            }
        }
        foreach (var lower in supporters[removed])
        {
            restingOnTop[lower]--;
        }
        supporters[removed].Clear();
    }

    private bool Removable(int index)
    {
        if (restingOnTop[index] != 0)
        {
            return false;
        }
        switch (states[index])
        {
            case ExitState.Untested:
                states[index] = ExitState.Blocked;
                return ClearDirection(index);
            case ExitState.Blocked:
                states[index] = ExitState.Counted;
                exits[index] = CountBlockers(index);
                break;
        }
        return exits[index]!.Any(exit => exit.Blockers == 0);
    }

    /// <summary>Whether some allowed sweep is clear of every other present box, stopping at the first blocker.</summary>
    private bool ClearDirection(int index) =>
        directions.Any(direction =>
        {
            var sweep = Directions.SweptVolume(boxes[index], container, direction);
            return !Present.Any(other => other != index && sweep.Intersects(boxes[other]));
        });

    private Exit[] CountBlockers(int index) =>
    [
        .. directions.Select(direction =>
        {
            var sweep = Directions.SweptVolume(boxes[index], container, direction);
            return new Exit(sweep, Present.Count(other => other != index && sweep.Intersects(boxes[other])));
        }),
    ];

    /// <summary>One direction's sweep and how many present boxes still stand in it.</summary>
    private struct Exit(Sweep sweep, int blockers)
    {
        public Sweep Sweep { get; } = sweep;

        public int Blockers { get; set; } = blockers;
    }
}
