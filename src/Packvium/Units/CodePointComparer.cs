using System.Collections.Generic;

namespace Packvium.Units;

/// <summary>
/// Orders strings the way Python compares <c>str</c>: by Unicode code point. Ordinal comparison
/// in .NET compares UTF-16 code units, which puts every character above U+FFFF before
/// U+E000..U+FFFF -- the same divergence that once split JavaScript from the other engines.
/// </summary>
public sealed class CodePointComparer : IComparer<string>
{
    public static CodePointComparer Instance { get; } = new();

    public int Compare(string? x, string? y)
    {
        if (x is null || y is null)
        {
            return x is null ? (y is null ? 0 : -1) : 1;
        }
        int left = 0, right = 0;
        while (left < x.Length && right < y.Length)
        {
            var order = CodePointAt(x, ref left).CompareTo(CodePointAt(y, ref right));
            if (order != 0)
            {
                return order;
            }
        }
        return (left < x.Length).CompareTo(right < y.Length);
    }

    /// <summary>
    /// The code point at <paramref name="index"/>, which then moves past it: a surrogate pair is one
    /// code point, and a lone surrogate is its own value, as a Python <c>str</c> holds it. O(1).
    /// </summary>
    private static int CodePointAt(string text, ref int index)
    {
        var unit = text[index++];
        if (char.IsHighSurrogate(unit) && index < text.Length && char.IsLowSurrogate(text[index]))
        {
            return char.ConvertToUtf32(unit, text[index++]);
        }
        return unit;
    }
}
