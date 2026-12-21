using Packvium.Algorithms;
using Xunit;

namespace Packvium.Tests.Algorithms;

/// <summary>: the block lattice runs on all the time left; every other start keeps its share.</summary>
public sealed class TimeSlicingTests
{
    [Fact]
    public void TheBlockStartRunsOnAllTheTimeLeft()
    {
        Assert.True(SolverOrchestrator.RunsUnsliced(new HomogeneousBlockSolver()));
        Assert.False(SolverOrchestrator.RunsUnsliced(new ExtremePointSolver()));
    }
}
