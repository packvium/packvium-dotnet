using System;
using System.Collections.Generic;
using System.Linq;
using Packvium.Domain;
using Packvium.Packing;
using Packvium.Serialization;
using Xunit;

namespace Packvium.Tests.Packing;

/// <summary>
/// The 1,000,000-unit ceiling, checked at admission and never by expanding units. Nothing here
/// packs a million units: admitting tests stop at <c>RequestRules.Check</c> and <c>RequestObjects.Check</c>,
/// and refusing tests run the whole entry point and bound what the thread allocated, which a million
/// instances would exceed many times over.
/// </summary>
public sealed class UnitsCeilingBoundaryTests
{
    private const long Ceiling = 1_000_000;

    private const long ExpansionFloorBytes = 64L * 1024 * 1024;

    private static readonly (string Reason, string Field, string Detail) Refused =
        ("above_maximum", "/items", "must hold at most 1000000 units in all");

    [Theory]
    [InlineData(Ceiling - 1, 1)]
    [InlineData(Ceiling - 1, 2)]
    [InlineData(Ceiling - 1, 3)]
    [InlineData(Ceiling, 1)]
    [InlineData(Ceiling, 2)]
    [InlineData(Ceiling, 3)]
    public void ATotalAtOrBelowTheCeilingIsAdmittedOnBothPaths(long total, int lines)
    {
        var quantities = Split(total, lines);
        RequestRules.Check(JsonReader.Parse(Json(quantities)));
        RequestObjects.Check(Items(quantities), [new Container("box", Dimensions.Mm("200", "200", "200"))],
            new PackingConfig(SolverProfile.Fast), []);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ATotalOnePastTheCeilingIsRefusedOnBothPathsBeforeExpansion(int lines)
    {
        var quantities = Split(Ceiling + 1, lines);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var json = Assert.Throws<InvalidRequestException>(() => JsonApi.PackFromJson(JsonReader.Parse(Json(quantities))));
        var objects = Assert.Throws<InvalidRequestException>(() => new Packer(new PackingConfig(SolverProfile.Fast))
            .Pack(Items(quantities), [new Container("box", Dimensions.Mm("200", "200", "200"))]));
        Assert.Equal(Refused, (json.Reason, json.Field, json.Detail));
        Assert.Equal(Refused, (objects.Reason, objects.Field, objects.Detail));
        Assert.Equal("invalid_request", json.Code);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < ExpansionFloorBytes);
    }

    [Fact]
    public void TheV1130PairThatWasAdmittedIsRefusedAtItems()
    {
        var error = Assert.Throws<InvalidRequestException>(() => RequestRules.Check(JsonReader.Parse(Json([600_000, 400_001]))));
        Assert.Equal(Refused, (error.Reason, error.Field, error.Detail));
    }

    [Fact]
    public void TheScanStopsAtTheFirstRowThatPassesTheCeiling()
    {
        IEnumerable<long> Rows()
        {
            yield return 600_000;
            yield return 400_001;
            throw new InvalidOperationException("the scan read past the row that tipped it");
        }
        var error = Assert.Throws<InvalidRequestException>(() => AdmissionCeiling.TotalItemUnits(Rows()));
        Assert.Equal(Refused, (error.Reason, error.Field, error.Detail));
        AdmissionCeiling.TotalItemUnits([Ceiling]);
    }

    [Fact]
    public void TheUnitsCeilingFollowsTheTotalWeightAndPrecedesTheBilledWeight()
    {
        var heavy = Json([600_000, 400_001]).Replace("\"weight\": \"1000\"",
            "\"weight\": {\"value\": \"4611686018427387904\", \"unit\": \"ticks\"}");
        var weight = Assert.Throws<InvalidRequestException>(() => RequestRules.Check(JsonReader.Parse(heavy)));
        Assert.Equal(("above_maximum", "/items", "must weigh at most 9223372036854775807 ticks in all, with the heaviest tare"),
            (weight.Reason, weight.Field, weight.Detail));
        var billed = Json([600_000, 400_001])
            .Replace("\"configuration\": {\"solver_profile\": \"fast\"}",
                "\"configuration\": {\"solver_profile\": \"fast\", \"objective\": \"shipping_cost\", \"dimensional_weight_divisor\": 1, "
                + "\"dimensional_weight_length_unit\": \"mm\", \"dimensional_weight_weight_unit\": \"lb\"}")
            .Replace("\"inner_dimensions\": {\"length\": \"200\", \"width\": \"200\", \"height\": \"200\"}",
                "\"quantity\": 1, \"inner_dimensions\": {\"length\": \"2000\", \"width\": \"2000\", \"height\": \"2000\"}");
        var units = Assert.Throws<InvalidRequestException>(() => RequestRules.Check(JsonReader.Parse(billed)));
        Assert.Equal(Refused, (units.Reason, units.Field, units.Detail));
    }

    private static long[] Split(long total, int lines) =>
        Enumerable.Range(0, lines).Select(line => total / lines + (line < total % lines ? 1 : 0)).ToArray();

    private static List<Item> Items(long[] quantities) => quantities
        .Select((quantity, index) => new Item($"cube-{index}", Dimensions.Mm("100", "100", "100"), quantity: (int)quantity))
        .ToList();

    private static string Json(long[] quantities)
    {
        var items = string.Join(", ", quantities.Select((quantity, index) =>
            $"{{\"id\": \"cube-{index}\", \"quantity\": {quantity}, \"weight\": \"1000\", " +
            "\"dimensions\": {\"length\": \"100\", \"width\": \"100\", \"height\": \"100\"}}"));
        return $"{{\"items\": [{items}], \"containers\": [{{\"id\": \"box\", " +
            "\"inner_dimensions\": {\"length\": \"200\", \"width\": \"200\", \"height\": \"200\"}}], " +
            "\"configuration\": {\"solver_profile\": \"fast\"}}";
    }
}
