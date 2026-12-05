using System;
using System.Linq;
using Packvium.Execution;
using Packvium.Locks;
using Packvium.Serialization;
using Xunit;

namespace Packvium.Tests.Locks;

/// <summary>
/// Locks that carry a <c>placement_id</c>: a lock read from a plan is preserved by its id wherever
/// the re-solve lists its container, and an id that does not name the lock's own placement is
/// refused. The cases are the reference's own tests for the same rules.
/// </summary>
public sealed class PlacementIdLockTests
{
    private const string Request = """
        {"configuration": {"solver_profile": "balanced", "time_limit_ms": 300000, "alternatives": 3},
         "items": [{"id": "cube", "quantity": 4, "dimensions": {"length": "100", "width": "100", "height": "100"}}],
         "containers": [{"id": "box", "quantity": 3, "inner_dimensions": {"length": "200", "width": "100", "height": "100"}}]}
        """;

    private const string OwnId = """["box#1",0,0,0,"cube","LWH"]""";

    /// <summary>The index is the emitted container order, which the contract does not fix; the id finds the placement anyway.</summary>
    [Fact]
    public void ALockReadFromAPlanIsResolvedByItsIdNotTheEmittedIndex()
    {
        var request = (JsonObject)JsonReader.Parse(Request);
        var approved = JsonApi.PackFromJson(request);
        var plan = ExecutionPlan.Build(request, approved);
        var locks = OperatorLocks.LocksFromPlan(plan, containerIndex: 0, itemTypes: ["cube"]);
        var first = locks[0];
        var placements = (JsonArray)((JsonObject)((JsonArray)approved.Require("containers")).Items[0]).Require("placements");
        Assert.Equal(((JsonObject)placements.Items[0]).Require("placement_id"), new JsonString(first.PlacementId!));
        var moved = new PlacementLock(7, first.ItemType, first.Orientation, first.PositionTicks, first.PlacementId);
        Assert.True(OperatorLocks.ResolveWithLocks(request, [moved]).Preserved);
    }

    [Theory]
    [InlineData("""["box#1",1,0,0,"cube","LWH"]""")]
    [InlineData("""["box#1",0,0,0,"slab","LWH"]""")]
    [InlineData("""["box#1",0,0,0,"cube","WLH"]""")]
    [InlineData("""["",0,0,0,"cube","LWH"]""")]
    [InlineData("""["box#1", 0,0,0,"cube","LWH"]""")]
    [InlineData("""{"box#1":0}""")]
    [InlineData("box#1@0,0,0")]
    public void ALockIdMustBeThisLocksOwn(string identifier)
    {
        var refusal = Assert.Throws<ArgumentException>(() => new PlacementLock(0, "cube", "LWH", (0, 0, 0), identifier));
        Assert.Contains("not the placement id of this lock", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(OwnId, new PlacementLock(0, "cube", "LWH", (0, 0, 0), OwnId).PlacementId);
    }
}
