using System;
using System.Linq;
using System.Numerics;

namespace Packvium.Units;

/// <summary>The conversion and suffix rules <see cref="Length"/> and <see cref="Weight"/> share.</summary>
internal static class UnitTicks
{
    /// <summary>
    /// <c>value * multiplier</c>, rounded to a tick. Ticks are 64-bit, as in PHP: a quantity
    /// past that range is refused rather than carried, so every engine bounded by a native
    /// integer answers the same requests.
    /// </summary>
    public static long Scale(Rational value, long multiplier, Rounding rounding, string quantity)
    {
        var ticks = value.Multiply(multiplier).Round(rounding);
        if (ticks.Sign < 0)
        {
            throw new UnitRefusal("negative_measure", $"{quantity} cannot be negative");
        }
        if (ticks > long.MaxValue)
        {
            throw new TickRangeException($"{quantity} exceeds the 64-bit tick range", ticks);
        }
        return (long)ticks;
    }

    /// <summary>
    /// The reference parser's <c>re.fullmatch(r"(.+?)\s*(suffix|...)", text, re.I | re.ASCII)</c>
    /// over the text with its ASCII spaces trimmed: the shortest non-empty prefix whose remainder,
    /// after ASCII spaces, is one of <paramref name="suffixes"/> in ASCII case. Returns the prefix
    /// with its ASCII spaces trimmed and the suffix as written. A remainder longer than every
    /// suffix cannot match one, so it is never copied: O(length) for a measure without a
    /// whitespace run, as the reference's regular expression is.
    /// </summary>
    public static (string Quantity, string Unit)? SplitSuffix(string value, string[] suffixes)
    {
        var text = PythonText.StripAscii(value);
        var longest = suffixes.Select(suffix => suffix.Length).DefaultIfEmpty(0).Max();
        for (var end = 1; end < text.Length; end++)
        {
            if (text[end - 1] == '\n')
            {
                // `.` does not match a newline, so no longer prefix can match either.
                return null;
            }
            var rest = text.AsSpan(end);
            var whitespace = 0;
            while (whitespace < rest.Length && PythonText.IsAsciiSpace(rest[whitespace]))
            {
                whitespace++;
            }
            if (rest.Length - whitespace > longest)
            {
                continue;
            }
            var unit = rest[whitespace..].ToString();
            foreach (var suffix in suffixes)
            {
                if (PythonText.EqualsIgnoreAsciiCase(unit, suffix))
                {
                    return (PythonText.StripAscii(text[..end]), unit);
                }
            }
        }
        return null;
    }
}

/// <summary>
/// A measure whose ticks pass the 64-bit range. Every such length or weight is past the admission
/// ceiling, so the request rules refuse it as <c>above_maximum</c> rather than as a malformed measure.
/// </summary>
public sealed class TickRangeException : OverflowException
{
    public TickRangeException(string message)
        : base(message)
    {
    }

    internal TickRangeException(string message, BigInteger ticks)
        : base(message) => Ticks = ticks;

    /// <summary>The exact tick count that passed the range, where the measure was read.</summary>
    internal BigInteger? Ticks { get; }
}
