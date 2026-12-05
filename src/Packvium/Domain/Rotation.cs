using System;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Linq;

namespace Packvium.Domain;

/// <summary>
/// The 24 proper rotations an item may be packed in, in canonical table order: which of the
/// item's own edges lies along the container's x, y and z axes, and with which sign. The six
/// legacy codes come first and are the whole vocabulary of a box; the 18 signed codes after
/// them (<c>-L-W+H</c> is the half-turn about the vertical) are reachable only by a convex hull.
/// Member order is the tie-break order; codes are never compared as text for it.
/// </summary>
public enum Rotation
{
    LWH,
    LHW,
    WLH,
    WHL,
    HLW,
    HWL,
    /// <summary><c>+L-W-H</c></summary>
    PlNwNh,
    /// <summary><c>-L+W-H</c></summary>
    NlPwNh,
    /// <summary><c>-L-W+H</c></summary>
    NlNwPh,
    /// <summary><c>+L-H+W</c></summary>
    PlNhPw,
    /// <summary><c>+L+H-W</c></summary>
    PlPhNw,
    /// <summary><c>-L-H-W</c></summary>
    NlNhNw,
    /// <summary><c>+W-L+H</c></summary>
    PwNlPh,
    /// <summary><c>+W+L-H</c></summary>
    PwPlNh,
    /// <summary><c>-W-L-H</c></summary>
    NwNlNh,
    /// <summary><c>+W-H-L</c></summary>
    PwNhNl,
    /// <summary><c>-W+H-L</c></summary>
    NwPhNl,
    /// <summary><c>-W-H+L</c></summary>
    NwNhPl,
    /// <summary><c>+H-L-W</c></summary>
    PhNlNw,
    /// <summary><c>-H+L-W</c></summary>
    NhPlNw,
    /// <summary><c>-H-L+W</c></summary>
    NhNlPw,
    /// <summary><c>+H-W+L</c></summary>
    PhNwPl,
    /// <summary><c>+H+W-L</c></summary>
    PhPwNl,
    /// <summary><c>-H-W-L</c></summary>
    NhNwNl,
}

public static class Rotations
{
    /// <summary>What a signed code on anything but a hull is refused with, at its own pointer.</summary>
    public const string SignedCodeNeedsAHull = "a signed rotation code requires shape_type convex_hull";

    private const string Sides = "LWH";

    private static readonly int[][] EvenPatterns = [[1, 1, 1], [1, -1, -1], [-1, 1, -1], [-1, -1, 1]];
    private static readonly int[][] OddPatterns = [[-1, 1, 1], [1, -1, 1], [1, 1, -1], [-1, -1, -1]];

    private static readonly (string Code, (int, int, int) Axes, (int, int, int) Signs)[] Table = BuildTable();

    private static readonly FrozenDictionary<string, Rotation> ByCode =
        Enumerable.Range(0, Table.Length).ToFrozenDictionary(index => Table[index].Code, index => (Rotation)index,
            StringComparer.Ordinal);

    /// <summary>The six legacy codes: an item's default list, and every box a cuboid can make.</summary>
    public static ImmutableArray<Rotation> All { get; } =
        [Rotation.LWH, Rotation.LHW, Rotation.WLH, Rotation.WHL, Rotation.HLW, Rotation.HWL];

    /// <summary>All 24 proper rotations, in table order; the 18 past <see cref="All"/> need a hull.</summary>
    public static ImmutableArray<Rotation> Every { get; } =
        Enumerable.Range(0, Table.Length).Select(index => (Rotation)index).ToImmutableArray();

    /// <summary>The legacy codes <c>keep_upright</c> leaves of the default list.</summary>
    public static ImmutableArray<Rotation> Upright { get; } = [Rotation.LWH, Rotation.WLH];

    /// <summary>The rule a box's rotation code is refused by, as the request-error tables word a closed vocabulary.</summary>
    public static string VocabularyRule { get; } = RuleOf(All);

    private static string HullVocabularyRule { get; } = RuleOf(Every);

    /// <summary>The vocabulary rule of an item of this shape: 24 codes for a hull, six for anything else.</summary>
    public static string VocabularyRuleFor(bool hull) => hull ? HullVocabularyRule : VocabularyRule;

    /// <summary>The public spelling.</summary>
    public static string Value(this Rotation rotation) => Table[(int)rotation].Code;

    /// <summary>Whether this is one of the 18 signed codes only a hull may take.</summary>
    public static bool IsSigned(this Rotation rotation) => (int)rotation >= All.Length;

    /// <summary>Whether the item's own height stays vertical and pointing up (z takes <c>+H</c>).</summary>
    public static bool IsUpright(this Rotation rotation) =>
        Table[(int)rotation].Axes.Item3 == 2 && Table[(int)rotation].Signs.Item3 == 1;

    public static Rotation Parse(string value) =>
        TryParse(value, out var rotation) ? rotation : throw new ArgumentException($"'{value}' is not a valid Rotation");

    public static bool TryParse(string? value, out Rotation rotation)
    {
        rotation = default;
        return value is not null && ByCode.TryGetValue(value, out rotation);
    }

    /// <summary>
    /// Why <paramref name="value"/> cannot orient an item of this shape, or null when it can:
    /// <c>invalid_value</c> for a signed code beside a non-hull, a rule broken rather than an
    /// unknown word, and <c>not_allowed</c> for anything outside the item's vocabulary. O(1).
    /// </summary>
    public static string? RefusalReason(string? value, bool hull)
    {
        if (!TryParse(value, out var rotation))
        {
            return "not_allowed";
        }
        return !hull && rotation.IsSigned() ? "invalid_value" : null;
    }

    /// <summary>Which local axis (0 length, 1 width, 2 height) each container axis takes its extent from.</summary>
    public static (int First, int Second, int Third) SourceAxes(this Rotation rotation) => Table[(int)rotation].Axes;

    /// <summary>The sign each container axis carries; a legacy odd permutation negates x.</summary>
    public static (int First, int Second, int Third) Signs(this Rotation rotation) => Table[(int)rotation].Signs;

    private static string RuleOf(ImmutableArray<Rotation> rotations) =>
        $"must be one of [{string.Join(",", rotations.Select(rotation => $"\"{rotation.Value()}\""))}]";

    /// <summary>
    /// The six legacy codes, then for each in that order its three remaining determinant +1 sign
    /// patterns: even permutations in the order <c>+++, +--, -+-, --+</c>, odd ones in
    /// <c>-++, +-+, ++-, ---</c>, the legacy pattern skipped.
    /// </summary>
    private static (string, (int, int, int), (int, int, int))[] BuildTable()
    {
        string[] legacy = ["LWH", "LHW", "WLH", "WHL", "HLW", "HWL"];
        var table = new System.Collections.Generic.List<(string, (int, int, int), (int, int, int))>();
        foreach (var code in legacy)
        {
            var axes = (Sides.IndexOf(code[0]), Sides.IndexOf(code[1]), Sides.IndexOf(code[2]));
            table.Add((code, axes, IsOdd(axes) ? (-1, 1, 1) : (1, 1, 1)));
        }
        for (var index = 0; index < legacy.Length; index++)
        {
            var (_, axes, legacySigns) = table[index];
            foreach (var pattern in IsOdd(axes) ? OddPatterns : EvenPatterns)
            {
                var signs = (pattern[0], pattern[1], pattern[2]);
                if (signs == legacySigns)
                {
                    continue;
                }
                table.Add((SignedCode(axes, signs), axes, signs));
            }
        }
        return table.ToArray();
    }

    private static bool IsOdd((int First, int Second, int Third) axes)
    {
        var inversions = (axes.First > axes.Second ? 1 : 0) + (axes.First > axes.Third ? 1 : 0)
            + (axes.Second > axes.Third ? 1 : 0);
        return inversions % 2 == 1;
    }

    private static string SignedCode((int First, int Second, int Third) axes, (int First, int Second, int Third) signs) =>
        $"{Sign(signs.First)}{Sides[axes.First]}{Sign(signs.Second)}{Sides[axes.Second]}{Sign(signs.Third)}{Sides[axes.Third]}";

    private static char Sign(int sign) => sign > 0 ? '+' : '-';
}
