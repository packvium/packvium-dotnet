using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Packvium.Units;

/// <summary>
/// The handful of Python <c>str</c> rules the reference engine's parsers depend on. .NET's own
/// definitions differ at the edges (<see cref="char.IsWhiteSpace(char)"/> excludes U+001C..U+001F,
/// which <c>str.isspace</c> includes), and an edge where two engines disagree is a request one
/// accepts and the other refuses.
/// </summary>
internal static class PythonText
{
    /// <summary><c>str.isspace</c>, which is also what <c>\s</c> and <c>str.strip()</c> use.</summary>
    public static bool IsSpace(Rune rune) => rune.Value switch
    {
        >= 0x09 and <= 0x0D => true,
        >= 0x1C and <= 0x20 => true,
        0x85 or 0xA0 or 0x1680 => true,
        >= 0x2000 and <= 0x200A => true,
        0x2028 or 0x2029 or 0x202F or 0x205F or 0x3000 => true,
        _ => false,
    };

    /// <summary><c>str.isspace</c> for one UTF-16 unit; a surrogate, paired or not, is never whitespace.</summary>
    public static bool IsSpace(char value) => !char.IsSurrogate(value) && IsSpace(new Rune(value));

    /// <summary>
    /// <c>\s</c> under <c>re.ASCII</c>, and what the measure grammar trims: space, tab, line feed,
    /// vertical tab, form feed and carriage return. U+0085, U+00A0, U+001C..U+001F and the Unicode
    /// spaces are not padding in a measure or a unit code.
    /// </summary>
    public static bool IsAsciiSpace(char value) => value is ' ' or (>= '\t' and <= '\r');

    /// <summary><c>str.strip(" \t\n\r\f\v")</c>: only the six ASCII spaces. O(length).</summary>
    public static string StripAscii(string text)
    {
        var start = 0;
        var end = text.Length;
        while (start < end && IsAsciiSpace(text[start]))
        {
            start++;
        }
        while (end > start && IsAsciiSpace(text[end - 1]))
        {
            end--;
        }
        return text[start..end];
    }

    /// <summary><c>str.strip()</c> with no argument.</summary>
    public static string Strip(string text)
    {
        var start = 0;
        var end = text.Length;
        while (start < end && IsSpace(text[start]))
        {
            start++;
        }
        while (end > start && IsSpace(text[end - 1]))
        {
            end--;
        }
        return text[start..end];
    }

    /// <summary>
    /// The decimal value of a Unicode <c>Nd</c> digit, or -1. Python's <c>\d</c>, <c>int()</c> and
    /// <c>Decimal()</c> all accept every decimal digit, not only ASCII ones.
    /// </summary>
    public static int DecimalValue(Rune rune) =>
        Rune.GetUnicodeCategory(rune) == UnicodeCategory.DecimalDigitNumber
            ? (int)Rune.GetNumericValue(rune)
            : -1;

    /// <summary>
    /// The lookup key a unit code is read by, for the purpose of finding it in an ASCII unit table:
    /// the six ASCII spaces trimmed, then lowered. Only ASCII capitals and the Kelvin sign (U+212A)
    /// lower to an ASCII letter; every other character lowers to something no table contains, so
    /// it is kept as it is and the lookup misses exactly as it does in Python.
    /// </summary>
    public static string UnitKey(string unit, bool strip)
    {
        var builder = new StringBuilder(unit.Length);
        foreach (var character in unit)
        {
            builder.Append(character switch
            {
                >= 'A' and <= 'Z' => (char)(character + ('a' - 'A')),
                'K' => 'k',
                _ => character,
            });
        }
        var lowered = builder.ToString();
        return strip ? StripAscii(lowered) : lowered;
    }

    /// <summary>
    /// Whether <paramref name="text"/> equals the lower-case ASCII <paramref name="pattern"/> under
    /// <c>re.IGNORECASE | re.ASCII</c>: only ASCII letters fold, so the Kelvin sign, the long s and
    /// the dotted and dotless i match nothing.
    /// </summary>
    public static bool EqualsIgnoreAsciiCase(string text, string pattern)
    {
        if (text.Length != pattern.Length)
        {
            return false;
        }
        for (var index = 0; index < text.Length; index++)
        {
            var candidate = text[index];
            if (candidate != pattern[index] && candidate != pattern[index] - ('a' - 'A'))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// <c>repr(str)</c>: single quotes unless the text holds a single quote and no double one,
    /// with backslash, the chosen quote, the three named controls and every non-printable code
    /// point escaped. Rule messages quote tags this way, and a message is part of a result.
    /// The text is read code point by code point as Python stores it: a surrogate pair is one
    /// code point, and a lone surrogate is its own, escaped as <c>\udXXX</c>. O(length).
    /// </summary>
    public static string Repr(string text)
    {
        var quote = text.Contains('\'', StringComparison.Ordinal) && !text.Contains('"', StringComparison.Ordinal) ? '"' : '\'';
        var builder = new StringBuilder(text.Length + 2).Append(quote);
        for (var index = 0; index < text.Length; index++)
        {
            var value = CodePointAt(text, index);
            if (value > 0xFFFF)
            {
                index++;
            }
            if (value == quote || value == '\\')
            {
                builder.Append('\\').Append((char)value);
            }
            else if (value is '\t' or '\n' or '\r')
            {
                builder.Append(value switch { '\t' => "\\t", '\n' => "\\n", _ => "\\r" });
            }
            else if (value < 0x20 || !IsPrintable(value))
            {
                builder.Append(value switch
                {
                    < 0x100 => $"\\x{value:x2}",
                    < 0x10000 => $"\\u{value:x4}",
                    _ => $"\\U{value:x8}",
                });
            }
            else
            {
                builder.Append(char.ConvertFromUtf32(value));
            }
        }
        return builder.Append(quote).ToString();
    }

    /// <summary>The code point at <paramref name="index"/>: a surrogate pair joined, a lone surrogate as itself.</summary>
    private static int CodePointAt(string text, int index)
    {
        var unit = text[index];
        if (char.IsHighSurrogate(unit) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
        {
            return char.ConvertToUtf32(unit, text[index + 1]);
        }
        return unit;
    }

    /// <summary><c>repr(list[str])</c>: how a reference message prints a sorted list of names.</summary>
    public static string ReprList(IEnumerable<string> texts) => $"[{string.Join(", ", texts.Select(Repr))}]";

    /// <summary>
    /// <c>str.isprintable</c> for one code point, by the fixed Unicode 14.0.0 table rather than the
    /// runtime's own classification, which changes between .NET releases. O(log r).
    /// </summary>
    private static bool IsPrintable(int codePoint) => codePoint < 0x7F ? codePoint >= 0x20 : !NonPrintable.Contains(codePoint);
}
