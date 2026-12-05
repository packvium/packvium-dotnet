namespace Packvium.Domain;

/// <summary>
/// An item already in a known place before the solve: loaded, or locked there. Addressed by
/// container type and instance rather than by a result's container index, which does not exist
/// until the solve finishes. <see cref="Position"/> is the physical origin, as a result reports
/// it, so a result placement can be fixed by quoting it.
/// </summary>
public sealed record FixedPlacement
{
    /// <summary>
    /// Every rule on these fields is checked where the placement sits in a request, by
    /// <see cref="Packing.Packer"/>, with the JSON path's refusal and pointer.
    /// </summary>
    public FixedPlacement(string itemId, string containerId, Point position, Rotation rotation, long containerInstance = 1,
        string? placementId = null)
    {
        PlacementId = placementId;
        ItemId = itemId;
        ContainerId = containerId;
        Position = position;
        Rotation = rotation;
        ContainerInstance = containerInstance;
    }

    /// <summary>The 1.9 signature, kept so code compiled against it still binds.</summary>
    public FixedPlacement(string itemId, string containerId, Point position, Rotation rotation, long containerInstance)
        : this(itemId, containerId, position, rotation, containerInstance, null)
    {
    }

    public string ItemId { get; }

    public string ContainerId { get; }

    public Point Position { get; }

    public Rotation Rotation { get; }

    public long ContainerInstance { get; }

    /// <summary>
    /// Optional restatement of the placement's id, as a result reports it; when given it must equal
    /// <see cref="DerivedPlacementId"/>.
    /// </summary>
    public string? PlacementId { get; }

    /// <summary>The id the packed container holding this placement carries: <c>box#1</c>.</summary>
    public string PackedContainerId => $"{ContainerId}#{ContainerInstance}";

    /// <summary>The <c>placement_id</c> its result placement carries.</summary>
    public string DerivedPlacementId => Domain.PlacementId.Of(PackedContainerId, Position, ItemId, Rotation);
}
