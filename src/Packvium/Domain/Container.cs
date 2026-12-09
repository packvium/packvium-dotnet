using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Packvium.Units;

namespace Packvium.Domain;

/// <summary>One offered container type.</summary>
public sealed class Container
{
    private static readonly IReadOnlyDictionary<string, object?> NoMetadata =
        FrozenDictionary<string, object?>.Empty;

    public Container(
        string id,
        Dimensions innerDimensions,
        Dimensions? outerDimensions = null,
        Weight tareWeight = default,
        Weight? maxPayload = null,
        long costMinor = 0,
        RateTable? rateTable = null,
        int? quantity = null,
        IEnumerable<Obstacle>? obstacles = null,
        IEnumerable<string>? tags = null,
        long? maxItems = null,
        double voidFillReserveRatio = 0.0,
        IEnumerable<KeyValuePair<string, long>>? tagLimits = null,
        IReadOnlyDictionary<string, object?>? metadata = null,
        Weight? maxStackDensity = null,
        (Axle Front, Axle Rear)? axles = null,
        IEnumerable<string>? accessDirections = null,
        string? deformableBoundary = null,
        MadeToMeasure? madeToMeasure = null,
        OverhangLimit? palletOverhangLimit = null,
        Length? sideGussetDepth = null,
        Length? bottomGussetDepth = null,
        string bagOrientation = FlatBag.Flat)
        : this(id, innerDimensions, outerDimensions, tareWeight, maxPayload, costMinor, rateTable, quantity, obstacles,
            tags, maxItems, voidFillReserveRatio, tagLimits, metadata, maxStackDensity, axles, accessDirections, [],
            deformableBoundary, madeToMeasure, palletOverhangLimit, null, sideGussetDepth, bottomGussetDepth,
            bagOrientation, uprightFrame: false)
    {
    }

    /// <summary>The 1.10 signature: no bottom gusset, lying flat.</summary>
    public Container(
        string id,
        Dimensions innerDimensions,
        Dimensions? outerDimensions,
        Weight tareWeight,
        Weight? maxPayload,
        long costMinor,
        RateTable? rateTable,
        int? quantity,
        IEnumerable<Obstacle>? obstacles,
        IEnumerable<string>? tags,
        long? maxItems,
        double voidFillReserveRatio,
        IEnumerable<KeyValuePair<string, long>>? tagLimits,
        IReadOnlyDictionary<string, object?>? metadata,
        Weight? maxStackDensity,
        (Axle Front, Axle Rear)? axles,
        IEnumerable<string>? accessDirections,
        string? deformableBoundary,
        MadeToMeasure? madeToMeasure,
        OverhangLimit? palletOverhangLimit,
        Length? sideGussetDepth)
        : this(id, innerDimensions, outerDimensions, tareWeight, maxPayload, costMinor, rateTable, quantity, obstacles,
            tags, maxItems, voidFillReserveRatio, tagLimits, metadata, maxStackDensity, axles, accessDirections, [],
            deformableBoundary, madeToMeasure, palletOverhangLimit, null, sideGussetDepth, null, FlatBag.Flat,
            uprightFrame: false)
    {
    }

    /// <summary>The 1.9 signature: no pallet overhang limit and no side gussets.</summary>
    public Container(
        string id,
        Dimensions innerDimensions,
        Dimensions? outerDimensions,
        Weight tareWeight,
        Weight? maxPayload,
        long costMinor,
        RateTable? rateTable,
        int? quantity,
        IEnumerable<Obstacle>? obstacles,
        IEnumerable<string>? tags,
        long? maxItems,
        double voidFillReserveRatio,
        IEnumerable<KeyValuePair<string, long>>? tagLimits,
        IReadOnlyDictionary<string, object?>? metadata,
        Weight? maxStackDensity,
        (Axle Front, Axle Rear)? axles,
        IEnumerable<string>? accessDirections,
        string? deformableBoundary,
        MadeToMeasure? madeToMeasure)
        : this(id, innerDimensions, outerDimensions, tareWeight, maxPayload, costMinor, rateTable, quantity, obstacles,
            tags, maxItems, voidFillReserveRatio, tagLimits, metadata, maxStackDensity, axles, accessDirections, [],
            deformableBoundary, madeToMeasure, null, null, null, null, FlatBag.Flat, uprightFrame: false)
    {
    }

    private Container(
        string id,
        Dimensions innerDimensions,
        Dimensions? outerDimensions,
        Weight tareWeight,
        Weight? maxPayload,
        long costMinor,
        RateTable? rateTable,
        long? quantity,
        IEnumerable<Obstacle>? obstacles,
        IEnumerable<string>? tags,
        long? maxItems,
        double voidFillReserveRatio,
        IEnumerable<KeyValuePair<string, long>>? tagLimits,
        IReadOnlyDictionary<string, object?>? metadata,
        Weight? maxStackDensity,
        (Axle Front, Axle Rear)? axles,
        IEnumerable<string>? accessDirections,
        ImmutableArray<Placement> preloaded,
        string? deformableBoundary,
        MadeToMeasure? madeToMeasure,
        OverhangLimit? palletOverhangLimit,
        Deck? deck,
        Length? sideGussetDepth,
        Length? bottomGussetDepth,
        string bagOrientation,
        bool uprightFrame)
    {
        Id = id;
        InnerDimensions = innerDimensions;
        OuterDimensions = outerDimensions;
        TareWeight = tareWeight;
        MaxPayload = maxPayload;
        CostMinor = costMinor;
        RateTable = rateTable;
        ExactQuantity = quantity;
        Quantity = quantity is { } limit ? (int)Math.Min(limit, int.MaxValue) : null;
        Obstacles = obstacles?.ToImmutableArray() ?? [];
        MaxItems = maxItems;
        VoidFillReserveRatio = voidFillReserveRatio;
        TagLimits = tagLimits?.ToImmutableArray() ?? [];
        Metadata = metadata ?? NoMetadata;
        MaxStackDensity = maxStackDensity;
        Axles = axles;
        DeformableBoundary = deformableBoundary;
        MadeToMeasure = madeToMeasure;
        PalletOverhangLimit = palletOverhangLimit;
        Deck = deck;
        SideGussetDepth = sideGussetDepth;
        BottomGussetDepth = bottomGussetDepth;
        BagOrientation = bagOrientation;
        UprightFrame = uprightFrame;
        var doors = (accessDirections ?? []).ToList();
        Validate(doors);
        // Canonical order rather than as given: two callers naming the same doors in a
        // different order must search identically.
        AccessDirections = [.. Directions.All.Where(doors.Contains)];
        Tags = (tags ?? []).ToFrozenSet(StringComparer.Ordinal);
        Preloaded = preloaded;
    }

    public string Id { get; }

    public Dimensions InnerDimensions { get; }

    public Dimensions? OuterDimensions { get; }

    public Weight TareWeight { get; }

    public Weight? MaxPayload { get; }

    public long CostMinor { get; }

    public RateTable? RateTable { get; }

    /// <summary>How many of this container may be opened; null means unlimited.</summary>
    public int? Quantity { get; }

    /// <summary>
    /// The quantity as the request states it, which a JSON request may put past
    /// <see cref="int.MaxValue"/>: <see cref="Quantity"/> holds it there, since no packing opens more
    /// containers than it has item instances, while the admission ceilings and the objective bound
    /// read the stated figure.
    /// </summary>
    internal long? ExactQuantity { get; }

    public ImmutableArray<Obstacle> Obstacles { get; }

    public FrozenSet<string> Tags { get; }

    public long? MaxItems { get; }

    public double VoidFillReserveRatio { get; }

    /// <summary>Per-tag item ceilings, in the order the request declared them.</summary>
    public ImmutableArray<KeyValuePair<string, long>> TagLimits { get; }

    /// <summary>Opaque caller data: accepted, never interpreted, never echoed into a result.</summary>
    public IReadOnlyDictionary<string, object?> Metadata { get; }

    /// <summary>Weight per square metre of base area -- floor loading, not a total.</summary>
    public Weight? MaxStackDensity { get; }

    /// <summary>Front and rear axle, the front nearer the container's own x origin.</summary>
    public (Axle Front, Axle Rear)? Axles { get; }

    /// <summary>
    /// Walls this container can be unloaded through, in canonical order. Empty leaves the
    /// horizontal half of route order unenforced -- it does not mean sealed, and it is not
    /// read as all six, which would change answers for every caller who never set it.
    /// </summary>
    public ImmutableArray<string> AccessDirections { get; }

    /// <summary>
    /// Items already in this one container instance before search starts. Set only by the
    /// orchestrator, on the instance a request's fixed placements name, so every solver's
    /// <c>ContainerState</c> starts from them without knowing they exist; a packed result
    /// carries the container with this emptied again.
    /// </summary>
    public ImmutableArray<Placement> Preloaded { get; }

    /// <summary>
    /// <c>"flat_bag"</c> makes this a flexible bag whose package conforms to its contents;
    /// null is a rigid container.
    /// </summary>
    public string? DeformableBoundary { get; }

    /// <summary>
    /// Cut to measure by an on-demand box machine whose largest box is <see cref="InnerDimensions"/>.
    /// A packed result carries the fabricated box instead.
    /// </summary>
    public MadeToMeasure? MadeToMeasure { get; }

    /// <summary>How far a load may pass this pallet deck's edges; null forbids nothing and is no pallet.</summary>
    public OverhangLimit? PalletOverhangLimit { get; }

    /// <summary>
    /// The deck inside a solving frame. Set only by <see cref="SolvingFrame"/>, which widens the inner
    /// dimensions to the frame and drops the limit, so a frame is never widened twice.
    /// </summary>
    public Deck? Deck { get; }

    /// <summary>A <c>"gusseted_bag"</c>'s side gusset depth G: its width girth is W + G.</summary>
    public Length? SideGussetDepth { get; }

    /// <summary>The side gusset depth in ticks; 0 for a flat bag and every rigid container.</summary>
    public long SideGussetTicks => SideGussetDepth?.Ticks ?? 0;

    /// <summary>A <c>"gusseted_bag"</c>'s bottom gusset depth K: its length girth is 2L + K.</summary>
    public Length? BottomGussetDepth { get; }

    /// <summary>The bottom gusset depth in ticks; 0 where none is declared.</summary>
    public long BottomGussetTicks => BottomGussetDepth?.Ticks ?? 0;

    /// <summary><c>"flat"</c> or <c>"standing"</c>: a gusseted bag with a bottom gusset may stand on it.</summary>
    public string BagOrientation { get; }

    /// <summary>
    /// Set only by <see cref="SolvingFrame"/>: <see cref="InnerDimensions"/> is a standing bag's
    /// W x H x L frame, and <see cref="DeclaredInner"/> turns it back. A frame is never turned twice.
    /// </summary>
    public bool UprightFrame { get; }

    public bool IsFlatBag => DeformableBoundary is not null;

    /// <summary>A bag's two loops in the frame it is packed in; null for a rigid container. O(1).</summary>
    public Girth? Girth
    {
        get
        {
            if (DeformableBoundary is null)
            {
                return null;
            }
            var declared = DeclaredInner;
            return FlatBag.GirthFor(declared.Length.Ticks, declared.Width.Ticks, SideGussetTicks, BottomGussetTicks,
                UprightFrame);
        }
    }

    /// <summary>
    /// The inner size the caller declared: a solving frame's deck, a standing bag's frame turned back
    /// to L x W x H, else <see cref="InnerDimensions"/>.
    /// </summary>
    public Dimensions DeclaredInner => UprightFrame
        ? new Dimensions(InnerDimensions.Height, InnerDimensions.Length, InnerDimensions.Width)
        : Deck is { } deck
            ? Dimensions.OfTicks(deck.Length, deck.Width, InnerDimensions.Height.Ticks)
            : InnerDimensions;

    /// <summary>
    /// The container every solver packs: a standing bag turned to its W x H x L frame, a pallet with
    /// a limit widened to the frame carrying its deck, else itself. A frame is marked as one, so a
    /// second call returns it unchanged. O(1).
    /// </summary>
    public Container SolvingFrame()
    {
        if (BagOrientation == FlatBag.Standing && !UprightFrame)
        {
            return new Container(Id, FlatBag.StandingDimensions(InnerDimensions), OuterDimensions, TareWeight, MaxPayload,
                CostMinor, RateTable, ExactQuantity, Obstacles, Tags, MaxItems, VoidFillReserveRatio, TagLimits, Metadata,
                MaxStackDensity, Axles, AccessDirections, Preloaded, DeformableBoundary, MadeToMeasure,
                PalletOverhangLimit, Deck, SideGussetDepth, BottomGussetDepth, BagOrientation, uprightFrame: true);
        }
        if (PalletOverhangLimit is not { } limit)
        {
            return this;
        }
        var (overhangX, overhangY) = (limit.Length.Ticks, limit.Width.Ticks);
        var frame = Dimensions.OfTicks(InnerDimensions.Length.Ticks + 2 * overhangX,
            InnerDimensions.Width.Ticks + 2 * overhangY, InnerDimensions.Height.Ticks);
        return WithDeck(frame, new Deck(overhangX, overhangY, InnerDimensions.Length.Ticks, InnerDimensions.Width.Ticks));
    }

    /// <summary>This container with <paramref name="quantity"/> as the stated quantity, past <see cref="int.MaxValue"/> too.</summary>
    internal Container WithExactQuantity(long? quantity) =>
        new(Id, InnerDimensions, OuterDimensions, TareWeight, MaxPayload, CostMinor, RateTable, quantity, Obstacles, Tags,
            MaxItems, VoidFillReserveRatio, TagLimits, Metadata, MaxStackDensity, Axles, AccessDirections, Preloaded,
            DeformableBoundary, MadeToMeasure, PalletOverhangLimit, Deck, SideGussetDepth, BottomGussetDepth, BagOrientation,
            UprightFrame);

    /// <summary>This container at <paramref name="inner"/> with <paramref name="deck"/> and no overhang limit.</summary>
    internal Container WithDeck(Dimensions inner, Deck? deck) =>
        new(Id, inner, OuterDimensions, TareWeight, MaxPayload, CostMinor, RateTable, ExactQuantity, Obstacles, Tags,
            MaxItems, VoidFillReserveRatio, TagLimits, Metadata, MaxStackDensity, Axles, AccessDirections, Preloaded,
            DeformableBoundary, MadeToMeasure, null, deck, SideGussetDepth, BottomGussetDepth, BagOrientation, UprightFrame);

    /// <summary>This container holding <paramref name="placements"/> before search, or the plain container for none.</summary>
    public Container WithPreloaded(ImmutableArray<Placement> placements) =>
        Copy(InnerDimensions, OuterDimensions, CostMinor, TareWeight, placements);

    /// <summary>The declared container solved inside <paramref name="rung"/>: same id, everything else unchanged.</summary>
    public Container WithEnvelope(Triple rung) => Copy(rung.AsDimensions(), OuterDimensions, CostMinor, TareWeight, Preloaded);

    /// <summary>
    /// The box cut for an achieved extent: this container except its size, outer size, price and
    /// tare. O(1). Containment is a theorem, not a check: every placement lies inside
    /// <paramref name="achieved"/>, and the grid never rounds below it or past the maximum.
    /// </summary>
    public Container Fabricate(Triple achieved)
    {
        var spec = MadeToMeasure ?? throw new InvalidOperationException("only a made-to-measure container is fabricated");
        var maximum = Triple.Of(InnerDimensions);
        var sides = new Triple(spec.Grid(0, achieved.Length), spec.Grid(1, achieved.Width), spec.Grid(2, achieved.Height));
        if (sides.Length > maximum.Length || sides.Width > maximum.Width || sides.Height > maximum.Height)
        {
            throw new InvalidOperationException("fabricated box exceeds the machine");
        }
        var outer = new Triple(checked(sides.Length + spec.OuterAllowance.Length),
            checked(sides.Width + spec.OuterAllowance.Width), checked(sides.Height + spec.OuterAllowance.Height));
        return Copy(sides.AsDimensions(), outer.AsDimensions(), (long)spec.BoxCostMinor(CostMinor, sides),
            new Weight((long)spec.BoxTareTicks(TareWeight.Ticks, sides)), Preloaded);
    }

    private Container Copy(Dimensions inner, Dimensions? outer, long costMinor, Weight tareWeight,
        ImmutableArray<Placement> preloaded) =>
        new(Id, inner, outer, tareWeight, MaxPayload, costMinor, RateTable, ExactQuantity, Obstacles, Tags,
            MaxItems, VoidFillReserveRatio, TagLimits, Metadata, MaxStackDensity, Axles, AccessDirections, preloaded,
            DeformableBoundary, MadeToMeasure, PalletOverhangLimit, Deck, SideGussetDepth, BottomGussetDepth, BagOrientation,
            UprightFrame);

    private void Validate(List<string> doors)
    {
        if (Id.Length == 0)
        {
            throw new ObjectRefusal("invalid_value", "container id is required");
        }
        if (DeformableBoundary is not null)
        {
            RequireBagFields(doors);
        }
        else
        {
            RefuseGussetFields();
        }
        if (PalletOverhangLimit is not null)
        {
            RequirePalletFields(doors);
        }
        MadeToMeasure?.Admits(Triple.Of(InnerDimensions));
        MadeToMeasure?.RequireSixtyFourBitBox(Triple.Of(InnerDimensions), CostMinor, TareWeight.Ticks);
        if (ExactQuantity is <= 0)
        {
            throw new ObjectRefusal("below_minimum", "container quantity must be positive");
        }
        if (CostMinor < 0)
        {
            throw new ObjectRefusal("below_minimum", "container cost cannot be negative");
        }
        Item.RatioBetweenZeroAndOne(VoidFillReserveRatio, "void_fill_reserve_ratio");
        ValidateAxles();
        if (TagLimits.Any(limit => limit.Value < 1))
        {
            throw new ObjectRefusal("below_minimum", "tag_limits must be at least 1");
        }
        if (MaxItems is < 1)
        {
            throw new ObjectRefusal("below_minimum", "container max_items must be at least 1");
        }
        if (doors.FirstOrDefault(door => !Directions.All.Contains(door)) is { } unknown)
        {
            throw new InvalidDirectionException(unknown);
        }
        if (OuterDimensions is not null && !DeclaredInner.FitsInside(OuterDimensions))
        {
            throw new ObjectRefusal("invalid_value", "outer dimensions cannot be smaller than inner dimensions");
        }
        var boundary = new AxisAlignedBox(Point.Origin, InnerDimensions);
        if (Obstacles.FirstOrDefault(obstacle => !obstacle.Boxes.All(boundary.Contains)) is { } outside)
        {
            throw new ObjectRefusal("invalid_value", $"obstacle {outside.Id} lies outside container");
        }
    }

    /// <summary>
    /// A bag has no walls, floor plan or chassis for a wall-anchored field to refer to, so those
    /// fields are refused rather than read against a frame that moves with its contents.
    /// </summary>
    private void RequireBagFields(List<string> doors)
    {
        if (!FlatBag.Kinds.Contains(DeformableBoundary))
        {
            throw new ObjectRefusal("not_allowed", $"unknown deformable_boundary kind {Units.PythonText.Repr(DeformableBoundary!)}");
        }
        RequireGussetRule();
        (string Name, bool Present)[] refused =
        [
            ("obstacles", Obstacles.Length > 0), ("axles", Axles is not null), ("access_directions", doors.Count > 0),
            ("max_stack_density", MaxStackDensity is not null), ("outer_dimensions", OuterDimensions is not null),
            ("void_fill_reserve_ratio", VoidFillReserveRatio > 0),
            ("pallet_overhang_limit", PalletOverhangLimit is not null),
        ];
        if (refused.FirstOrDefault(field => field.Present) is { Name: { } name })
        {
            throw new ObjectRefusal("not_allowed", $"{name} cannot be combined with deformable_boundary");
        }
    }

    /// <summary>Gusset depths and a standing orientation describe a gusseted bag and nothing else.</summary>
    private void RefuseGussetFields()
    {
        (string Name, bool Present)[] fields =
        [
            ("side_gusset_depth", SideGussetDepth is not null), ("bottom_gusset_depth", BottomGussetDepth is not null),
            ("orientation", BagOrientation != FlatBag.Flat),
        ];
        if (fields.FirstOrDefault(field => field.Present) is { Name: { } name })
        {
            throw new ObjectRefusal("not_allowed", $"{name} requires deformable_boundary gusseted_bag");
        }
    }

    /// <summary>
    /// A gusseted bag declares a side gusset, a bottom gusset or both, each positive. A side gusset is
    /// no deeper than the bag is wide and a bottom one no deeper than twice its length: a deeper fold
    /// would have no flat sheet left to fold from. Standing needs a bottom gusset to stand on. A flat
    /// bag takes none of them. O(1).
    /// </summary>
    private void RequireGussetRule()
    {
        if (DeformableBoundary != FlatBag.GussetedBag)
        {
            RefuseGussetFields();
            return;
        }
        var declared = DeclaredInner;
        if (SideGussetDepth is null && BottomGussetDepth is null)
        {
            throw new ObjectRefusal("missing_field", "a gusseted_bag requires side_gusset_depth");
        }
        (string Name, Length? Depth, long Limit, string What)[] folds =
        [
            ("side_gusset_depth", SideGussetDepth, declared.Width.Ticks, "inner_dimensions width"),
            ("bottom_gusset_depth", BottomGussetDepth, 2 * declared.Length.Ticks, "twice inner_dimensions length"),
        ];
        foreach (var (name, depth, limit, what) in folds)
        {
            if (depth is not { } fold)
            {
                continue;
            }
            if (fold.Ticks <= 0)
            {
                throw new ObjectRefusal("invalid_value", $"{name} must be positive");
            }
            if (fold.Ticks > limit)
            {
                throw new ObjectRefusal("invalid_value", $"{name} exceeds {what}");
            }
        }
        if (!FlatBag.Orientations.Contains(BagOrientation))
        {
            throw new ObjectRefusal("not_allowed", "orientation must be one of ['flat', 'standing']");
        }
        if (BagOrientation == FlatBag.Standing && BottomGussetDepth is null)
        {
            throw new ObjectRefusal("missing_field", "bottom_gusset_depth is required when orientation is standing");
        }
    }

    /// <summary>The fields a pallet with an overhang limit refuses: each reads the declared frame or a wall the widened frame moves.</summary>
    private void RequirePalletFields(List<string> doors)
    {
        (string Name, bool Present)[] refused =
        [
            ("obstacles", Obstacles.Length > 0), ("axles", Axles is not null), ("access_directions", doors.Count > 0),
            ("void_fill_reserve_ratio", VoidFillReserveRatio > 0), ("made_to_measure", MadeToMeasure is not null),
        ];
        if (refused.FirstOrDefault(field => field.Present) is { Name: { } name })
        {
            throw new ObjectRefusal("not_allowed", $"{name} cannot be combined with pallet_overhang_limit");
        }
    }

    private void ValidateAxles()
    {
        if (Axles is not { } axles)
        {
            return;
        }
        var (front, rear) = axles;
        if (front.Position.Ticks >= rear.Position.Ticks)
        {
            throw new ObjectRefusal("invalid_value", "the front axle must be strictly nearer the origin than the rear axle");
        }
        if (rear.Position.Ticks > InnerDimensions.Length.Ticks)
        {
            throw new ObjectRefusal("invalid_value", "axle positions must lie within the container's length");
        }
    }
}
