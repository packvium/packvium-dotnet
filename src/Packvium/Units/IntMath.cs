using System;
using System.Numerics;

namespace Packvium.Units;

/// <summary>
/// Python's integer division rounds toward negative infinity; C#'s truncates toward zero. The
/// two agree on non-negative operands only, and the reference engine also divides values that
/// can be negative (axle moments, ceilings written as <c>-(-a // b)</c>), so every such site
/// goes through these.
/// </summary>
public static class IntMath
{
    public static long FloorDiv(long numerator, long denominator)
    {
        var quotient = Math.DivRem(numerator, denominator, out var remainder);
        return remainder != 0 && (remainder < 0) != (denominator < 0) ? quotient - 1 : quotient;
    }

    public static long CeilDiv(long numerator, long denominator) => -FloorDiv(-numerator, denominator);

    public static Int128 FloorDiv(Int128 numerator, Int128 denominator)
    {
        var quotient = numerator / denominator;
        var remainder = numerator - quotient * denominator;
        return remainder != 0 && (remainder < 0) != (denominator < 0) ? quotient - 1 : quotient;
    }

    public static Int128 CeilDiv(Int128 numerator, Int128 denominator) => -FloorDiv(-numerator, denominator);

    /// <summary>
    /// <c>floor(a * b / c)</c> for non-negative operands and a quotient no larger than <paramref name="a"/>:
    /// in 128 bits while <paramref name="b"/> fits 64 of them, exactly past that, where a weight times a
    /// kilometre-scale area passes 128 bits. O(1).
    /// </summary>
    public static long MulDiv(long a, Int128 b, Int128 c) => b <= long.MaxValue
        ? ToLong((Int128)a * b / c)
        : (long)((BigInteger)a * (BigInteger)b / (BigInteger)c);

    /// <summary>
    /// Whether <c>a * b &gt; c * d</c> for non-negative operands, in 128 bits while both products fit and
    /// exactly otherwise. O(1).
    /// </summary>
    public static bool ProductExceeds(Int128 a, Int128 b, Int128 c, Int128 d)
    {
        const long Half = long.MaxValue;
        return a <= Half && b <= Half && c <= Half && d <= Half
            ? a * b > c * d
            : (BigInteger)a * (BigInteger)b > (BigInteger)c * (BigInteger)d;
    }

    /// <summary>A 128-bit value known to fit in 64 bits, refused rather than truncated if not.</summary>
    public static long ToLong(Int128 value) => checked((long)value);
}
