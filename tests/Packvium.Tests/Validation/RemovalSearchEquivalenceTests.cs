using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Text;
using Packvium.Constraints;
using Packvium.Domain;
using Packvium.Serialization;
using Packvium.Validation;
using Packvium.Validation.ResultChecks;
using Xunit;

namespace Packvium.Tests.Validation;

/// <summary>
/// The counted removal searches answer exactly what the rescanning ones they replaced answered: the
/// engine's safe removal and route removal orders, and the validator's route check, each against a
/// copy of the search it replaced, on generated scenes. The corpus reaches these paths thinly, so the
/// scenes are built to reach every branch: boxes resting on others, boxes blocked when first tested
/// and freed later, scenes no order empties, several stops beside boxes with none, and every set of
/// exit directions. Orders, exception types, messages and stuck sets, and the validator's issues, are
/// compared.
/// </summary>
public sealed class RemovalSearchEquivalenceTests
{
    private const long Unit = 1000;

    private const int Scenes = 160;

    private static readonly Dimensions Container = Dimensions.OfTicks(6 * Unit, 6 * Unit, 6 * Unit);

    private static readonly string[] AllDirections = ["+x", "-x", "+y", "-y", "+z", "-z"];

    /// <summary>Every subset of the six directions, the empty one included, in the vocabulary's order.</summary>
    private static readonly List<string[]> DirectionSets =
    [
        .. Enumerable.Range(0, 64).Select(mask => AllDirections.Where((_, bit) => (mask & (1 << bit)) != 0).ToArray()),
    ];

    [Fact]
    public void TheEngineSearchesAnswerAsTheRescanningOnesDid()
    {
        var coverage = new Coverage();
        foreach (var (boxes, stops) in GeneratedScenes())
        {
            var contacts = new ContactGraph(boxes);
            coverage.Riders += Enumerable.Range(0, boxes.Count).Count(index => contacts.Children(index).Length > 0);
            coverage.MultiStop += stops.Where(stop => stop is not null).Distinct().Count() > 1 && stops.Contains(null) ? 1 : 0;
            foreach (var directions in DirectionSets)
            {
                var expected = Outcome(() => LegacyRemoval.SafeRemovalOrder(boxes, Container, directions, coverage));
                var actual = Outcome(() => RouteSequence.SafeRemovalOrder(boxes, Container, directions));
                Assert.Equal(expected, actual);
                coverage.Stuck += expected.StartsWith("SequenceException", StringComparison.Ordinal) ? 1 : 0;
                var expectedRoute = Outcome(() => LegacyRemoval.SafeRouteRemovalOrder(boxes, stops, Container, directions));
                var actualRoute = Outcome(() => RouteSequence.SafeRouteRemovalOrder(boxes, stops, Container, directions));
                Assert.Equal(expectedRoute, actualRoute);
                coverage.RouteStuck += expectedRoute.StartsWith("RouteSequenceException", StringComparison.Ordinal) ? 1 : 0;
                coverage.Orders++;
            }
        }
        Assert.True(coverage.Riders > 0, "no generated box carries another");
        Assert.True(coverage.MultiStop > 0, "no generated scene has several stops beside a box with none");
        Assert.True(coverage.Stuck > 0, "no generated scene is stuck");
        Assert.True(coverage.RouteStuck > 0, "no generated route is stuck");
        Assert.True(coverage.FreedAfterBlocked > 0, "no box was blocked when first tested and removed later");
        Assert.True(coverage.Orders > 1000, "too few searches compared");
    }

    [Fact]
    public void TheValidatorRouteCheckAnswersAsTheRescanningOneDid()
    {
        var violations = 0;
        var clean = 0;
        foreach (var (boxes, stops) in GeneratedScenes())
        {
            var entries = Entries(boxes, stops);
            var graph = SupportGraph.Build(entries);
            var packed = JsonReader.Parse("{\"id\": \"crate#1\"}");
            ImmutableArray<BigInteger> inner = [6 * Unit, 6 * Unit, 6 * Unit];
            foreach (var directions in DirectionSets)
            {
                var doors = directions.ToImmutableArray();
                var expected = new List<ResultIssue>();
                LegacyUnloading.Check(packed, entries, graph, inner, doors, expected);
                var actual = new List<ResultIssue>();
                Unloading.Check(packed, entries, graph, inner, doors, actual);
                Assert.Equal(expected, actual);
                violations += expected.Count > 0 ? 1 : 0;
                clean += expected.Count == 0 && stops.Any(stop => stop is not null) ? 1 : 0;
            }
        }
        Assert.True(violations > 0, "no generated route violates the order");
        Assert.True(clean > 0, "no generated route unloads cleanly");
    }

    private static string Outcome(Func<List<int>> search)
    {
        try
        {
            return "order " + string.Join(",", search());
        }
        catch (SequenceException error)
        {
            return $"SequenceException {error.Message} [{string.Join(",", error.Stuck)}]";
        }
        catch (RouteSequenceException error)
        {
            return $"RouteSequenceException {error.Stop} {error.Message} [{string.Join(",", error.Stuck)}]";
        }
        catch (SequenceReplayException error)
        {
            return $"SequenceReplayException {error.Message}";
        }
    }

    /// <summary>
    /// Scenes of up to fourteen boxes on a six-unit grid: each box dropped onto what is below it or
    /// left floating, so some carry riders and some float, with stops drawn from none and three
    /// values. A fixed seed and a generator of this test's own, so the scenes never change.
    /// </summary>
    private static IEnumerable<(List<AxisAlignedBox> Boxes, List<long?> Stops)> GeneratedScenes()
    {
        var random = new SplitMix(20261207);
        for (var scene = 0; scene < Scenes; scene++)
        {
            var boxes = new List<AxisAlignedBox>();
            var target = 2 + random.Next(13);
            for (var attempt = 0; attempt < 60 && boxes.Count < target; attempt++)
            {
                var (length, width, height) = (1 + random.Next(3), 1 + random.Next(3), 1 + random.Next(3));
                var (x, y) = (random.Next(7 - length), random.Next(7 - width));
                var floating = random.Next(5) == 0;
                var z = floating ? random.Next(7 - height) : RestingHeight(boxes, x, y, length, width);
                if (z + height > 6)
                {
                    continue;
                }
                var box = new AxisAlignedBox(new Point(x * Unit, y * Unit, z * Unit),
                    Dimensions.OfTicks(length * Unit, width * Unit, height * Unit));
                if (boxes.All(other => !box.Intersects(other)))
                {
                    boxes.Add(box);
                }
            }
            var stops = boxes.Select(_ => random.Next(4) switch { 0 => (long?)null, var stop => stop }).ToList();
            yield return (boxes, stops);
        }
    }

    private static long RestingHeight(List<AxisAlignedBox> boxes, long x, long y, long length, long width) =>
        boxes.Where(other => other.Origin.X < (x + length) * Unit && x * Unit < other.X2
                             && other.Origin.Y < (y + width) * Unit && y * Unit < other.Y2)
            .Select(other => other.Z2 / Unit).DefaultIfEmpty(0).Max();

    /// <summary>The validator's entries for the same boxes, each its own item type with its stop.</summary>
    private static ImmutableArray<Entry> Entries(List<AxisAlignedBox> boxes, List<long?> stops)
    {
        var items = new StringBuilder("{\"items\": [");
        for (var index = 0; index < boxes.Count; index++)
        {
            var stop = stops[index] is { } value ? value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "null";
            items.Append(index == 0 ? string.Empty : ", ")
                .Append(FormattableString.Invariant($"{{\"id\": \"b{index}\", \"dimensions\": {{\"length\": 1, \"width\": 1, \"height\": 1}}, \"stop_index\": {stop}}}"));
        }
        var specs = RequestSpecs.Items(JsonReader.Parse(items.Append("]}").ToString()), "mm");
        return
        [
            .. specs.Entries.Select((spec, index) => new Entry(spec.Key,
                new Cuboid(boxes[index].Origin.X, boxes[index].Origin.Y, boxes[index].Origin.Z, boxes[index].Dimensions.Length.Ticks,
                    boxes[index].Dimensions.Width.Ticks, boxes[index].Dimensions.Height.Ticks),
                JsonNull.Instance, spec.Value)),
        ];
    }

    private sealed class Coverage
    {
        public int Riders { get; set; }

        public int MultiStop { get; set; }

        public int Stuck { get; set; }

        public int RouteStuck { get; set; }

        public int FreedAfterBlocked { get; set; }

        public int Orders { get; set; }
    }

    /// <summary>SplitMix64: a generator whose sequence no runtime release can change.</summary>
    private sealed class SplitMix(ulong state)
    {
        public int Next(int bound)
        {
            state += 0x9E3779B97F4A7C15UL;
            var mixed = state;
            mixed = (mixed ^ (mixed >> 30)) * 0xBF58476D1CE4E5B9UL;
            mixed = (mixed ^ (mixed >> 27)) * 0x94D049BB133111EBUL;
            mixed ^= mixed >> 31;
            return (int)(mixed % (ulong)bound);
        }
    }

    /// <summary>The engine's removal searches as they were before the counted search: a rescan from index 0 after every removal.</summary>
    private static class LegacyRemoval
    {
        public static List<int> SafeRemovalOrder(List<AxisAlignedBox> boxes, Dimensions container,
            IReadOnlyList<string> directions, Coverage coverage)
        {
            var dependsOn = Children(boxes);
            var present = Enumerable.Range(0, boxes.Count).ToHashSet();
            var directionBlocked = new HashSet<int>();
            var order = new List<int>();
            while (present.Count > 0)
            {
                var chosen = -1;
                for (var index = 0; index < boxes.Count && chosen < 0; index++)
                {
                    if (!present.Contains(index) || dependsOn[index].Overlaps(present))
                    {
                        continue;
                    }
                    if (ClearDirection(index, boxes, present, container, directions))
                    {
                        chosen = index;
                    }
                    else
                    {
                        directionBlocked.Add(index);
                    }
                }
                if (chosen < 0)
                {
                    throw new SequenceException([.. present]);
                }
                coverage.FreedAfterBlocked += directionBlocked.Contains(chosen) ? 1 : 0;
                order.Add(chosen);
                present.Remove(chosen);
            }
            RouteSequence.ReplayRemovalOrder(boxes, container, order, directions);
            return order;
        }

        public static List<int> SafeRouteRemovalOrder(List<AxisAlignedBox> boxes, List<long?> stops,
            Dimensions container, IReadOnlyList<string> directions)
        {
            var dependsOn = Children(boxes);
            var remaining = Enumerable.Range(0, boxes.Count).ToHashSet();
            var order = new List<int>();
            foreach (var stop in stops.Where(stop => stop is not null).Select(stop => stop!.Value).Distinct().Order())
            {
                var due = remaining.Where(index => stops[index] == stop).ToHashSet();
                while (due.Count > 0)
                {
                    var chosen = Enumerable.Range(0, boxes.Count).FirstOrDefault(index => due.Contains(index)
                        && !dependsOn[index].Overlaps(remaining) && ClearDirection(index, boxes, remaining, container, directions), -1);
                    if (chosen < 0)
                    {
                        throw new RouteSequenceException(stop, [.. due]);
                    }
                    order.Add(chosen);
                    remaining.Remove(chosen);
                    due.Remove(chosen);
                }
            }
            return order;
        }

        private static List<HashSet<int>> Children(List<AxisAlignedBox> boxes)
        {
            var contacts = new ContactGraph(boxes);
            return [.. Enumerable.Range(0, boxes.Count).Select(index => contacts.Children(index).ToHashSet())];
        }

        private static bool ClearDirection(int index, List<AxisAlignedBox> boxes, HashSet<int> present,
            Dimensions container, IReadOnlyList<string> directions) =>
            directions.Any(direction =>
            {
                var sweep = Directions.SweptVolume(boxes[index], container, direction);
                return !present.Any(other => other != index && sweep.Intersects(boxes[other]));
            });
    }

    /// <summary>The validator's route check as it was before the counted exits: every due item re-tested against every present one.</summary>
    private static class LegacyUnloading
    {
        public static void Check(JsonValue packed, ImmutableArray<Entry> entries, SupportGraph graph, ImmutableArray<BigInteger> container,
            ImmutableArray<string> doors, List<ResultIssue> issues)
        {
            var stops = new Dictionary<int, JsonValue>();
            for (var index = 0; index < entries.Length; index++)
            {
                if (entries[index].Spec is { StopIndex: not JsonNull } spec)
                {
                    stops[index] = spec.StopIndex;
                }
            }
            if (stops.Count == 0)
            {
                return;
            }
            var directions = doors.IsEmpty ? RequestSpecs.ExitDirections : doors;
            var present = new HashSet<int>(Enumerable.Range(0, entries.Length));
            var idOrder = Comparer<JsonValue>.Create(Json.Compare);
            foreach (var stop in DistinctStops(stops))
            {
                var due = stops.Where(pair => Json.PyEquals(pair.Value, stop) && present.Contains(pair.Key)).Select(pair => pair.Key).ToHashSet();
                while (due.Count > 0)
                {
                    var removable = due
                        .Where(item => !graph.DirectAbove[item].Overlaps(present) && HasClearExit(item, entries, present, container, directions))
                        .ToList();
                    if (removable.Count == 0)
                    {
                        var names = Json.Sorted(due.OrderBy(item => item).Select(item => entries[item].Id));
                        issues.Add(Issues.Of("unloading_order_violation",
                            $"{Extents.PackedId(packed)}: stop {PyFormat.Str(stop)} cannot fully unload {PyFormat.ListOf(names.Select(PyFormat.Repr))} before the route moves on"));
                        return;
                    }
                    var chosen = removable.MinBy(item => entries[item].Id, idOrder);
                    present.Remove(chosen);
                    due.Remove(chosen);
                }
            }
        }

        private static ImmutableArray<JsonValue> DistinctStops(Dictionary<int, JsonValue> stops)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            return Json.Sorted(stops.OrderBy(pair => pair.Key).Select(pair => pair.Value).Where(stop => seen.Add(Json.HashKey(stop))));
        }

        private static bool HasClearExit(int item, ImmutableArray<Entry> entries, HashSet<int> present, ImmutableArray<BigInteger> container,
            ImmutableArray<string> directions) =>
            directions.Any(direction =>
            {
                var region = SweptRegion(entries[item].Envelope, container, direction);
                return !present.Any(other => other != item && region.Intersects(entries[other].Envelope));
            });

        private static Cuboid SweptRegion(Cuboid envelope, ImmutableArray<BigInteger> container, string direction)
        {
            var (x1, y1, z1, x2, y2, z2) = (envelope.X, envelope.Y, envelope.Z, envelope.X2, envelope.Y2, envelope.Z2);
            switch (direction)
            {
                case "+x":
                    (x1, x2) = (x2, container[0]);
                    break;
                case "-x":
                    (x1, x2) = (BigInteger.Zero, x1);
                    break;
                case "+y":
                    (y1, y2) = (y2, container[1]);
                    break;
                case "-y":
                    (y1, y2) = (BigInteger.Zero, y1);
                    break;
                case "+z":
                    (z1, z2) = (z2, container[2]);
                    break;
                default:
                    (z1, z2) = (BigInteger.Zero, z1);
                    break;
            }
            return new Cuboid(x1, y1, z1, x2 - x1, y2 - y1, z2 - z1);
        }
    }
}
