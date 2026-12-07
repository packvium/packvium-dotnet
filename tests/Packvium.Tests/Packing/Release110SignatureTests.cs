using System.Linq;
using Packvium.Algorithms;
using Packvium.Domain;
using Packvium.Units;
using Xunit;

namespace Packvium.Tests.Packing;

/// <summary>
/// Every 1.10 constructor and method that 1.11 widened is still there with its 1.10 signature, and
/// gives what the widened one gives when the new argument is left out.
/// </summary>
public sealed class Release110SignatureTests
{
    private static readonly Dimensions Inner = Dimensions.Mm("200", "150", "100");

    [Fact]
    public void The110ContainerConstructorIsAFlatBagWithoutABottomGusset()
    {
        var old = new Container("pouch", Inner, null, default, null, 0, null, null, null, null, null, 0.0, null, null,
            null, null, null, FlatBag.GussetedBag, null, null, Length.Mm("25"));

        Assert.Null(old.BottomGussetDepth);
        Assert.Equal(FlatBag.Flat, old.BagOrientation);
        Assert.False(old.UprightFrame);
        Assert.Equal(new Container("pouch", Inner, deformableBoundary: FlatBag.GussetedBag,
            sideGussetDepth: Length.Mm("25")).Girth, old.Girth);
    }

    [Fact]
    public void TheGussetOverloadsReadNoBottomGusset()
    {
        var mm = Length.TicksPerMm;
        Assert.Equal(FlatBag.GirthAdmits(Inner, 150 * mm, 80 * mm, 60 * mm, 0, 0),
            FlatBag.GirthAdmits(Inner, 150 * mm, 80 * mm, 60 * mm, 0));
        var box = Dimensions.Mm("150", "80", "60");
        Assert.Equal(FlatBag.FitsAlone(Inner, box, FlatBag.GirthFor(Inner.Length.Ticks, Inner.Width.Ticks, 0, 0, false)),
            FlatBag.FitsAlone(Inner, box, 0));
    }

    [Fact]
    public void TheThreeArgumentBoundStatesNoneForABilledObjective()
    {
        Item[] items = [new Item("cube", Dimensions.Mm("10", "10", "10"))];
        Container[] containers = [new Container("box", Inner)];

        Assert.Null(ObjectiveBounds.ForRequest(items, containers, "shipping_cost"));
        Assert.Equal(ObjectiveBounds.ForRequest(items, containers, "default", null)!.Value.ToArray(),
            ObjectiveBounds.ForRequest(items, containers, "default")!.Value.ToArray());
    }
}
