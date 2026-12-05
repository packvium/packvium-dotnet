using System.Globalization;
using Packvium.Units;

namespace Packvium.Domain;

/// <summary>
/// A placement's cross-language id: the RFC 8785 canonical JSON text of
/// <c>[container id, x, y, z, item type, orientation]</c>, with the physical position in ticks.
/// Two valid placements never share that tuple, since the same solid in the same place would
/// coincide, and a position below its container's side (at most 2^53 - 1 ticks) always has a
/// canonical spelling. A pure function of the placement, so a validator recomputes it.
/// A lone UTF-16 surrogate in an id is written as its <c>\udxxx</c> escape rather than refused.
/// O(length of the ids).
/// </summary>
public static class PlacementId
{
    public static string Of(string containerId, Point position, string itemType, Rotation rotation) =>
        Of(containerId, position.X, position.Y, position.Z, itemType, rotation.Value());

    public static string Of(string containerId, long x, long y, long z, string itemType, string orientation) =>
        "[" + CanonicalText.QuoteIdentifierPart(containerId)
        + "," + x.ToString(CultureInfo.InvariantCulture)
        + "," + y.ToString(CultureInfo.InvariantCulture)
        + "," + z.ToString(CultureInfo.InvariantCulture)
        + "," + CanonicalText.QuoteIdentifierPart(itemType)
        + "," + CanonicalText.QuoteIdentifierPart(orientation) + "]";
}
