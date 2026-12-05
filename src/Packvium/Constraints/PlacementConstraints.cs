using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Packvium.Domain;
using Packvium.Units;

namespace Packvium.Constraints;

/// <summary>Support ratios as exact integers: a float ratio is converted once and never compared as a float.</summary>
public static class SupportRatio
{
    public const long Scale = 1_000_000;

    public static long Scaled(double ratio) => (long)(ratio * Scale + 0.5);

    /// <summary>Exact <c>floor(baseArea * scaled / Scale)</c>.</summary>
    public static Int128 RequiredArea(Int128 baseArea, long scaled)
    {
        var whole = baseArea / Scale;
        var remainder = baseArea % Scale;
        return checked(whole * scaled + remainder * scaled / Scale);
    }

    /// <summary>Volume set aside for packing material, exact for a metre-scale container.</summary>
    public static Int128 ReservedVolume(Container container) =>
        RequiredArea(container.InnerDimensions.Volume, Scaled(container.VoidFillReserveRatio));

    public static Int128 UsableVolume(Container container) => container.InnerDimensions.Volume - ReservedVolume(container);
}

public sealed class FloorConstraint : IPlacementConstraint
{
    public ConstraintResult Evaluate(ConstraintContext context) =>
        context.Item.Item.MustBeOnFloor && context.Point.Z != 0
            ? ConstraintResult.Reject("must_be_on_floor")
            : ConstraintResult.Allow();
}

/// <summary>Refuses a container the item did not opt into; no tags means unconstrained.</summary>
public sealed class ContainerEligibilityConstraint : IPlacementConstraint
{
    public ConstraintResult Evaluate(ConstraintContext context)
    {
        var item = context.Item.Item;
        if (item.EligibleContainerTags.Count == 0 || item.EligibleContainerTags.Overlaps(context.Container.Tags))
        {
            return ConstraintResult.Allow();
        }
        return ConstraintResult.Reject("container_ineligible", context.Container.Id);
    }
}

public sealed class CompatibilityConstraint : IPlacementConstraint
{
    public ConstraintResult Evaluate(ConstraintContext context)
    {
        var item = context.Item.Item;
        if (item.Tags.Count == 0 && item.IncompatibleTags.Count == 0)
        {
            return ConstraintResult.Allow();
        }
        foreach (var other in context.Placements.Select(placement => placement.Instance.Item))
        {
            if (item.IncompatibleTags.Overlaps(other.Tags) || other.IncompatibleTags.Overlaps(item.Tags))
            {
                return ConstraintResult.Reject("incompatible_items", $"{item.Id} is incompatible with {other.Id}");
            }
        }
        return ConstraintResult.Allow();
    }
}

/// <summary>Caps how many items carrying a tag may share one container.</summary>
public sealed class TagCountConstraint : IPlacementConstraint
{
    public ConstraintResult Evaluate(ConstraintContext context)
    {
        var limits = context.Container.TagLimits;
        if (limits.IsEmpty)
        {
            return ConstraintResult.Allow();
        }
        var relevant = limits.Select(limit => limit.Key).Where(context.Item.Item.Tags.Contains)
            .Order(CodePointComparer.Instance);
        foreach (var tag in relevant)
        {
            var limit = limits.First(entry => entry.Key == tag).Value;
            var count = context.Placements.Count(placement => placement.Instance.Item.Tags.Contains(tag));
            if (count + 1 > limit)
            {
                return ConstraintResult.Reject("tag_count_exceeded", $"{tag}: limit {limit}, would be {count + 1}");
            }
        }
        return ConstraintResult.Allow();
    }
}

/// <summary>Minimum support ratio, ground-contact rules and, below half the base, the centre of gravity.</summary>
public sealed class SupportConstraint(double globalMinimum = 0.0) : IPlacementConstraint
{
    public double GlobalMinimum { get; } = globalMinimum;

    /// <summary>Whether this constraint can reject an above-floor placement of the item.</summary>
    public bool AppliesTo(ItemInstance item)
    {
        var rule = item.Item.GroundContactRule;
        return (rule is not null && rule != "free") || Math.Max(GlobalMinimum, item.Item.MinimumSupportRatio) > 0;
    }

    public ConstraintResult Evaluate(ConstraintContext context)
    {
        if (context.Point.Z == 0)
        {
            return OnFloor(context);
        }
        if (!AppliesTo(context.Item))
        {
            return ConstraintResult.Allow();
        }
        var candidate = context.EnvelopeBox;
        var support = DirectSupportView.For(context.Placements, context.Item, candidate);
        var supporters = support.Supporters.Select(entry => entry.Box).ToList();
        if (GroundContactFailure(context.Item.Item.GroundContactRule, candidate, supporters)
            is { } contact)
        {
            return contact;
        }
        return RatioAndCentroid(context, candidate, supporters, support.SupportingArea);
    }

    /// <summary>
    /// A floor is whole support unless it is a pallet deck: then the deck is the one supporter,
    /// judged by the same ratio and centre-of-gravity rule. The ground contact rules name
    /// supporting items, and the floor is none, so they do not apply.
    /// </summary>
    private ConstraintResult OnFloor(ConstraintContext context)
    {
        if (context.Container.Deck is not { } deck)
        {
            return ConstraintResult.Allow();
        }
        var candidate = context.EnvelopeBox;
        return RatioAndCentroid(context, candidate, [deck.AsBox()], PalletOverhang.DeckContactArea(deck, candidate));
    }

    private ConstraintResult RatioAndCentroid(ConstraintContext context, AxisAlignedBox candidate,
        List<AxisAlignedBox> supporters, Int128 supportingArea)
    {
        var required = Math.Max(GlobalMinimum, context.Item.Item.MinimumSupportRatio);
        if (required <= 0)
        {
            return ConstraintResult.Allow();
        }
        var baseArea = context.EnvelopeDimensions.BaseArea;
        if (supportingArea < SupportRatio.RequiredArea(baseArea, SupportRatio.Scaled(required)))
        {
            return ConstraintResult.Reject("insufficient_support",
                $"{supportingArea}/{baseArea} < {DecimalRendering.FormatFixed(required, 6)}");
        }
        // Above half the base the centroid cannot lie outside the contact hull: a footprint is
        // centrally symmetric, so the hull is only built when it can change the answer.
        if (supportingArea * 2 > baseArea)
        {
            return ConstraintResult.Allow();
        }
        var hull = SupportPolygon.ConvexHull(SupportPolygon.ContactHullPoints(candidate, supporters));
        if (!SupportPolygon.PointInHull(SupportPolygon.DoubledCentroid(candidate), hull))
        {
            return ConstraintResult.Reject("centre_of_gravity_unsupported",
                $"{supportingArea}/{baseArea} met but centroid outside the {hull.Count}-point support hull");
        }
        return ConstraintResult.Allow();
    }

    private static ConstraintResult? GroundContactFailure(string? rule, AxisAlignedBox candidate,
        List<AxisAlignedBox> supporters) => rule switch
    {
        "covered" when !TouchesCorners(candidate, supporters) => ConstraintResult.Reject("ground_contact_violation",
            $"covered: {supporters.Count} supporter(s), not all four corners touched"),
        "single" when supporters.Count != 1 => ConstraintResult.Reject("ground_contact_violation",
            $"single: rests on {supporters.Count} item(s)"),
        "multiple" when supporters.Count < 2 => ConstraintResult.Reject("ground_contact_violation",
            $"multiple: rests on {supporters.Count} item(s)"),
        _ => null,
    };

    /// <summary>
    /// Whether all four base corners rest on some supporter, which no ratio can express. Only
    /// positive-area supporters count: a neighbour touching a corner along an edge carries nothing.
    /// </summary>
    private static bool TouchesCorners(AxisAlignedBox candidate, List<AxisAlignedBox> supporters)
    {
        (long X, long Y)[] corners =
        [
            (candidate.Origin.X, candidate.Origin.Y), (candidate.X2, candidate.Origin.Y),
            (candidate.Origin.X, candidate.Y2), (candidate.X2, candidate.Y2),
        ];
        return corners.All(corner => supporters.Any(box =>
            box.Origin.X <= corner.X && corner.X <= box.X2 && box.Origin.Y <= corner.Y && corner.Y <= box.Y2));
    }
}

/// <summary>
/// Refuses a placement that would rest on something unable to carry it, checked against the
/// cumulative load of the whole stack. The support graph over the placed boxes is cached for
/// one placement list (compared by identity) and each candidate is appended to it.
/// </summary>
public sealed class TopLoadConstraint : IPlacementConstraint
{
    private ImmutableArray<Placement> cachedPlacements;
    private LoadSupportGraph? cachedBase;
    private ImmutableArray<LoadUnit> cachedUnits = [];
    private long hint = 1;

    public ConstraintResult Evaluate(ConstraintContext context)
    {
        if (!context.StackSensitive)
        {
            return ConstraintResult.Allow();
        }
        var candidate = context.EnvelopeBox;
        var unit = LoadUnit.Candidate(candidate, context.Item, context.Dimensions);
        var footprint = Math.Max(candidate.X2 - candidate.Origin.X, candidate.Y2 - candidate.Origin.Y);
        var (baseGraph, baseUnits) = BaseFor(context.Placements, footprint);
        var units = baseUnits.Add(unit);
        var graph = baseGraph.WithUnit(unit, hint);
        if (LoadPropagation.NonStackableFailure(context.Placements, context.Item, graph, units.Length - 1) is { } failure)
        {
            return failure;
        }
        var density = context.Container.MaxStackDensity?.Ticks;
        var overload = LoadPropagation.Overloaded(units, graph) ?? LoadPropagation.Crushed(units, graph)
            ?? LoadPropagation.StackLimitExceeded(units, graph)
            ?? LoadPropagation.StackDensityExceeded(units, density, graph);
        return overload is { } reason ? ConstraintResult.Reject(reason) : ConstraintResult.Allow();
    }

    /// <summary>The graph over the placements alone, rebuilt only when a wider candidate needs a coarser cell.</summary>
    private (LoadSupportGraph, ImmutableArray<LoadUnit>) BaseFor(ImmutableArray<Placement> placements, long footprint)
    {
        var same = !cachedPlacements.IsDefault && cachedPlacements == placements;
        if (same && footprint <= hint && cachedBase is not null)
        {
            return (cachedBase, cachedUnits);
        }
        hint = Math.Max(same ? hint : 1, footprint);
        cachedUnits = LoadUnit.From(placements);
        cachedPlacements = placements;
        cachedBase = new LoadSupportGraph(cachedUnits, hint);
        return (cachedBase, cachedUnits);
    }
}

/// <summary>Refuses burying an item due at an earlier stop; a no-op unless some item declares a stop.</summary>
public sealed class RouteOrderConstraint : IPlacementConstraint
{
    public ConstraintResult Evaluate(ConstraintContext context)
    {
        if (!context.RouteSensitive)
        {
            return ConstraintResult.Allow();
        }
        var units = LoadUnit.From(context.Placements, LoadUnit.Hypothetical(context.EnvelopeBox, context.Item));
        var stops = context.Placements.Select(placement => Stops.Of(placement.Instance.Item))
            .Append(Stops.Of(context.Item.Item)).ToList();
        return LoadPropagation.RouteOrderViolated(units, stops) is { } failure
            ? ConstraintResult.Reject(failure)
            : ConstraintResult.Allow();
    }
}

/// <summary>Refuses a placement that would push either axle of a two-axle container over its limit.</summary>
public sealed class AxleLoadConstraint : IPlacementConstraint
{
    /// <summary>The placed scene's sums, kept for the scene they were taken from; per-search state.</summary>
    private sealed record Base(ImmutableArray<Placement> Placements, Container Container, Int128 Total,
        Int128 DoubledWeightedX);

    private Base? scene;

    /// <summary>
    /// O(1) per candidate: the placed scene's gross weight and moment are summed once per scene,
    /// O(m) for m placements, and each candidate adds itself; re-summing every placement for every
    /// candidate made the check O(m) per candidate.
    /// </summary>
    public ConstraintResult Evaluate(ConstraintContext context)
    {
        if (context.Container.Axles is not { } axles)
        {
            return ConstraintResult.Allow();
        }
        var placed = BaseFor(context.Placements, context.Container);
        var moments = AxleLoad.Plus((placed.Total, placed.DoubledWeightedX), context.EnvelopeBox,
            context.Item.Weight.Ticks);
        return AxleLoad.Exceeded(axles, moments.Total, moments.DoubledWeightedX) is { } failure
            ? ConstraintResult.Reject(failure)
            : ConstraintResult.Allow();
    }

    private Base BaseFor(ImmutableArray<Placement> placements, Container container)
    {
        if (scene is { } known && known.Placements == placements && ReferenceEquals(known.Container, container))
        {
            return known;
        }
        var (total, doubledWeightedX) = AxleLoad.PlacementMoments(placements, container.TareWeight.Ticks,
            container.InnerDimensions.Length.Ticks);
        scene = new Base(placements, container, total, doubledWeightedX);
        return scene;
    }
}
