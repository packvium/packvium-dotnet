using System;
using Packvium.Units;
using Xunit;

namespace Packvium.Tests.Units;

/// <summary>Expected values were produced by the reference engine at v1.0.0, not derived by hand.</summary>
public sealed class LengthTests
{
    [Theory]
    [InlineData("12", 192_000)]
    [InlineData("12.5", 200_000)]
    [InlineData("3/16", 3_000)]
    [InlineData("12 3/8", 198_000)]
    [InlineData("12 3/8 in", 5_029_200)]
    [InlineData("10cm", 1_600_000)]
    [InlineData("5 inches", 2_032_000)]
    [InlineData("1 ft", 4_876_800)]
    [InlineData("100 ticks", 100)]
    [InlineData("0.000000000000000001", 0)]
    [InlineData("1/3", 5_333)]
    [InlineData("+5", 80_000)]
    [InlineData("100 MM", 1_600_000)]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000000000100", 1_600_000)]
    public void ParsesWhatTheReferenceAccepts(string text, long ticks) =>
        Assert.Equal(ticks, Length.Parse(text).Ticks);

    [Theory]
    [InlineData("-0 1/2", typeof(UnitRefusal))]
    [InlineData("0.0000000000000000001", typeof(UnitRefusal))]
    [InlineData("nan", typeof(UnitRefusal))]
    [InlineData(" 1_0 ", typeof(UnitRefusal))]
    [InlineData("١٢", typeof(UnitRefusal))]
    [InlineData("１００", typeof(UnitRefusal))]
    [InlineData("1e1", typeof(UnitRefusal))]
    [InlineData(".5", typeof(UnitRefusal))]
    [InlineData("5.", typeof(UnitRefusal))]
    [InlineData("0x64", typeof(UnitRefusal))]
    [InlineData("100 millimeters", typeof(UnitRefusal))]
    [InlineData("2K", typeof(UnitRefusal))]
    [InlineData("1 2", typeof(UnitRefusal))]
    [InlineData("1.2.3", typeof(UnitRefusal))]
    [InlineData("abc", typeof(UnitRefusal))]
    [InlineData("inf", typeof(UnitRefusal))]
    [InlineData("1/0", typeof(DivideByZeroException))]
    public void RefusesWhatTheReferenceRefuses(string text, Type error) =>
        Assert.Throws(error, () => Length.Parse(text));

    /// <summary>Capping each side at 64 digits before the division read 5 mm as 1 mm.</summary>
    [Theory]
    [InlineData("", "2", 63, "1", 63, "", 32_000)]
    [InlineData("", "5", 64, "1", 64, "", 80_000)]
    [InlineData("", "2", 70, "1", 70, "", 32_000)]
    [InlineData("", "5", 64, "1", 60, " ticks", 50_000)]
    [InlineData("", "9", 59, "9", 64, "", 0)]
    [InlineData("1 ", "1", 70, "2", 70, "", 24_000)]
    [InlineData("", "15", 70, "1", 71, " ticks", 2)]
    [InlineData("", "2", 4299, "1", 4299, "", 32_000)]
    [InlineData("", "1", 0, "1", 5000, "", 0)]
    [InlineData("", "0", 0, "1", 5000, "", 0)]
    public void ReadsAFractionWithLongSidesAsItsValue(
        string whole, string top, int topZeros, string bottom, int bottomZeros, string unit, long ticks) =>
        Assert.Equal(ticks, Length.Parse(whole + Fraction(top, topZeros, bottom, bottomZeros) + unit).Ticks);

    [Theory]
    [InlineData("")]
    [InlineData("1 ")]
    public void RefusesAFractionWithMoreThan4300DigitsOnASide(string whole) =>
        Assert.Throws<UnitRefusal>(() => Length.Parse(whole + Fraction("1", 4300, "2", 4300)));

    private static string Fraction(string top, int topZeros, string bottom, int bottomZeros) =>
        top + new string('0', topZeros) + "/" + bottom + new string('0', bottomZeros);

    [Theory]
    [InlineData(Rounding.Floor, new long[] { 0, 1, 2, 2 })]
    [InlineData(Rounding.Ceil, new long[] { 1, 2, 3, 3 })]
    [InlineData(Rounding.Nearest, new long[] { 0, 2, 2, 2 })]
    public void RoundsHalvesAndThirdsAsTheReference(Rounding rounding, long[] expected)
    {
        string[] values = ["1/2", "3/2", "5/2", "7/3"];
        Assert.Equal(expected, Array.ConvertAll(values, value => Length.Of(value, "tick", rounding).Ticks));
    }

    [Theory]
    [InlineData(0, "0", "0", "0", "0")]
    [InlineData(1, "0.0000625", "0.00000246", "0.00000021", "0.00000006")]
    [InlineData(16_000, "1", "0.03937008", "0.00328084", "0.001")]
    [InlineData(406_400, "25.4", "1", "0.08333333", "0.0254")]
    [InlineData(123_456_789, "7716.0493125", "303.781469", "25.31512242", "7.71604931")]
    [InlineData(7, "0.0004375", "0.00001722", "0.00000144", "0.00000044")]
    [InlineData(1_000_000_000_000_000_000, "62500000000000", "2460629921259.84251969", "205052493438.32020997",
        "62500000000")]
    public void RendersDecimalsAsTheReference(long ticks, string mm, string inches, string feet, string metres)
    {
        var length = new Length(ticks);
        Assert.Equal(mm, length.DecimalText("mm"));
        Assert.Equal(inches, length.DecimalText("in"));
        Assert.Equal(feet, length.DecimalText("ft"));
        Assert.Equal(metres, length.DecimalText("m"));
    }

    [Fact]
    public void RefusesANegativeTickCount() => Assert.Throws<ArgumentException>(() => new Length(-1));

    [Fact]
    public void RefusesAnUnknownUnit() =>
        Assert.Equal("invalid_unit", Assert.Throws<UnitRefusal>(() => Length.Of("1", "furlong")).Reason);

    [Fact]
    public void ReadsAUnitCaseInsensitively() => Assert.Equal(16_000, Length.Of("1", " MM ").Ticks);
}
