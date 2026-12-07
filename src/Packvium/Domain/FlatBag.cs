namespace Packvium.Domain;

/// <summary>
/// The flat-bag girth rule. A bag's inner dimensions are
/// its flat length L, flat width W and largest filled thickness H. With a, b and c the largest
/// envelope x2, y2 and z2 over its placements, a packing is admitted only when the rigid boundary
/// holds and a + c &lt;= L and b + c &lt;= W. Exact integer additions, O(1) per check; the extents
/// only grow, so a verdict never flips when more items follow.
/// A <c>gusseted_bag</c> has side gussets of depth G folded into each long edge: the tube round the
/// package's y-z section is 2(W + G) long instead of 2W, so the width sum becomes b + c &lt;= W + G.
/// G = 0 is the flat bag.
/// A bottom gusset (1.11) is one panel of depth K folded into the closed end: the loop along the
/// bag runs front, bottom, back, 2L + K long, so the length sum becomes 2(a + c) &lt;= 2L + K,
/// doubled to stay in integers. A gusseted bag with a bottom gusset may stand on it: the solving
/// frame is then W x H x L, the floor is the opened bottom, and the same two loops go round other
/// axes -- a + b &lt;= W + G across, 2(b + c) &lt;= 2L + K along. <see cref="Girth"/> holds the two
/// loops for either frame.
/// </summary>
public static class FlatBag
{
    public const string Kind = "flat_bag";

    public const string GussetedBag = "gusseted_bag";

    /// <summary>The <c>deformable_boundary</c> kinds a request may name.</summary>
    public static readonly string[] Kinds = [Kind, GussetedBag];

    /// <summary>A bag lying on a face, the default orientation.</summary>
    public const string Flat = "flat";

    /// <summary>A gusseted bag standing on its opened bottom gusset.</summary>
    public const string Standing = "standing";

    /// <summary>The orientations a gusseted bag may name.</summary>
    public static readonly System.Collections.Immutable.ImmutableArray<string> Orientations = [Flat, Standing];

    /// <summary>
    /// The loops of a bag declared <paramref name="length"/> x <paramref name="width"/> with the two
    /// gusset depths in ticks, 0 where none is declared, in its flat or standing frame. O(1).
    /// </summary>
    public static Girth GirthFor(long length, long width, long sideGusset, long bottomGusset, bool standing) =>
        standing
            ? new Girth(1, 2, 2 * length + bottomGusset, 0, 1, width + sideGusset)
            : new Girth(0, 2, 2 * length + bottomGusset, 1, 2, width + sideGusset);

    /// <summary>The W x H x L frame a bag declared L x W x H stands in.</summary>
    public static Dimensions StandingDimensions(Dimensions declared) =>
        new(declared.Width, declared.Height, declared.Length);

    /// <summary>
    /// Whether a flat-lying bag declared <paramref name="inner"/> admits a package of extents
    /// (a, b, c), with a side gusset and a bottom gusset in ticks; the frame is the caller's check.
    /// </summary>
    public static bool GirthAdmits(Dimensions inner, long a, long b, long c, long gusset, long bottom) =>
        GirthFor(inner.Length.Ticks, inner.Width.Ticks, gusset, bottom, standing: false).Admits(new Triple(a, b, c));

    /// <summary>Whether one box of these dimensions, alone at the origin of the frame <paramref name="inner"/>, fits a bag of these loops.</summary>
    public static bool FitsAlone(Dimensions inner, Dimensions dimensions, Girth girth) =>
        dimensions.FitsInside(inner)
        && girth.Admits(new Triple(dimensions.Length.Ticks, dimensions.Width.Ticks, dimensions.Height.Ticks));

    /// <summary>Whether a package of extents (a, b, c) passes both girth inequalities; the frame is the caller's check.</summary>
    public static bool GirthAdmits(Dimensions inner, long a, long b, long c, long gusset = 0) =>
        GirthAdmits(inner, a, b, c, gusset, 0);

    /// <summary>The 1.9 signature, a bag without gussets.</summary>
    public static bool GirthAdmits(Dimensions inner, long a, long b, long c) => GirthAdmits(inner, a, b, c, 0);

    /// <summary>The 1.9 signature, a bag without gussets.</summary>
    public static bool FitsAlone(Dimensions inner, Dimensions dimensions) => FitsAlone(inner, dimensions, 0);

    /// <summary>Whether one box of these dimensions, alone at the origin, fits a bag.</summary>
    public static bool FitsAlone(Dimensions inner, Dimensions dimensions, long gusset = 0) =>
        FitsAlone(inner, dimensions, GirthFor(inner.Length.Ticks, inner.Width.Ticks, gusset, 0, standing: false));

    /// <summary>(max x2, max y2, max z2) over upper corners, (0, 0, 0) for none. O(p).</summary>
    public static Triple ExtentOf(System.Collections.Generic.IEnumerable<AxisAlignedBox> boxes)
    {
        long x = 0, y = 0, z = 0;
        foreach (var box in boxes)
        {
            x = System.Math.Max(x, box.X2);
            y = System.Math.Max(y, box.Y2);
            z = System.Math.Max(z, box.Z2);
        }
        return new Triple(x, y, z);
    }
}

/// <summary>
/// The two loops of film round a bag's package, as axis pairs of the solving frame (0 = x, 1 = y,
/// 2 = z). The loop along the length is compared against the doubled sum of its two extents, the
/// loop round the width against their plain sum. Lying flat they are (x, z) and (y, z); standing,
/// (y, z) and (x, y).
/// </summary>
public readonly record struct Girth(int AlongFirst, int AlongSecond, long AlongLimit, int AcrossFirst, int AcrossSecond,
    long AcrossLimit)
{
    /// <summary>Whether a package of these extents passes both loops; the rigid frame is the caller's check. O(1).</summary>
    public bool Admits(Triple extent) =>
        2 * (extent[AlongFirst] + extent[AlongSecond]) <= AlongLimit
        && extent[AcrossFirst] + extent[AcrossSecond] <= AcrossLimit;
}
