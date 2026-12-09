using System;
using System.Numerics;

namespace Packvium.Units;

/// <summary>
/// Reads an authored quantity -- <c>12</c>, <c>12.5</c>, <c>3/16</c>, <c>12 3/8</c> -- into an
/// exact rational, by the one measure grammar every Packvium engine shares: an optional sign,
/// ASCII digits, an optional fraction part with a digit on each side of the point, or
/// <c>n/d</c>, or a mixed <c>w n/d</c>. No exponent, underscore, bare <c>.5</c> or <c>5.</c>,
/// and no digit outside ASCII, whatever a language's own number parser happens to accept.
/// </summary>
public static class QuantityText
{
    /// <summary>Shared with every engine: PHP cannot hold 10^19, so nobody accepts more digits.</summary>
    private const int MaxFractionalDigits = 18;

    /// <summary>
    /// Past this many significant digits a measure is far above every admitted maximum (2^53 - 1
    /// ticks is sixteen digits), so its exact value cannot change the verdict.
    /// </summary>
    private const int SignificantDigits = 64;

    private static readonly BigInteger Saturated = BigInteger.Pow(10, SignificantDigits);

    /// <summary>The exact quantity <paramref name="value"/> spells. O(length of the text).</summary>
    public static Rational Parse(string value)
    {
        // The ASCII spaces are trimmed first; a no-break space is read as a space only after that,
        // so it may separate a mixed fraction's parts but is never padding.
        var text = PythonText.StripAscii(value).Replace('\u00A0', ' ');
        var negative = text.StartsWith('-');
        if (TryParseMixed(text, negative, out var mixed))
        {
            return mixed;
        }
        if (TryParseSimpleFraction(text, negative, out var simple))
        {
            return simple;
        }
        return ParseDecimal(text, negative);
    }

    // [+-]?([0-9]+)\s+([0-9]+)\s*/\s*([0-9]+), ASCII classes only
    private static bool TryParseMixed(string text, bool negative, out Rational result)
    {
        result = default;
        var scanner = new Scanner(text);
        scanner.TakeSign();
        if (!scanner.TakeDigits(out var whole) || !scanner.TakeSpaces(atLeastOne: true)
            || !scanner.TakeDigits(out var numerator))
        {
            return false;
        }
        scanner.TakeSpaces(atLeastOne: false);
        if (!scanner.TakeLiteral('/'))
        {
            return false;
        }
        scanner.TakeSpaces(atLeastOne: false);
        if (!scanner.TakeDigits(out var denominator) || !scanner.AtEnd)
        {
            return false;
        }
        // The sign comes from the written text, not from the value of the whole part, so
        // "-0 1/2" is minus one half rather than plus one half.
        var magnitude = Digits(text, whole) * Digits(text, denominator) + Digits(text, numerator);
        result = new Rational(negative ? -magnitude : magnitude, Digits(text, denominator));
        return true;
    }

    // [+-]?([0-9]+)\s*/\s*([0-9]+)
    private static bool TryParseSimpleFraction(string text, bool negative, out Rational result)
    {
        result = default;
        var scanner = new Scanner(text);
        scanner.TakeSign();
        if (!scanner.TakeDigits(out var numerator))
        {
            return false;
        }
        scanner.TakeSpaces(atLeastOne: false);
        if (!scanner.TakeLiteral('/'))
        {
            return false;
        }
        scanner.TakeSpaces(atLeastOne: false);
        if (!scanner.TakeDigits(out var denominator) || !scanner.AtEnd)
        {
            return false;
        }
        var magnitude = Digits(text, numerator);
        result = new Rational(negative ? -magnitude : magnitude, Digits(text, denominator));
        return true;
    }

    // [+-]?([0-9]+)(?:\.([0-9]+))?, refused as wrong_type when the text is anything else
    private static Rational ParseDecimal(string text, bool negative)
    {
        var scanner = new Scanner(text);
        scanner.TakeSign();
        var places = default(Run);
        var matched = scanner.TakeDigits(out var whole)
                      && (scanner.AtEnd || scanner.TakeLiteral('.') && scanner.TakeDigits(out places) && scanner.AtEnd);
        if (!matched)
        {
            throw new UnitRefusal("wrong_type", $"invalid decimal or fraction: {text}");
        }
        if (places.Length > MaxFractionalDigits)
        {
            throw new UnitRefusal("wrong_type", "decimal has more fractional digits than a tick can distinguish");
        }
        var scale = BigInteger.Pow(10, places.Length);
        var fraction = places.Length == 0 ? BigInteger.Zero : BigInteger.Parse(text.AsSpan(places.Start, places.Length),
            System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture);
        var magnitude = Digits(text, whole) * scale + fraction;
        return new Rational(negative ? -magnitude : magnitude, scale);
    }

    /// <summary>
    /// A run of ASCII digits as an integer, saturated past <see cref="SignificantDigits"/>
    /// significant digits: reading the full number would cost time quadratic in its length, and
    /// leading zeros are not significant however many there are. O(length of the run).
    /// </summary>
    private static BigInteger Digits(string text, Run run)
    {
        var start = run.Start;
        var end = run.Start + run.Length;
        while (start < end && text[start] == '0')
        {
            start++;
        }
        if (end - start > SignificantDigits)
        {
            return Saturated;
        }
        return start == end
            ? BigInteger.Zero
            : BigInteger.Parse(text.AsSpan(start, end - start), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Where a run of digits sits in the text.</summary>
    private readonly record struct Run(int Start, int Length);

    private sealed class Scanner(string text)
    {
        private int position;

        public bool AtEnd => position == text.Length;

        public void TakeSign()
        {
            if (!AtEnd && text[position] is '+' or '-')
            {
                position++;
            }
        }

        public bool TakeDigits(out Run run)
        {
            var start = position;
            while (!AtEnd && char.IsAsciiDigit(text[position]))
            {
                position++;
            }
            run = new Run(start, position - start);
            return position > start;
        }

        /// <summary><c>\s</c> under <c>re.ASCII</c>: tab, line feed, vertical tab, form feed, carriage return, space.</summary>
        public bool TakeSpaces(bool atLeastOne)
        {
            var start = position;
            while (!AtEnd && text[position] is ' ' or (>= '\t' and <= '\r'))
            {
                position++;
            }
            return !atLeastOne || position > start;
        }

        public bool TakeLiteral(char literal)
        {
            if (!AtEnd && text[position] == literal)
            {
                position++;
                return true;
            }
            return false;
        }
    }
}
