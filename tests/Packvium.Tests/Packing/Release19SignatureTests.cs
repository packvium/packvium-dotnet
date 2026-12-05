using System.Linq;
using Packvium.Domain;
using Packvium.Locks;
using Packvium.Serialization;
using Packvium.Units;
using Xunit;

namespace Packvium.Tests.Packing;

/// <summary>
/// Every 1.9 constructor and method that 1.10 widened is still there with its 1.9 signature, and
/// gives what the widened one gives when the new argument is left out.
/// </summary>
public sealed class Release19SignatureTests
{
    private static readonly Dimensions Inner = new(Length.Mm("100"), Length.Mm("100"), Length.Mm("100"));

    private static readonly Dimensions Small = new(Length.Mm("10"), Length.Mm("10"), Length.Mm("10"));

    [Fact]
    public void FixedPlacementWithoutAnIdHasNone()
    {
        var placement = new FixedPlacement("cube", "box", new Point(1, 2, 3), Rotation.WLH, 2);

        Assert.Equal(new FixedPlacement("cube", "box", new Point(1, 2, 3), Rotation.WLH, 2, null), placement);
        Assert.Null(placement.PlacementId);
    }

    [Fact]
    public void PlacementLockWithoutAnIdHasNone()
    {
        var placementLock = new PlacementLock(0, "cube", "LWH", (0, 0, 0));

        Assert.Equal(new PlacementLock(0, "cube", "LWH", (0, 0, 0), null), placementLock);
    }

    [Fact]
    public void FlatBagWithoutAGussetIsAPlainBag()
    {
        Assert.Equal(FlatBag.GirthAdmits(Inner, 60, 50, 40, 0), FlatBag.GirthAdmits(Inner, 60, 50, 40));
        Assert.Equal(FlatBag.FitsAlone(Inner, Small, 0), FlatBag.FitsAlone(Inner, Small));
    }

    [Fact]
    public void FixedPlacementShapesWithoutHullsReadsBoxes()
    {
        var raw = JsonReader.Parse("""[{"item_type": "cube", "container_type": "box", "orientation": "WLH"}]""");

        Assert.Equal(FixedPlacementShapes.Read(raw, "mm", null), FixedPlacementShapes.Read(raw, "mm"));
        Assert.Equal(["LWH", "LHW", "WLH", "WHL", "HLW", "HWL"], FixedPlacementShapes.Orientations.ToArray());
    }

    [Fact]
    public void CurrencyFreeConstructorsDeclareNoCurrency()
    {
        var table = new RateTable([1000], [500], 0, 0);
        var container = new Container("box", Inner, null, default, null, 0, table, null, null, null, null, 0.0, null,
            null, null, null, null, null, null);
        var request = new PackingRequest([new Item("cube", Small)], [container], null);
        var result = new PackingResult(PackingStatus.Infeasible, [], [], new AlgorithmReport("greedy", "fast", 0, 0),
            [0], null, null, null, null, null, "default", null);

        Assert.Null(table.Currency);
        Assert.Null(container.PalletOverhangLimit);
        Assert.Null(container.SideGussetDepth);
        Assert.Null(request.Currency);
        Assert.Null(result.Currency);
    }

    [Fact]
    public void PackingCallKeepsItsEightFieldShape()
    {
        var call = RequestReader.Read(JsonReader.Parse("""
            {"currency": "EUR",
             "items": [{"id": "cube", "dimensions": {"length": "10", "width": "10", "height": "10"}}],
             "containers": [{"id": "box", "inner_dimensions": {"length": "100", "width": "100", "height": "100"}}]}
            """));

        var (configuration, constraints, items, containers, fixedPlacements, catalogs, lengthUnit, weightUnit) = call;
        var rebuilt = new PackingCall(configuration, constraints, items, containers, fixedPlacements, catalogs, lengthUnit,
            weightUnit);

        Assert.Equal("EUR", call.Currency);
        Assert.Null(rebuilt.Currency);
        Assert.Equal(call with { Currency = null }, rebuilt);
    }
}
